using System.Threading;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI;
using Microsoft.VisualStudio.Threading;

namespace GitUI.CommandsDialogs;

/// <summary>
///  Provides the worktree list for a repository, fetching it off the UI thread and keeping a
///  single fetch in flight at a time so a dead UNC path never blocks the UI (see #13059). The
///  last completed list is shared by the toolbar dropdown and the left-panel tree, so a refresh
///  runs <c>git worktree list</c> (and its existence probes) once, independent of the left panel
///  being visible, and the dropdown shows the last completed value instead of spawning
///  <c>git worktree list</c> on the UI thread, then updates from a coalesced background
///  refresh (see <see cref="RefreshWorktreesAsync"/>).
/// </summary>
/// <remarks>
///  Fetches are serialized: a new fetch starts only after the previous one completed, and a
///  fetch superseded while still queued is skipped, so repeated refreshes cannot pile up
///  concurrent <c>git worktree list</c> calls behind a slow (e.g. disconnected UNC) path.
///  A successful fetch is published as long as no <see cref="Reset"/> happened since it started
///  and the repository is unchanged, even while a newer refresh is still queued, so repeated
///  refreshes faster than a scan cannot keep the list empty or stale. Because the fetches are
///  serialized, a completed fetch cannot overwrite a newer one's list. The check and the
///  publication are atomic with <see cref="Reset"/>, so an old fetch cannot repopulate the list
///  after a reset.
///  The fetch task completes on a thread-pool thread without the UI thread (the publication
///  is a plain reference write), so a synchronous join of pending tree operations cannot
///  stall on a UI continuation.
///  <see cref="Reset"/> invalidates the fetch chain when the repository changes: a fetch still
///  queued is cancelled, the in-flight fetch can no longer publish, and the next repository's
///  fetch runs immediately instead of chaining behind the previous repository's in-flight
///  (e.g. dead UNC) fetch.
/// </remarks>
internal sealed class WorktreeListProvider : IDisposable
{
    private readonly CancellationTokenSequence _fetchSequence = new();
    private readonly ICurrentGitModuleProvider _moduleProvider;

    // Guards the reset epoch, the fetch chain and the published list, so the publication check
    // and assignment cannot interleave with Reset or a newer StartFetch.
    private readonly Lock _sync = new();

    // Bumped only by Reset (not by a queued refresh), so a completed same-repository fetch can
    // still publish while a newer refresh is pending.
    private int _resetEpoch;
    private Task<IReadOnlyList<GitWorktree>>? _fetchTask;
    private IGitModule? _fetchModule;

    /// <summary>
    ///  Initializes the provider.
    /// </summary>
    /// <param name="moduleProvider">
    ///  Provides the repository's current module. A fetch publishes its result only while
    ///  the repository is still the one it was started for.
    /// </param>
    public WorktreeListProvider(ICurrentGitModuleProvider moduleProvider)
    {
        _moduleProvider = moduleProvider;
    }

    /// <summary>
    ///  The last completed worktree list, for the toolbar dropdown.
    /// </summary>
    public IReadOnlyList<GitWorktree> Worktrees { get; private set; } = [];

    /// <summary>
    ///  Starts a fresh worktree fetch off the UI thread (independent of the left panel being
    ///  visible), so a dead UNC path never blocks the UI.
    /// </summary>
    /// <returns>The fetch task, which completes on a thread-pool thread.</returns>
    // The "Async" suffix is intentionally omitted (VSTHRD200): the method only starts a
    // background fetch and returns its task; it does no work on the caller's context.
#pragma warning disable VSTHRD200 // Use "Async" suffix in names of methods that return an awaitable type
    public Task<IReadOnlyList<GitWorktree>> StartFetch()
    {
        IGitModule module = _moduleProvider.Get();
        lock (_sync)
        {
            return StartFetchAsync(module);
        }
    }
#pragma warning restore VSTHRD200 // Use "Async" suffix in names of methods that return an awaitable type

    /// <summary>
    ///  Returns the current worktree fetch for the current module, starting one only if there
    ///  is none for this module yet, so the left-panel tree reuses the fetch started by the
    ///  refresh.
    /// </summary>
    public Task<IReadOnlyList<GitWorktree>> GetWorktreesAsync()
    {
        IGitModule module = _moduleProvider.Get();
        lock (_sync)
        {
            return _fetchTask is not null && ReferenceEquals(_fetchModule, module)
                ? _fetchTask
                : StartFetchAsync(module);
        }
    }

    /// <summary>
    ///  Returns the fetch still in flight (or queued) for the current module if there is one,
    ///  otherwise starts a new fetch. A joined fetch may have started before an external change,
    ///  which is then picked up by the next request.
    ///  Used when the toolbar dropdown opens, so external worktree changes (which do not trigger
    ///  a revision refresh) are picked up, while repeated openings never start a second
    ///  concurrent <c>git worktree list</c> behind a slow (e.g. disconnected UNC) path.
    /// </summary>
    public Task<IReadOnlyList<GitWorktree>> RefreshWorktreesAsync()
    {
        IGitModule module = _moduleProvider.Get();
        lock (_sync)
        {
            return _fetchTask is { IsCompleted: false } && ReferenceEquals(_fetchModule, module)
                ? _fetchTask
                : StartFetchAsync(module);
        }
    }

    /// <summary>
    ///  Waits for <paramref name="fetch"/> and then for any newer fetch of the same repository
    ///  started meanwhile, so the caller does not stop at an older list.
    /// </summary>
    /// <remarks>
    ///  Used by the open toolbar dropdown: a refresh while it awaits the joined fetch queues a newer
    ///  fetch, and that fetch publishes later without notifying the dropdown, so the dropdown waits
    ///  for the newest fetch before it repopulates. A joined fetch that was superseded while still
    ///  queued is cancelled; the wait then continues with the fetch that superseded it. The wait
    ///  ends when the repository changed (the caller then discards the result).
    /// </remarks>
    /// <param name="fetch">The fetch returned by <see cref="RefreshWorktreesAsync"/>.</param>
    /// <param name="cancellationToken">Abandons the wait, e.g. when the dropdown is reopened.</param>
    public async Task WaitForNewestFetchAsync(Task<IReadOnlyList<GitWorktree>> fetch, CancellationToken cancellationToken)
    {
        IGitModule module = _moduleProvider.Get();
        while (true)
        {
            try
            {
                // The fetch runs on the thread pool and does not need the caller's thread to
                // complete.
                await fetch.WithCancellation(cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Superseded while still queued; continue with the fetch that superseded it.
            }

            IGitModule currentModule = _moduleProvider.Get();
            Task<IReadOnlyList<GitWorktree>>? newest;
            lock (_sync)
            {
                newest = ReferenceEquals(currentModule, module) && ReferenceEquals(_fetchModule, module) ? _fetchTask : null;
            }

            if (newest is null || ReferenceEquals(newest, fetch))
            {
                return;
            }

            fetch = newest;
        }
    }

    /// <summary>
    ///  Clears the cached worktree list and invalidates the fetch chain when the repository
    ///  changes, so the previous repository's entries don't linger in the dropdown while the
    ///  new repository's fetch is pending (or indefinitely if it fails), and the new
    ///  repository's fetch runs immediately instead of chaining behind the previous
    ///  repository's in-flight (e.g. dead UNC) fetch. The previous value is retained only for
    ///  refreshes of the same repository.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            Worktrees = [];

            // Invalidate the old fetch chain: the in-flight fetch can no longer publish
            // (reset epoch bumped), a fetch still queued is cancelled and will be skipped, and
            // the next fetch no longer chains behind it, so a repository switch does not wait
            // for the previous repository's in-flight fetch to finish.
            _resetEpoch++;
            _fetchSequence.CancelCurrent();
            _fetchTask = null;
        }
    }

    // Must be called while holding _sync.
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
        int resetEpoch = _resetEpoch;

        // The fetch runs on a thread-pool thread, so the returned task completes without the
        // UI thread: the git call is synchronous, the publication is a plain reference write,
        // and a synchronous join of pending tree operations cannot stall on a UI
        // continuation. VSTHRD003: the work is started on the thread pool (inside
        // Task.Run), so the returned task cannot deadlock.
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
        Task<IReadOnlyList<GitWorktree>> fetchTask = Task.Run(
            () => FetchAndPublishAsync(previousTask, module, cancellationToken, resetEpoch));
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks
        _fetchTask = fetchTask;
        return fetchTask;
    }

    private async Task<IReadOnlyList<GitWorktree>> FetchAndPublishAsync(Task previousTask, IGitModule module, CancellationToken cancellationToken, int resetEpoch)
    {
        try
        {
            // The predecessor fetch runs on a thread-pool thread, so awaiting it cannot
            // deadlock.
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

        // Runs on a thread-pool thread, so the (potentially slow) git call never blocks the
        // UI.
        IReadOnlyList<GitWorktree> worktrees = module.GetWorktrees();

        // Publish unless the provider was reset or the repository changed since this fetch
        // started, so a previous repository's list never reappears after a switch. A newer
        // refresh still queued does not prevent publication: the fetches are serialized, so it
        // will publish after this one, and until then the dropdown shows this completed list.
        // The check and the assignment are done under the same lock as Reset, so a reset
        // cannot slip in between them.
        IGitModule currentModule = _moduleProvider.Get();
        lock (_sync)
        {
            if (_resetEpoch == resetEpoch && ReferenceEquals(currentModule, module))
            {
                Worktrees = worktrees;
            }
        }

        return worktrees;
    }

    public void Dispose() => _fetchSequence.Dispose();
}
