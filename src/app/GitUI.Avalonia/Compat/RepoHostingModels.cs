using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitUIPluginInterfaces;

namespace GitUI.CommandsDialogs.RepoHosting;

internal sealed record HostedRemoteRow(
    IHostedRemote Remote,
    IHostedRepository? Repository,
    Exception? Error)
{
    public string? Name => Remote.Name;

    public string DisplayData => Remote.DisplayData;

    public static HostedRemoteRow Create(IHostedRemote remote)
    {
        try
        {
            // Do this now because repository loading belongs in the asynchronous part.
            return new HostedRemoteRow(remote, remote.GetHostedRepository(), null);
        }
        catch (Exception ex)
        {
            return new HostedRemoteRow(remote, null, ex);
        }
    }

    public override string ToString() => DisplayData;
}

internal sealed record PullRequestRow(
    IPullRequestInformation? PullRequest,
    string Id,
    string Title,
    string Owner,
    string Created,
    string Branch)
{
    public static PullRequestRow Placeholder(string text)
        => new(null, string.Empty, text, string.Empty, string.Empty, string.Empty);

    public static PullRequestRow FromPullRequest(IPullRequestInformation pullRequest)
        => new(
            pullRequest,
            pullRequest.Id,
            pullRequest.Title,
            pullRequest.Owner,
            pullRequest.Created.ToString(),
            pullRequest.FetchBranch);
}

internal sealed record DiscussionRow(string Author, string Created, string Body, string? Commit)
{
    public static DiscussionRow Placeholder(string text) => new(string.Empty, string.Empty, text, null);
}

internal sealed record DiffSnapshot(
    GitRevision? BaseRevision,
    GitRevision HeadRevision,
    IReadOnlyList<GitItemStatus> Items,
    Dictionary<string, string> Patches);

internal sealed record HostedRepositoryRow(
    IHostedRepository? Repository,
    string Name,
    string Owner,
    string IsFork,
    string Forks,
    string IsPrivate)
{
    public static HostedRepositoryRow Placeholder(string text)
        => new(null, text, string.Empty, string.Empty, string.Empty, string.Empty);

    public static HostedRepositoryRow FromRepository(IHostedRepository repository)
        => new(
            repository,
            repository.Name,
            repository.Owner ?? string.Empty,
            repository.IsAFork ? TranslatedStrings.Yes : TranslatedStrings.No,
            repository.Forks.ToString(),
            repository.IsPrivate ? TranslatedStrings.Yes : TranslatedStrings.No);
}
