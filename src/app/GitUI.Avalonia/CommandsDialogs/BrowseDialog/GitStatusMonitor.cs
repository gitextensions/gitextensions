using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.NBugReports;
using Microsoft.VisualStudio.Threading;

namespace GitUI.CommandsDialogs.BrowseDialog;

/// <summary>
///  Watches the active repository and publishes its parsed working-directory status.
/// </summary>
public sealed partial class GitStatusMonitor : IDisposable
{
    /// <summary>
    /// We often change several files at once.
    /// Short delay before we try to get the status.
    /// </summary>
    private const int InteractiveUpdateDelay = 200;

    /// <summary>
    /// We often change several files at once.
    /// Wait a second so they're all changed before we try to get the status.
    /// </summary>
    private const int FileChangedUpdateDelay = 1000;

    /// <summary>
    /// Minimum interval between subsequent updates.
    /// </summary>
    private const int MinUpdateInterval = 30000;

    /// <summary>
    /// Update every 5min, just to make sure something didn't slip through the cracks.
    /// </summary>
    private const int PeriodicUpdateInterval = 5 * 60 * 1000;

    /// <summary>
    /// Periodic update in WSL, where FileSystemWatcher may not report changes
    /// https://github.com/microsoft/WSL/issues/4581
    /// </summary>
    private const int PeriodicUpdateIntervalWSL = 60 * 1000;

    /// <summary>
    /// The number how often an update must fail in a row until the monitoring is stopped.
    /// </summary>
    private const int _maxConsecutiveErrors = 3;

    /// <summary>
    /// git-status command is running and no cancellation has been requested
    /// </summary>
    private bool _commandIsRunningAndNotCancelled;

    /// <summary>
    /// The number of consecutive update failures.
    /// </summary>
    private int _consecutiveErrorCount;

    private readonly FileSystemWatcher _workTreeWatcher = new();
    private readonly FileSystemWatcher _gitDirWatcher = new();
    private readonly DispatcherTimer _timerRefresh;
    private readonly TaskManager _taskManager = ThreadHelper.CreateTaskManager();
    private bool _isFirstPostRepoChanged;
    private string? _gitPath;
    private string? _submodulesPath;
    private readonly Lock _statusSequenceLock = new();
    private readonly CancellationTokenSequence _statusSequence = new();
    private readonly GetAllChangedFilesOutputParser _getAllChangedFilesOutputParser;
    private readonly Func<bool> _isMinimized;
    private Action? _detachCommands;
    private bool _disposed;

    // Timestamps to schedule status updates, limit the update interval dynamically
    // Note that TickCount wraps after 25 days uptime, always compare diff

    /// <summary>
    /// Next scheduled update time
    /// </summary>
    private int _nextUpdateTime;

    /// <summary>
    /// Earliest time for an scheduled update (interactive requests bypasses this)
    /// </summary>
    private int _nextEarliestTime;
    private GitStatusMonitorState _currentStatus;

    public bool Active
    {
        get => CurrentStatus != GitStatusMonitorState.Stopped;
        set => CurrentStatus = value ? GitStatusMonitorState.Running : GitStatusMonitorState.Stopped;
    }

    /// <summary>
    /// Occurs whenever git status monitor state changes.
    /// </summary>
    public event EventHandler<GitStatusMonitorStateEventArgs>? GitStatusMonitorStateChanged;

    /// <summary>
    /// Occurs whenever current working directory status changes.
    /// </summary>
    public event EventHandler<GitWorkingDirectoryStatusEventArgs?>? GitWorkingDirectoryStatusChanged;

    public GitStatusMonitor(IGitUICommandsSource commandsSource, Func<bool> isMinimized)
    {
        _isMinimized = isMinimized;
        _timerRefresh = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(InteractiveUpdateDelay / 2),
        };
        _timerRefresh.Tick += TimerRefreshTick;

        CurrentStatus = GitStatusMonitorState.Stopped;

        // Setup a file watcher to detect changes to our files. When they
        // change, we'll update our status.
        _workTreeWatcher.EnableRaisingEvents = false;
        _workTreeWatcher.Changed += WorkTreeChanged;
        _workTreeWatcher.Created += WorkTreeChanged;
        _workTreeWatcher.Deleted += WorkTreeChanged;
        _workTreeWatcher.Renamed += WorkTreeChanged;
        _workTreeWatcher.Error += WorkTreeWatcherError;
        _workTreeWatcher.IncludeSubdirectories = true;
        _workTreeWatcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite;

        // Setup a file watcher to detect changes to the .git repo files. When they
        // change, we'll update our status.
        _gitDirWatcher.EnableRaisingEvents = false;
        _gitDirWatcher.Changed += GitDirChanged;
        _gitDirWatcher.Created += GitDirChanged;
        _gitDirWatcher.Deleted += GitDirChanged;
        _gitDirWatcher.Error += WorkTreeWatcherError;
        _gitDirWatcher.IncludeSubdirectories = true;
        _gitDirWatcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite;

        Init(commandsSource);
        _getAllChangedFilesOutputParser = new GetAllChangedFilesOutputParser(() => commandsSource.UICommands.Module);

        return;

        void WorkTreeWatcherError(object? sender, ErrorEventArgs e)
        {
            // Called for instance at buffer overflow
            ScheduleNextUpdateTime(FileChangedUpdateDelay);
        }

        void GitDirChanged(object? sender, FileSystemEventArgs e)
        {
            if (_gitPath is null)
            {
                return;
            }

            // git directory changed
            if (string.Equals(e.FullPath, _gitPath, PathComparison))
            {
                return;
            }

            // files created by git commands that queries the daemon (e.g. by git-status)
            if (string.Equals(Path.GetFileName(e.FullPath), "index.lock", PathComparison)
                || IsFsMonitorDaemonPath(e.FullPath, _gitPath))
            {
                return;
            }

            if (_submodulesPath is not null
                && IsSameOrDescendantPath(e.FullPath, _submodulesPath)
                && Directory.Exists(e.FullPath))
            {
                // submodules directory's subdir changed
                // cut/paste/rename/delete operations are not expected on directories inside nested .git dirs
                return;
            }

            _gitDirWatcher.EnableRaisingEvents = false;
            ScheduleNextUpdateTime(FileChangedUpdateDelay);
        }

        void WorkTreeChanged(object? sender, FileSystemEventArgs e)
        {
            if (_gitPath is not null && IsSameOrDescendantPath(e.FullPath, _gitPath))
            {
                GitDirChanged(sender, e);
                return;
            }

            if (string.Equals(Path.GetFileName(e.FullPath), ".git", PathComparison))
            {
                // new submodule .git file
                return;
            }

            // old submodule files
            if ((string.Equals(Path.GetFileName(e.FullPath), "index.lock", PathComparison)
                 && string.Equals(Path.GetFileName(Path.GetDirectoryName(e.FullPath)), ".git", PathComparison))
                || IsNestedFsMonitorDaemonPath(e.FullPath, _workTreeWatcher.Path))
            {
                return;
            }

            _workTreeWatcher.EnableRaisingEvents = false;
            ScheduleNextUpdateTime(FileChangedUpdateDelay);
        }
    }

    // The cookies directory, relative to the git directory, of the daemon of the repository, of a linked worktree or of a submodule
    [GeneratedRegex(@"^(worktrees/[^/]+/)?(modules/.+/)?fsmonitor--daemon/cookies(/[^/]+)?$", RegexOptions.ExplicitCapture)]
    private static partial Regex FsMonitorDaemonPathRegex { get; }

    /// <summary>
    ///  Determines whether <paramref name="path"/> is the cookies directory of a <c>git fsmonitor--daemon</c>
    ///  in <paramref name="gitDir"/> or a file in it.
    /// </summary>
    /// <remarks>
    ///  Every git command which queries the daemon creates and deletes a cookie file.
    ///  These must not trigger a status update, otherwise every status update would schedule the next one.
    /// </remarks>
    private static bool IsFsMonitorDaemonPath(ReadOnlySpan<char> path, ReadOnlySpan<char> gitDir)
    {
        gitDir = gitDir.TrimEnd(Path.DirectorySeparatorChar);
        if (path.Length <= gitDir.Length + 1
            || path[gitDir.Length] != Path.DirectorySeparatorChar
            || !path.StartsWith(gitDir, PathComparison))
        {
            return false;
        }

        // FileSystemWatcher uses the platform separator. Normalize Windows paths for the portable regex.
        ReadOnlySpan<char> relativePath = path[(gitDir.Length + 1)..];
        return OperatingSystem.IsWindows()
            ? FsMonitorDaemonPathRegex.IsMatch(relativePath.ToString().Replace('\\', '/'))
            : FsMonitorDaemonPathRegex.IsMatch(relativePath);
    }

    /// <summary>
    ///  Like <see cref="IsFsMonitorDaemonPath"/> for an old submodule, which has its own <c>.git</c> directory in <paramref name="workTreeDir"/>.
    /// </summary>
    private static bool IsNestedFsMonitorDaemonPath(ReadOnlySpan<char> path, ReadOnlySpan<char> workTreeDir)
    {
        string gitDirName = $"{Path.DirectorySeparatorChar}.git";

        // Search behind the working directory
        int start = workTreeDir.TrimEnd(Path.DirectorySeparatorChar).Length;
        if (path.Length <= start)
        {
            return false;
        }

        int index = path[start..].IndexOf(gitDirName + Path.DirectorySeparatorChar, StringComparison.Ordinal);

        return index >= 0 && IsFsMonitorDaemonPath(path, path[..(start + index + gitDirName.Length)]);
    }

    public void InvalidateGitWorkingDirectoryStatus()
    {
        GitWorkingDirectoryStatusChanged?.Invoke(this, null);
    }

    public void RequestRefresh()
    {
        ScheduleNextInteractiveTime();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _detachCommands?.Invoke();
        _detachCommands = null;
        UICommandsSource = null;

        _currentStatus = GitStatusMonitorState.Stopped;
        _timerRefresh.Stop();
        _timerRefresh.Tick -= TimerRefreshTick;
        lock (_statusSequenceLock)
        {
            _statusSequence.CancelCurrent();
            _commandIsRunningAndNotCancelled = false;
        }

        _taskManager.JoinPendingOperations();
        _workTreeWatcher.Dispose();
        _gitDirWatcher.Dispose();
        _statusSequence.Dispose();
    }

    private void EnableRaisingEvents()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _workTreeWatcher.EnableRaisingEvents = Directory.Exists(_workTreeWatcher.Path);
            _gitDirWatcher.EnableRaisingEvents = Directory.Exists(_gitDirWatcher.Path)
                && !IsSameOrDescendantPath(_gitDirWatcher.Path, _workTreeWatcher.Path);
        }
        catch
        {
            _workTreeWatcher.EnableRaisingEvents = false;
            _gitDirWatcher.EnableRaisingEvents = false;
        }
    }

    private GitStatusMonitorState CurrentStatus
    {
        get => _currentStatus;
        set
        {
            ThreadHelper.AssertOnUIThread();
            if (_disposed)
            {
                return;
            }

            GitStatusMonitorState previousStatus = _currentStatus;
            _currentStatus = value;
            switch (_currentStatus)
            {
                case GitStatusMonitorState.Stopped:
                    _timerRefresh.Stop();
                    _workTreeWatcher.EnableRaisingEvents = false;
                    _gitDirWatcher.EnableRaisingEvents = false;
                    _consecutiveErrorCount = 0;

                    if (_currentStatus != previousStatus)
                    {
                        lock (_statusSequenceLock)
                        {
                            if (_commandIsRunningAndNotCancelled)
                            {
                                _statusSequence.CancelCurrent();
                                _commandIsRunningAndNotCancelled = false;
                            }
                        }

                        InvalidateGitWorkingDirectoryStatus();
                    }

                    break;

                case GitStatusMonitorState.Paused:
                    _timerRefresh.Stop();
                    _workTreeWatcher.EnableRaisingEvents = false;
                    _gitDirWatcher.EnableRaisingEvents = false;

                    // An in-flight native status command can finish while checkout is changing the worktree.
                    lock (_statusSequenceLock)
                    {
                        if (_commandIsRunningAndNotCancelled)
                        {
                            _statusSequence.CancelCurrent();
                            _commandIsRunningAndNotCancelled = false;
                        }
                    }

                    break;

                case GitStatusMonitorState.Inactive:
                    if (_currentStatus != previousStatus)
                    {
                        InvalidateGitWorkingDirectoryStatus();
                    }

                    break;

                case GitStatusMonitorState.Running:
                    if (previousStatus == GitStatusMonitorState.Inactive
                        || previousStatus == GitStatusMonitorState.Running)
                    {
                        // Timer is already running, schedule a new command only if a command is not running,
                        // to avoid that many commands are started (and cancelled) if quickly switching Inactive/Running
                        // If data has changed when Inactive it should be updated by normal means
                        if (!_commandIsRunningAndNotCancelled)
                        {
                            ScheduleNextInteractiveTime();
                        }

                        break;
                    }

                    EnableRaisingEvents();

                    // An interactive update may be requested separately
                    ScheduleNextInteractiveTime(FileChangedUpdateDelay);
                    _timerRefresh.Start();
                    break;

                default:
                    throw new NotSupportedException();
            }

            GitStatusMonitorStateChanged?.Invoke(this, new GitStatusMonitorStateEventArgs(_currentStatus));
        }
    }

    private IGitModule? Module => UICommandsSource?.UICommands.Module;

    private IGitUICommandsSource? UICommandsSource { get; set; }

    private void Init(IGitUICommandsSource commandsSource)
    {
        UICommandsSource = commandsSource ?? throw new ArgumentNullException(nameof(commandsSource));
        UICommandsSource.UICommandsChanged += commandsSource_GitUICommandsChanged;
        commandsSource_activate(commandsSource);
        _detachCommands = () =>
        {
            commandsSource.UICommandsChanged -= commandsSource_GitUICommandsChanged;
            commandsSource_deactivate(commandsSource.UICommands);
        };

        return;

        void commandsSource_GitUICommandsChanged(object? sender, GitUICommandsChangedEventArgs e)
        {
            if (e.OldCommands is not null)
            {
                commandsSource_deactivate(e.OldCommands);
            }

            if (sender is IGitUICommandsSource source)
            {
                // Native status work from the previous repository must release the running slot.
                CurrentStatus = GitStatusMonitorState.Stopped;
                commandsSource_activate(source);
            }
        }

        void commandsSource_activate(IGitUICommandsSource sender)
        {
            IGitUICommands newCommands = sender.UICommands;
            newCommands.PreCheckoutBranch += GitUICommands_PreCheckout;
            newCommands.PreCheckoutRevision += GitUICommands_PreCheckout;
            newCommands.PostCheckoutBranch += GitUICommands_PostCheckout;
            newCommands.PostCheckoutRevision += GitUICommands_PostCheckout;
            newCommands.PostRepositoryChanged += GitUICommands_PostRepositoryChanged;

            IGitModule module = newCommands.Module;
            StartWatchingChanges(module.WorkingDir, module.WorkingDirGitDir);
        }

        void commandsSource_deactivate(IGitUICommands commands)
        {
            commands.PreCheckoutBranch -= GitUICommands_PreCheckout;
            commands.PreCheckoutRevision -= GitUICommands_PreCheckout;
            commands.PostCheckoutBranch -= GitUICommands_PostCheckout;
            commands.PostCheckoutRevision -= GitUICommands_PostCheckout;
            commands.PostRepositoryChanged -= GitUICommands_PostRepositoryChanged;
        }

        void GitUICommands_PreCheckout(object? sender, GitUIEventArgs e)
        {
            // The native modal can switch command sources before the original checkout finishes.
            if (ReferenceEquals(e.GitUICommands, UICommandsSource?.UICommands)
                && CurrentStatus is GitStatusMonitorState.Running or GitStatusMonitorState.Inactive)
            {
                CurrentStatus = GitStatusMonitorState.Paused;
            }
        }

        void GitUICommands_PostCheckout(object? sender, GitUIPostActionEventArgs e)
        {
            if (ReferenceEquals(e.GitUICommands, UICommandsSource?.UICommands)
                && CurrentStatus != GitStatusMonitorState.Stopped)
            {
                CurrentStatus = GitStatusMonitorState.Running;
            }
        }

        void GitUICommands_PostRepositoryChanged(object? sender, GitUIEventArgs e)
        {
            if (!ReferenceEquals(e.GitUICommands, UICommandsSource?.UICommands))
            {
                return;
            }

            lock (_statusSequenceLock)
            {
                // First time after open a repo, trigger an update with locked buffers (to speed up subsequent updates)
                _isFirstPostRepoChanged = true;
            }
        }
    }

    private static StringComparison PathComparison
        => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsSameOrDescendantPath(string path, string directory)
    {
        string relativePath = Path.GetRelativePath(directory, path);
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private void StartWatchingChanges(string workTreePath, string gitDirPath)
    {
        try
        {
            bool isValidGitDir = !string.IsNullOrEmpty(gitDirPath) && Directory.Exists(gitDirPath);
            if (!string.IsNullOrEmpty(workTreePath)
                && Directory.Exists(workTreePath)
                && (isValidGitDir || PathUtil.IsWslLink(gitDirPath)))
            {
                _workTreeWatcher.Path = workTreePath;
                _gitPath = PathUtil.RemoveTrailingPathSeparator(gitDirPath);
                if (isValidGitDir)
                {
                    _gitDirWatcher.Path = PathUtil.RemoveTrailingPathSeparator(gitDirPath);
                    _submodulesPath = Path.Join(_gitPath, "modules");
                }
                else
                {
                    // WSL link, FileSystemWatcher will throw on directories that are symbolic links
                    _gitDirWatcher.Path = workTreePath;
                    _submodulesPath = Path.Join(gitDirPath, "modules");
                }

                CurrentStatus = GitStatusMonitorState.Running;
            }
            else
            {
                CurrentStatus = GitStatusMonitorState.Stopped;
            }
        }
        catch
        {
            // no-op
            CurrentStatus = GitStatusMonitorState.Stopped;
        }
    }

    private void Update()
    {
        ThreadHelper.AssertOnUIThread();

        if (CurrentStatus is not (GitStatusMonitorState.Running or GitStatusMonitorState.Inactive))
        {
            return;
        }

        IGitUICommandsSource? commandsSource = UICommandsSource;
        IGitModule? activeModule = Module;
        if (commandsSource is null || activeModule is null)
        {
            return;
        }

        if (_isMinimized() || commandsSource.UICommands.RepoChangedNotifier.IsLocked)
        {
            // No run for minimized,
            // don't update status while repository is being modified by GitExt,
            // repository status may change after these actions.
            if (CurrentStatus == GitStatusMonitorState.Running)
            {
                CurrentStatus = GitStatusMonitorState.Inactive;
            }

            return;
        }

        if (CurrentStatus == GitStatusMonitorState.Inactive)
        {
            // Schedule a new update
            CurrentStatus = GitStatusMonitorState.Running;
        }

        int commandStartTime = Environment.TickCount;
        if (_nextUpdateTime - commandStartTime > 0)
        {
            return;
        }

        IGitModule module;
        CancellationToken cancellationToken;
        bool noLocks;

        lock (_statusSequenceLock)
        {
            if (_disposed || _commandIsRunningAndNotCancelled)
            {
                return;
            }

            if (!Directory.Exists(_workTreeWatcher.Path) || activeModule.IsBareRepository())
            {
                // The directory no longer exists, watcher cannot be enabled
                return;
            }

            EnableRaisingEvents();

            // capture a consistent state in the main thread
            module = activeModule;
            noLocks = !_isFirstPostRepoChanged;
            cancellationToken = _statusSequence.Next();
            _commandIsRunningAndNotCancelled = true;

            // Schedule periodic update, even if we don't know that anything changed
            _nextUpdateTime = commandStartTime
                + (PathUtil.IsWslPath(_workTreeWatcher.Path) ? PeriodicUpdateIntervalWSL : PeriodicUpdateInterval);
            _nextEarliestTime = commandStartTime + MinUpdateInterval;
            _isFirstPostRepoChanged = false;
        }

        _taskManager.FileAndForget(async () =>
        {
            try
            {
                // Starting Git can block before its asynchronous result is available.
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                cancellationToken.ThrowIfCancellationRequested();

                ArgumentString command = Commands.GetAllChangedFiles(
                    excludeIgnoredFiles: true,
                    UntrackedFilesMode.Default,
                    noLocks: noLocks);
                ExecutionResult result = await module.GitExecutable.ExecuteAsync(
                    command,
                    cancellationToken: cancellationToken);

                IReadOnlyList<GitItemStatus>? changedFiles = result.ExitedSuccessfully
                    ? _getAllChangedFilesOutputParser.Parse(result.StandardOutput)
                    : null;
                await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                if (!ReferenceEquals(module, Module))
                {
                    return;
                }

                _consecutiveErrorCount = 0;
                if (changedFiles is not null)
                {
                    // Update callers only while the native status request still belongs to the correct module.
                    GitWorkingDirectoryStatusChanged?.Invoke(
                        this,
                        new GitWorkingDirectoryStatusEventArgs(changedFiles));
                }
            }
            catch (OperationCanceledException)
            {
                // No action
            }
            catch (Exception exception)
            {
                try
                {
                    await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    if (!ReferenceEquals(module, Module))
                    {
                        return;
                    }

                    if (exception.Message?.Contains(BugReportInvoker.DubiousOwnershipSecurityConfigString) is true)
                    {
                        BugReportInvoker.Report(exception, isTerminating: false);
                    }
                    else
                    {
                        Trace.WriteLine(exception.Message);
                    }

                    if (++_consecutiveErrorCount < _maxConsecutiveErrors)
                    {
                        // Try again
                        ScheduleNextInteractiveTime();
                        return;
                    }

                    // Avoid possible popups on every file changes
                    CurrentStatus = GitStatusMonitorState.Stopped;
                }
                catch
                {
                    // No action
                }
            }
            finally
            {
                lock (_statusSequenceLock)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _commandIsRunningAndNotCancelled = false;
                        if (ReferenceEquals(module, Module))
                        {
                            // Adjust the min time to next update
                            int endTime = Environment.TickCount;
                            int commandTime = endTime - commandStartTime;
                            int minimumDelay = Math.Max(MinUpdateInterval, 2 * commandTime);
                            _nextEarliestTime = endTime + minimumDelay;
                            if (_nextUpdateTime - commandStartTime < _nextEarliestTime - commandStartTime)
                            {
                                // Postpone the requested update
                                _nextUpdateTime = _nextEarliestTime;
                            }
                        }
                    }
                }
            }
        });
    }

    /// <summary>
    /// Schedule a status update after the specified delay
    /// Do not change if a value is already set at a earlier time,
    /// but respect the minimal (dynamic) update times between updates.
    /// </summary>
    /// <param name="delay">delay in milliseconds.</param>
    private void ScheduleNextUpdateTime(int delay)
    {
        lock (_statusSequenceLock)
        {
            // Enforce a minimal time between updates, to not update too frequently
            int ticks = Environment.TickCount;
            int currentDelay = _nextUpdateTime - ticks;
            int minimumDelay = Math.Max(delay, _nextEarliestTime - ticks);
            if (minimumDelay < currentDelay)
            {
                _nextUpdateTime = ticks + minimumDelay;
            }
        }
    }

    private void TimerRefreshTick(object? sender, EventArgs e)
    {
        Update();
    }

    /// <summary>
    /// Schedule a status update from interactive changes (repo changed or refreshed)
    /// Cancel any ongoing requests.
    /// A short delay is added.
    /// </summary>
    /// <param name="delay">delay in milliseconds.</param>
    private void ScheduleNextInteractiveTime(int delay = InteractiveUpdateDelay)
    {
        // Start commands, also if running already
        lock (_statusSequenceLock)
        {
            if (_disposed)
            {
                return;
            }

            _statusSequence.CancelCurrent();
            _commandIsRunningAndNotCancelled = false;

            int ticks = Environment.TickCount;
            _nextEarliestTime = ticks + MinUpdateInterval;
            int currentDelay = _nextUpdateTime - ticks;
            if (delay < currentDelay)
            {
                _nextUpdateTime = ticks + delay;
            }
        }
    }

    internal static class TestAccessor
    {
        internal static bool IsFsMonitorDaemonPath(string path, string gitDir)
            => GitStatusMonitor.IsFsMonitorDaemonPath(path, gitDir);

        internal static bool IsNestedFsMonitorDaemonPath(string path, string workTreeDir)
            => GitStatusMonitor.IsNestedFsMonitorDaemonPath(path, workTreeDir);
    }
}
