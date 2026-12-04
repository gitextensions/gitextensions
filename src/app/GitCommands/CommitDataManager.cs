using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using GitCommands.Git.Extensions;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUIPluginInterfaces;

namespace GitCommands;

public interface ICommitDataManager
{
    event EventHandler<GitRevision> RevisionDetailsLoaded;

    /// <summary>
    /// Converts a <see cref="GitRevision"/> object into a <see cref="CommitData"/>.
    /// </summary>
    /// <remarks>
    /// The <see cref="GitRevision"/> object contains all required fields, so no additional
    /// data lookup is required to populate the returned <see cref="CommitData"/> object.
    /// </remarks>
    /// <param name="revision">The <see cref="GitRevision"/> to convert from.</param>
    /// <param name="children">The list of children to add to the returned object.</param>
    CommitData CreateFromRevision(GitRevision revision, IReadOnlyList<ObjectId>? children);

    /// <summary>
    /// Gets <see cref="CommitData"/> for the specified <paramref name="commitId"/>.
    /// </summary>
    /// <param name="commitId">The sha or Git reference.</param>
    /// <param name="includeNotes">Include Notes with the commit info. This also means that the Git command is not cached.
    /// Note that Notes are only needed if the full Body with Notes is to be used, regardless of Settings.</param>
    CommitData? GetCommitData(string commitId, bool includeNotes = false);

    /// <summary>
    ///  Requests background loading of <see cref="GitRevision.Body"/> (commit message) and <see cref="GitRevision.Notes"/> properties of <paramref name="revision"/>.
    ///  <br/>The last request wins. The execution is delayed in order to avoid loading data for a revision which has been scrolled out of view.
    ///  <br/>Emits <see cref="RevisionDetailsLoaded"/> when finished.
    /// </summary>
    void InitiateDelayedLoadingOfDetails(GitRevision revision);

    /// <summary>
    /// Updates the <see cref="GitRevision.Body"/> (commit message) and <see cref="GitRevision.Notes"/> properties of <paramref name="revision"/>.
    /// </summary>
    void UpdateBodyAndNotes(GitRevision revision);
}

public sealed class CommitDataManager : ICommitDataManager
{
    private readonly CancellationTokenSequence _cancellationTokenSequence = new();
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    ///  Creates a manager that reads commit data from the repository selected when each request starts.
    /// </summary>
    /// <param name="serviceProvider">The services of the owner whose repository should be used.</param>
    public CommitDataManager(IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);

        // The owner can change repositories between requests. Do not retain its transient module provider.
        _serviceProvider = serviceProvider;
    }

    public event EventHandler<GitRevision>? RevisionDetailsLoaded;

    public void InitiateDelayedLoadingOfDetails(GitRevision revision)
    {
        CancellationToken cancellationToken = _cancellationTokenSequence.Next();
        IGitModule module = GetCurrentModule();
        ThreadHelper.FileAndForget(async () =>
        {
            const int millisecondsDelayBetweenSubsequentDetailLoading = 100;
            await Task.Delay(millisecondsDelayBetweenSubsequentDetailLoading, cancellationToken);
            if (revision.Notes is null || revision.Body is null)
            {
                UpdateBodyAndNotes(module, revision);
            }
        });
    }

    public void UpdateBodyAndNotes(GitRevision revision) => UpdateBodyAndNotes(GetCurrentModule(), revision);

    private void UpdateBodyAndNotes(IGitModule module, GitRevision revision)
    {
        bool appendNotesOnly = revision.Body is not null;
        const string BodyAndNotesFormat = $"%B{RevisionReader.NotesFormat}";
        const string NotesFormat = "%N";

        if (!TryGetCommitLog(module, revision.ObjectId.ToString(), appendNotesOnly ? NotesFormat : BodyAndNotesFormat, out string? error, out string? data, cache: false))
        {
            Trace.WriteLine($"Exception in {nameof(UpdateBodyAndNotes)}: {error}", category: "git");
            return;
        }

        // Commit message is not re-encoded by Git when format is given
        data = module.ReEncodeCommitMessage(data.Replace('\v', '\n'));

        try
        {
            if (appendNotesOnly)
            {
                revision.Notes = data;
                return;
            }

            int splitPos = data.LastIndexOf(RevisionReader.NotesMarkerWithoutTrailingLF);
            revision.Body = data[0..splitPos].TrimEnd();
            splitPos += RevisionReader.NotesMarkerWithoutTrailingLF.Length + /*LF*/ 1;
            revision.Notes = splitPos >= data.Length ? "" : data[splitPos..];
        }
        finally
        {
            RevisionDetailsLoaded?.Invoke(this, revision);
        }
    }

    public CommitData? GetCommitData(string commitId, bool includeNotes = false)
    {
        IGitModule module = GetCurrentModule();
        if (string.IsNullOrEmpty(module.WorkingDir))
        {
            // On the dashboard there is no repository. Do not let git inherit the process working directory.
            return null;
        }

        GitRevision? revision = new RevisionReader(module, allBodies: true).GetRevision(commitId, hasNotes: includeNotes, throwOnError: false, cancellationToken: default);
        return revision is not null
            ? CreateFromRevision(revision, null)
            : null;
    }

    public CommitData CreateFromRevision(GitRevision revision, IReadOnlyList<ObjectId>? children)
    {
        ArgumentNullException.ThrowIfNull(revision);

        if (revision.ObjectId.IsZero)
        {
            throw new ArgumentException($"Cannot have a zero {nameof(GitRevision.ObjectId)}.", nameof(revision));
        }

        return new CommitData(revision.ObjectId, revision.ParentIds,
            FormatUser(revision.Author, revision.AuthorEmail), revision.AuthorDate,
            FormatUser(revision.Committer, revision.CommitterEmail), revision.CommitDate,
            revision.Body ?? revision.Subject)
        { ChildIds = children, Notes = revision.Notes };

        static string? FormatUser(string? user, string? email)
        {
            if (user is null)
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(email) ? user : $"{user} <{email}>";
        }
    }

    private IGitModule GetCurrentModule() => _serviceProvider.GetRequiredService<ICurrentGitModuleProvider>().Get();

    private static bool TryGetCommitLog(IGitModule module, string commitId, string format, [NotNullWhen(returnValue: false)] out string? error, [NotNullWhen(returnValue: true)] out string? data, bool cache)
    {
        if (string.IsNullOrEmpty(module.WorkingDir))
        {
            data = null;
            error = "No repository selected";
            return false;
        }

        if (commitId.IsArtificial())
        {
            data = null;
            error = "No log information for artificial commits";
            return false;
        }

        GitArgumentBuilder arguments = new("log")
        {
            "-1",
            $"--pretty=\"format:{format}\"",
            commitId.Quote()
        };

        // This command can be cached if commitId is a git sha and Notes are ignored
        DebugHelpers.Assert(!cache || ObjectId.TryParse(commitId, out _), $"git-log cache should be used only for sha ({commitId})");

        ExecutionResult exec = module.GitExecutable.Execute(arguments,
            outputEncoding: GitModule.LosslessEncoding,
            cache: cache ? GitModule.GitCommandCache : null, throwOnErrorExit: false);

        if (!exec.ExitedSuccessfully)
        {
            data = null;
            error = "Cannot find commit " + commitId;
            return false;
        }

        data = exec.StandardOutput;
        error = null;
        return true;
    }
}
