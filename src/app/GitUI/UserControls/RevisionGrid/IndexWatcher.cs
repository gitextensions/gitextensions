using GitCommands;
using GitExtensions.Extensibility.Git;

namespace GitUI.UserControls.RevisionGrid;

public class IndexChangedEventArgs : EventArgs
{
    public IndexChangedEventArgs(bool isIndexChanged)
    {
        IsIndexChanged = isIndexChanged;
    }

    public bool IsIndexChanged { get; }
}

public sealed class IndexWatcher : IDisposable
{
    public event EventHandler<IndexChangedEventArgs>? Changed;

    private readonly IGitUICommandsSource _uICommandsSource;
    private readonly object _syncRoot = new();
    private int _generation;
    private DateTime _watchedSinceUtc;

    private IGitModule Module => _uICommandsSource.UICommands.Module;

    public IndexWatcher(IGitUICommandsSource uiCommandsSource)
    {
        _uICommandsSource = uiCommandsSource;
        _uICommandsSource.UICommandsChanged += OnUICommandsChanged;
        GitIndexWatcher = new FileSystemWatcher();
        RefsWatcher = new FileSystemWatcher();
        WorktreesWatcher = new FileSystemWatcher();
        WorktreesDirectoryWatcher = new FileSystemWatcher();

        GitIndexWatcher.Changed += fileSystemWatcher_Changed;
        GitIndexWatcher.Renamed += fileSystemWatcher_Renamed;
        RefsWatcher.Changed += fileSystemWatcher_Changed;
        WorktreesWatcher.Changed += worktreesWatcher_Changed;
        WorktreesWatcher.Created += worktreesWatcher_Changed;
        WorktreesWatcher.Deleted += worktreesWatcher_Changed;
        WorktreesWatcher.Renamed += worktreesWatcher_Changed;
        WorktreesWatcher.Error += worktreesWatcher_Error;
        WorktreesDirectoryWatcher.Created += fileSystemWatcher_Changed;
        WorktreesDirectoryWatcher.Deleted += fileSystemWatcher_Changed;
        WorktreesDirectoryWatcher.Renamed += fileSystemWatcher_Changed;
    }

    private void OnUICommandsChanged(object? sender, GitUICommandsChangedEventArgs e)
    {
        Clear();
    }

    private void SetFileSystemWatcher()
    {
        if (!Module.IsValidGitWorkingDir())
        {
            GitIndexWatcher.EnableRaisingEvents = false;
            RefsWatcher.EnableRaisingEvents = false;
            WorktreesWatcher.EnableRaisingEvents = false;
            WorktreesDirectoryWatcher.EnableRaisingEvents = false;
            _worktreesPath = null;
        }
        else
        {
            try
            {
                _enabled = AppSettings.ShowGitStatusInBrowseToolbar;

                _gitDirPath = Module.WorkingDirGitDir;

                GitIndexWatcher.Path = _gitDirPath;
                GitIndexWatcher.Filter = "index";
                GitIndexWatcher.NotifyFilter = NotifyFilters.CreationTime | NotifyFilters.LastWrite | NotifyFilters.FileName;
                GitIndexWatcher.IncludeSubdirectories = false;
                GitIndexWatcher.EnableRaisingEvents = _enabled;

                RefsWatcher.Path = Path.Join(Module.GitCommonDirectory, "refs");
                RefsWatcher.IncludeSubdirectories = true;
                RefsWatcher.EnableRaisingEvents = _enabled;

                // "worktrees" is created by the first "git worktree add" and deleted with the last worktree,
                // so its creation is watched in its parent. Both watchers are started by the IndexChanged setter.
                // In a linked worktree, the HEAD of the main worktree is watched there too.
                _worktreesPath = null;
                WorktreesDirectoryWatcher.EnableRaisingEvents = false;
                WorktreesDirectoryWatcher.Path = Module.GitCommonDirectory;
                WorktreesDirectoryWatcher.Filters.Clear();
                WorktreesDirectoryWatcher.Filters.Add("worktrees");
                if (_gitDirPath != Module.GitCommonDirectory)
                {
                    WorktreesDirectoryWatcher.Filters.Add("HEAD");
                }

                WorktreesDirectoryWatcher.NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName;
                WorktreesDirectoryWatcher.IncludeSubdirectories = false;
                WorktreesWatcher.EnableRaisingEvents = false;
                WorktreesWatcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite;
                WorktreesWatcher.IncludeSubdirectories = true;
                _worktreesPath = Path.Join(Module.GitCommonDirectory, "worktrees");
            }
            catch
            {
                _enabled = false;
                _worktreesPath = null;
            }
        }
    }

    private bool _indexChanged;

    /// <summary>
    ///  Gets whether the index, any ref or any linked worktree has changed since the last <see cref="Reset"/>.
    /// </summary>
    public bool IndexChanged
    {
        get
        {
            if (!_enabled)
            {
                return true;
            }

            if (_gitDirPath != Module.WorkingDirGitDir)
            {
                return true;
            }

            return _indexChanged;
        }
        private set
        {
            _indexChanged = value;
            try
            {
                GitIndexWatcher.EnableRaisingEvents = !IndexChanged
                    && Directory.Exists(GitIndexWatcher.Path);
            }
            catch
            {
                GitIndexWatcher.EnableRaisingEvents = false;
            }

            // Restarted by each Reset() after a change, so that a recreated "worktrees" directory is watched, not the deleted one.
            string? worktreesPath = _worktreesPath;
            bool watchWorktrees = !IndexChanged && worktreesPath is not null;
            try
            {
                WorktreesDirectoryWatcher.EnableRaisingEvents = watchWorktrees;
            }
            catch
            {
                WorktreesDirectoryWatcher.EnableRaisingEvents = false;
            }

            try
            {
                _worktreesExisted = watchWorktrees && Directory.Exists(worktreesPath);
                if (_worktreesExisted)
                {
                    WorktreesWatcher.Path = worktreesPath!;
                }

                WorktreesWatcher.EnableRaisingEvents = _worktreesExisted;
            }
            catch
            {
                // E.g. deleted meanwhile, which WorktreesDirectoryWatcher reports
                WorktreesWatcher.EnableRaisingEvents = false;
            }

            Changed?.Invoke(this, new IndexChangedEventArgs(IndexChanged));
        }
    }

    private bool _enabled;
    private string? _gitDirPath;
    private string? _worktreesPath;
    private bool _worktreesExisted;
    private bool _disposed;
    private static readonly TimeSpan _fileTimeGranularity = TimeSpan.FromMilliseconds(20);
    private static readonly DateTime _missingFileTimeUtc = DateTime.FromFileTimeUtc(0);
    private DateTime _lastResetUtc;
    private FileSystemWatcher GitIndexWatcher { get; }
    private FileSystemWatcher RefsWatcher { get; }
    private FileSystemWatcher WorktreesWatcher { get; }
    private FileSystemWatcher WorktreesDirectoryWatcher { get; }

    private void fileSystemWatcher_Changed(object sender, FileSystemEventArgs e)
    {
        // The notifications are raised asynchronously on the thread pool and can arrive after Reset()
        // for changes made before it, e.g. by the fetch that triggered the refresh.
        // A no longer existing file, e.g. a *.lock file renamed to the ref, has the time 1601-01-01.
        // Use the time of its directory instead, which is updated by the rename.
        // (Check the time read instead of the existence before, else the file can vanish in between.)
        DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(e.FullPath);
        if (lastWriteTimeUtc == _missingFileTimeUtc)
        {
            lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(Path.GetDirectoryName(e.FullPath)!);
        }

        // Compare and set atomically with Reset(), else a stale notification can set the state after Reset() cleared it.
        lock (_syncRoot)
        {
            if (_disposed || lastWriteTimeUtc < _lastResetUtc)
            {
                return;
            }

            IndexChanged = true;
        }
    }

    private void fileSystemWatcher_Renamed(object sender, RenamedEventArgs e)
    {
        // Git writes "index.lock" and renames it over "index", which raises no Changed event for "index".
        // The Filter also matches renames away from "index", which are not index updates.
        // Handle it like a change, so that the same filtering of notifications applies.
        if (e.Name == "index")
        {
            fileSystemWatcher_Changed(sender, e);
        }
    }

    private void worktreesWatcher_Changed(object sender, FileSystemEventArgs e)
    {
        if (IsWorktreeChange(e.ChangeType, e.Name))
        {
            fileSystemWatcher_Changed(sender, e);
        }
    }

    private void worktreesWatcher_Error(object sender, ErrorEventArgs e)
    {
        // The "worktrees" directory has been deleted or events have been lost.
        lock (_syncRoot)
        {
            if (!_disposed)
            {
                IndexChanged = true;
            }
        }
    }

    /// <summary>
    ///  Gets whether a notification for <paramref name="name"/> (relative to "worktrees") is a change of the list of worktrees
    ///  or of the HEAD, lock or path of one, not one of the files which change while a worktree is used, like "index" or "logs/HEAD".
    /// </summary>
    private static bool IsWorktreeChange(WatcherChangeTypes changeType, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        int separator = name.IndexOfAny(['\\', '/']);
        if (separator < 0)
        {
            // A worktree has been added or removed. "Changed" is raised for its directory whenever any file in it is written.
            return changeType != WatcherChangeTypes.Changed;
        }

        return name.AsSpan(separator + 1) is "HEAD" or "locked" or "gitdir";
    }

    /// <summary>
    /// Reenable indexwatcher (if disabled), reset icon.
    /// </summary>
    public void Reset()
    {
        lock (_syncRoot)
        {
            ++_generation;

            // File times are set with the coarse system clock tick (15.6 ms by default), DateTime.UtcNow is precise.
            // Do not ignore changes made just after the reset.
            _lastResetUtc = DateTime.UtcNow - _fileTimeGranularity;
            RefreshWatcher();
            IndexChanged = false;
        }
    }

    /// <summary>
    /// Like <see cref="Reset"/>, but to be run in the background, e.g. by <see cref="ThreadHelper.FileAndForget(Func{Task})"/>:
    /// the git command for the common git directory of <paramref name="module"/> is run on the calling thread.
    /// The watchers are changed on the UI thread, like when the repo is switched,
    /// and only if <paramref name="module"/> is still the current module.
    /// </summary>
    public async Task ResetAsync(IGitModule module, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = module.GitCommonDirectory;

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (ReferenceEquals(module, Module))
        {
            Reset();
        }
    }

    /// <summary>
    /// Disable events, reset icon.
    /// </summary>
    public void Clear()
    {
        lock (_syncRoot)
        {
            ++_generation;
            GitIndexWatcher.EnableRaisingEvents = false;
            RefsWatcher.EnableRaisingEvents = false;
            WorktreesWatcher.EnableRaisingEvents = false;
            WorktreesDirectoryWatcher.EnableRaisingEvents = false;
            IndexChanged = false;
        }
    }

    private void RefreshWatcher()
    {
        if (_gitDirPath != Module.WorkingDirGitDir || _enabled != AppSettings.ShowGitStatusInBrowseToolbar)
        {
            SetFileSystemWatcher();
        }

        _watchedSinceUtc = DateTime.UtcNow;
    }

    /// <summary>
    ///  Marks the index as changed if the index, a ref or a linked worktree has been modified since the last <see cref="Reset"/>
    ///  in a WSL repo, where the <see cref="FileSystemWatcher"/>s may not report changes
    ///  (https://github.com/microsoft/WSL/issues/4581).
    /// </summary>
    /// <remarks>
    ///  Only file and directory times are compared, no git command is run and the revisions are not reloaded.
    ///  Performs file system I/O, so call it from a background thread.
    /// </remarks>
    public void DetectUnreportedChangesInWsl()
    {
        string gitDirPath;
        DateTime watchedSinceUtc;
        int generation;
        bool worktreesExisted;
        lock (_syncRoot)
        {
            if (!_enabled || _indexChanged || _gitDirPath is null || !PathUtil.IsWslPath(_gitDirPath))
            {
                return;
            }

            gitDirPath = _gitDirPath;
            watchedSinceUtc = _watchedSinceUtc;
            generation = _generation;
            worktreesExisted = _worktreesExisted;
        }

        if (!HasChangedSince(gitDirPath, Module.GitCommonDirectory, watchedSinceUtc, worktreesExisted))
        {
            return;
        }

        lock (_syncRoot)
        {
            // The scan runs concurrently with the UI thread. Discard its result if the watcher has been reset, cleared or disposed meanwhile,
            // otherwise a change which has already been handled by a refresh would mark the index as changed again.
            if (_enabled && generation == _generation)
            {
                IndexChanged = true;
            }
        }
    }

    private static bool HasChangedSince(string gitDirPath, string gitCommonDirPath, DateTime sinceUtc, bool worktreesExisted)
    {
        try
        {
            if (File.GetLastWriteTimeUtc(Path.Join(gitDirPath, "index")) > sinceUtc
                || File.GetLastWriteTimeUtc(Path.Join(gitDirPath, "HEAD")) > sinceUtc
                || File.GetLastWriteTimeUtc(Path.Join(gitCommonDirPath, "HEAD")) > sinceUtc
                || File.GetLastWriteTimeUtc(Path.Join(gitCommonDirPath, "packed-refs")) > sinceUtc)
            {
                return true;
            }

            // Git updates a loose ref by renaming "<ref>.lock" over it, which updates the time of the containing directory,
            // so the directories need to be checked only, not the probably many ref files.
            string refsPath = Path.Join(gitCommonDirPath, "refs");
            if (Directory.GetLastWriteTimeUtc(refsPath) > sinceUtc
                || Directory.EnumerateDirectories(refsPath, "*", SearchOption.AllDirectories)
                    .Any(directory => Directory.GetLastWriteTimeUtc(directory) > sinceUtc))
            {
                return true;
            }

            // A worktree added or removed updates the time of "worktrees", which is deleted with the last worktree.
            // The directory of a worktree changes whenever it is used, so check the files only (a deleted "locked" file is not detected).
            string worktreesPath = Path.Join(gitCommonDirPath, "worktrees");
            if (!Directory.Exists(worktreesPath))
            {
                return worktreesExisted;
            }

            return Directory.GetLastWriteTimeUtc(worktreesPath) > sinceUtc
                || Directory.EnumerateDirectories(worktreesPath)
                    .Any(worktree => File.GetLastWriteTimeUtc(Path.Join(worktree, "HEAD")) > sinceUtc
                        || File.GetLastWriteTimeUtc(Path.Join(worktree, "locked")) > sinceUtc
                        || File.GetLastWriteTimeUtc(Path.Join(worktree, "gitdir")) > sinceUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        // Under the lock, so that a notification being handled does not use the watchers meanwhile.
        lock (_syncRoot)
        {
            _enabled = false;
            _disposed = true;

            GitIndexWatcher.EnableRaisingEvents = false;
            RefsWatcher.EnableRaisingEvents = false;
            WorktreesWatcher.EnableRaisingEvents = false;
            WorktreesDirectoryWatcher.EnableRaisingEvents = false;
            GitIndexWatcher.Changed -= fileSystemWatcher_Changed;
            GitIndexWatcher.Renamed -= fileSystemWatcher_Renamed;
            RefsWatcher.Changed -= fileSystemWatcher_Changed;
            WorktreesWatcher.Changed -= worktreesWatcher_Changed;
            WorktreesWatcher.Created -= worktreesWatcher_Changed;
            WorktreesWatcher.Deleted -= worktreesWatcher_Changed;
            WorktreesWatcher.Renamed -= worktreesWatcher_Changed;
            WorktreesWatcher.Error -= worktreesWatcher_Error;
            WorktreesDirectoryWatcher.Created -= fileSystemWatcher_Changed;
            WorktreesDirectoryWatcher.Deleted -= fileSystemWatcher_Changed;
            WorktreesDirectoryWatcher.Renamed -= fileSystemWatcher_Changed;
            GitIndexWatcher.Dispose();
            RefsWatcher.Dispose();
            WorktreesWatcher.Dispose();
            WorktreesDirectoryWatcher.Dispose();
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(IndexWatcher indexWatcher)
    {
        public DateTime LastResetUtc => indexWatcher._lastResetUtc;

        public static bool HasChangedSince(string gitDirPath, string gitCommonDirPath, DateTime sinceUtc, bool worktreesExisted = false)
            => IndexWatcher.HasChangedSince(gitDirPath, gitCommonDirPath, sinceUtc, worktreesExisted);

        public static bool IsWorktreeChange(WatcherChangeTypes changeType, string? name)
            => IndexWatcher.IsWorktreeChange(changeType, name);

        public void RaiseWorktreesError()
            => indexWatcher.worktreesWatcher_Error(indexWatcher, new ErrorEventArgs(new IOException()));

        public void RaiseChanged(string fullPath)
            => indexWatcher.fileSystemWatcher_Changed(indexWatcher, new FileSystemEventArgs(WatcherChangeTypes.Changed, Path.GetDirectoryName(fullPath)!, Path.GetFileName(fullPath)));
    }
}
