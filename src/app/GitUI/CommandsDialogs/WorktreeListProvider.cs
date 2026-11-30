using System.Threading;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI;

namespace GitUI.CommandsDialogs;

/// <summary>
///  Provides the worktree list for a repository, fetching it off the UI thread and keeping a
///  single fetch in flight at a time so a dead UNC path never blocks the UI (see #13059). The
///  last completed list is shared by the toolbar dropdown and the left-panel tree, so a refresh
///  runs <c>git worktree list</c> (and its existence probes) once, independent of the left panel
///  being visible, and the dropdown reuses the last completed value instead of spawning
///  <c>git worktree list</c> on the UI thread.
/// </summary>
/// <remarks>
///  Fetches are serialized: a new fetch starts only after the previous one completed, and a
///  fetch superseded while still queued is skipped, so repeated refreshes cannot pile up
///  concurrent <c>git worktree list</c> calls behind a slow (e.g. disconnected UNC) path.
///  A successful fetch is published only while it is still the newest fetch for the same
///  repository (so an older, slower fetch can't overwrite a newer list out of order), and the
///  list is cleared when the repository changes.
/// </remarks>
internal sealed class WorktreeListProvider : IDisposable
{
    private readonly CancellationTokenSequence _fetchSequence = new();
    private readonly Func<IGitModule> _moduleAccessor;
    private int _generation;
    private Task<IReadOnlyList<GitWorktree>>? _fetchTask;
    private IGitModule? _fetchModule;
    private IReadOnlyList<GitWorktree> _worktrees = [];

    /// <summary>
    ///  Initializes the provider.
    /// </summary>
    /// <param name="moduleAccessor">
    ///  Returns the current module; a fetch publishes its result only while the repository is
    ///  still the one it was started for.
    /// </param>
    public WorktreeListProvider(Func<IGitModule> moduleAccessor)
    {
        _moduleAccessor = moduleAccessor;
    }

    /// <summary>
    ///  The last completed worktree list, for the toolbar dropdown.
    /// </summary>
    public IReadOnlyList<GitWorktree> Worktrees => _worktrees;

    /// <summary>
    ///  Starts a fresh worktree fetch off the UI thread (independent of the left panel being
    ///  visible), so a dead UNC path never blocks the UI.
    /// </summary>
    public void StartFetch()
    {
        IGitModule module = _moduleAccessor();
        _ = StartFetchAsync(module);
    }

    /// <summary>
    ///  Returns the current worktree fetch for the current module, starting one only if there
    ///  is none for this module yet, so the left-panel tree reuses the fetch started by the
    ///  refresh.
    /// </summary>
    public Task<IReadOnlyList<GitWorktree>> GetWorktreesAsync()
    {
        IGitModule module = _moduleAccessor();
        return _fetchTask is not null && ReferenceEquals(_fetchModule, module)
            ? _fetchTask
            : StartFetchAsync(module);
    }

    /// <summary>
    ///  Clears the cached worktree list when the repository changes, so the previous
    ///  repository's entries don't linger in the dropdown while the new repository's fetch is
    ///  pending (or indefinitely if it fails). The previous value is retained only for
    ///  refreshes of the same repository.
    /// </summary>
    public void Reset() => _worktrees = [];

    private Task<IReadOnlyList<GitWorktree>> StartFetchAsync(IGitModule module)
    {
        // `git worktree list` and the existence probes cannot be cancelled once started, so a
        // new fetch is chained after the previous one instead of running concurrently with it.
        // Obtaining a new token cancels the previous fetch's token; a fetch superseded while
        // still queued is skipped, so at most one fetch runs at a time and only the newest
        // queued one runs.
        CancellationToken cancellationToken = _fetchSequence.Next();
        Task previousTask = _fetchTask ?? Task.CompletedTask;
        _fetchModule = module;
        int generation = Interlocked.Increment(ref _generation);
        Task<IReadOnlyList<GitWorktree>> fetchTask = FetchAndPublishAsync(previousTask, module, cancellationToken, generation);
        _fetchTask = fetchTask;
        return fetchTask;
    }

    private async Task<IReadOnlyList<GitWorktree>> FetchAndPublishAsync(Task previousTask, IGitModule module, CancellationToken cancellationToken, int generation)
    {
        try
        {
            // The predecessor fetch was started on the UI thread, so awaiting it cannot deadlock.
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
            await previousTask;
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks
        }
        catch
        {
            // A failed or cancelled predecessor must not prevent this fetch from running.
        }

        // A newer fetch superseded this one while it was still queued; skip it.
        cancellationToken.ThrowIfCancellationRequested();

        // Fetched off the UI thread so the (potentially slow) git call never blocks the UI.
        IReadOnlyList<GitWorktree> worktrees = await Task.Run(() => module.GetWorktrees(), cancellationToken);

        // Publish only while this is still the newest fetch for the same repository, so an
        // older, slower fetch can't overwrite a newer list out of order (or a different
        // repository's list after a switch).
        if (Volatile.Read(ref _generation) == generation && ReferenceEquals(_moduleAccessor(), module))
        {
            _worktrees = worktrees;
        }

        return worktrees;
    }

    public void Dispose() => _fetchSequence.Dispose();
}
