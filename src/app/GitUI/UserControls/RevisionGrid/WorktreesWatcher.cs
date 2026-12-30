namespace GitUI.UserControls.RevisionGrid;

/// <summary>
///  Watches the git directory of a repo for worktrees which are added, removed, moved, locked or unlocked, or whose HEAD changes.
/// </summary>
/// <remarks>
///  It is started once per repo in the background and then runs until it is disposed,
///  so that neither opening a repo nor refreshing the revisions waits for it.
/// </remarks>
internal sealed class WorktreesWatcher : IDisposable
{
    private const string HeadFileName = "HEAD";
    private const string WorktreesDirectoryName = "worktrees";

    private readonly string _gitCommonDirPath;
    private readonly bool _watchMainWorktreeHead;
    private readonly string _worktreesPath;

    /// <summary>
    ///  Serializes <see cref="StartContentWatcher"/>. Held during file system I/O, so it must not be taken by <see cref="Dispose"/>.
    /// </summary>
    private readonly object _startLock = new();

    /// <summary>
    ///  Protects the fields below.
    /// </summary>
    private readonly object _syncRoot = new();
    private bool _disposed;
    private volatile bool _hasFailed;
    private FileSystemWatcher? _contentWatcher;
    private FileSystemWatcher? _directoryWatcher;

    /// <param name="gitDirPath">The git directory of the current worktree.</param>
    /// <param name="gitCommonDirPath">The common git directory of all worktrees.</param>
    public WorktreesWatcher(string gitDirPath, string gitCommonDirPath)
    {
        _gitCommonDirPath = gitCommonDirPath;
        _watchMainWorktreeHead = Path.TrimEndingDirectorySeparator(gitDirPath) != Path.TrimEndingDirectorySeparator(gitCommonDirPath);
        _worktreesPath = Path.Join(gitCommonDirPath, WorktreesDirectoryName);
    }

    /// <summary>
    ///  Raised on the thread pool with the path of the file or directory whose time tells when the change has been made.
    /// </summary>
    public event EventHandler<string>? Changed;

    /// <summary>
    ///  Raised on the thread pool if changes may not have been reported. Use <see cref="HasChangedSince(DateTime)"/> to detect them.
    /// </summary>
    public event EventHandler? NotificationsLost;

    /// <summary>
    ///  Gets whether watching could not be started or has been aborted, e.g. by a lost network connection, so that a new instance is needed.
    /// </summary>
    public bool HasFailed => _hasFailed;

    /// <summary>
    ///  Starts watching. Performs file system I/O, so call it from a background thread.
    /// </summary>
    public void Start()
    {
        // "worktrees" is created with the first linked worktree and deleted with the last one, so watch its parent, too.
        // Start with the parent in order not to miss the creation.
        FileSystemWatcher? watcher = TryStart(_gitCommonDirPath, watcher =>
        {
            watcher.Filters.Add(WorktreesDirectoryName);
            watcher.NotifyFilter = NotifyFilters.DirectoryName;
            if (_watchMainWorktreeHead)
            {
                watcher.Filters.Add(HeadFileName);
                watcher.NotifyFilter |= NotifyFilters.FileName;
            }

            watcher.Created += directoryWatcher_Changed;
            watcher.Deleted += directoryWatcher_Changed;
            watcher.Renamed += directoryWatcher_Changed;
            watcher.Error += directoryWatcher_Error;
        });

        if (watcher is null)
        {
            _hasFailed = true;
        }

        Replace(ref _directoryWatcher, watcher);
        StartContentWatcher();
    }

    public void Dispose()
    {
        FileSystemWatcher? contentWatcher;
        FileSystemWatcher? directoryWatcher;
        lock (_syncRoot)
        {
            _disposed = true;
            (contentWatcher, _contentWatcher) = (_contentWatcher, null);
            (directoryWatcher, _directoryWatcher) = (_directoryWatcher, null);
        }

        contentWatcher?.Dispose();
        directoryWatcher?.Dispose();
    }

    /// <summary>
    ///  Gets whether a change of the worktrees can be told from the file and directory times.
    /// </summary>
    public bool HasChangedSince(DateTime sinceUtc) => HasChangedSince(_gitCommonDirPath, sinceUtc);

    /// <inheritdoc cref="HasChangedSince(DateTime)"/>
    /// <remarks>Unlocking a worktree and removing the last linked worktree are not detected.</remarks>
    public static bool HasChangedSince(string gitCommonDirPath, DateTime sinceUtc)
    {
        try
        {
            if (File.GetLastWriteTimeUtc(Path.Join(gitCommonDirPath, HeadFileName)) > sinceUtc)
            {
                return true;
            }

            DirectoryInfo worktrees = new(Path.Join(gitCommonDirPath, WorktreesDirectoryName));

            // The time of the directory of a worktree changes whenever the worktree is used, so check its files
            return worktrees.Exists
                && (worktrees.LastWriteTimeUtc > sinceUtc
                    || worktrees.EnumerateDirectories().Any(worktree
                        => File.GetLastWriteTimeUtc(Path.Join(worktree.FullName, HeadFileName)) > sinceUtc
                            || File.GetLastWriteTimeUtc(Path.Join(worktree.FullName, "locked")) > sinceUtc
                            || File.GetLastWriteTimeUtc(Path.Join(worktree.FullName, "gitdir")) > sinceUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    ///  (Re)starts watching the content of "worktrees" if it exists. A watcher does not survive the deletion of its directory.
    /// </summary>
    private void StartContentWatcher()
    {
        lock (_startLock)
        {
            FileSystemWatcher? watcher = TryStart(_worktreesPath, watcher =>
            {
                watcher.IncludeSubdirectories = true;
                watcher.NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite;
                watcher.Changed += contentWatcher_Changed;
                watcher.Created += contentWatcher_Changed;
                watcher.Deleted += contentWatcher_Changed;
                watcher.Renamed += contentWatcher_Changed;
                watcher.Error += contentWatcher_Error;
            });

            if (watcher is null && Directory.Exists(_worktreesPath))
            {
                _hasFailed = true;
            }

            Replace(ref _contentWatcher, watcher);
        }
    }

    private static FileSystemWatcher? TryStart(string path, Action<FileSystemWatcher> configure)
    {
        FileSystemWatcher watcher = new();
        try
        {
            watcher.Path = path;
            configure(watcher);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // The directory does not exist or cannot be watched
            watcher.Dispose();
            return null;
        }
    }

    /// <summary>
    ///  Publishes the already started <paramref name="newWatcher"/>, or disposes it if this instance has been disposed meanwhile.
    /// </summary>
    private void Replace(ref FileSystemWatcher? watcher, FileSystemWatcher? newWatcher)
    {
        FileSystemWatcher? obsoleteWatcher = newWatcher;
        lock (_syncRoot)
        {
            if (!_disposed)
            {
                (obsoleteWatcher, watcher) = (watcher, newWatcher);
            }
        }

        obsoleteWatcher?.Dispose();
    }

    private void directoryWatcher_Changed(object sender, FileSystemEventArgs e)
    {
        if (e.Name == WorktreesDirectoryName && e.ChangeType != WatcherChangeTypes.Deleted)
        {
            StartContentWatcher();
        }

        Changed?.Invoke(this, e.FullPath);
    }

    private void directoryWatcher_Error(object sender, ErrorEventArgs e)
    {
        // The watcher is dead or has lost the creation of "worktrees"
        _hasFailed = true;
        NotificationsLost?.Invoke(this, EventArgs.Empty);
    }

    private void contentWatcher_Changed(object sender, FileSystemEventArgs e)
    {
        if (!IsWorktreeChange(e.ChangeType, e.Name))
        {
            return;
        }

        // Adding, removing or renaming the directory of a worktree updates the time of "worktrees",
        // the directory itself keeps its time if it is renamed
        bool isWorktreeDirectory = Path.GetFileName(e.Name) == e.Name;
        Changed?.Invoke(this, isWorktreeDirectory ? _worktreesPath : e.FullPath);
    }

    private void contentWatcher_Error(object sender, ErrorEventArgs e)
    {
        // Only a buffer overflow does not stop the watcher.
        // It is expected to stop if "worktrees" is deleted, "_directoryWatcher" reports when it is created again.
        if (e.GetException() is not InternalBufferOverflowException && Directory.Exists(_worktreesPath))
        {
            lock (_syncRoot)
            {
                if (sender == _contentWatcher)
                {
                    _hasFailed = true;
                }
            }
        }

        NotificationsLost?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///  Gets whether the notification is about a worktree itself and not about a file which changes when the worktree is used, e.g. "index".
    /// </summary>
    /// <param name="changeType">The type of the change.</param>
    /// <param name="name">The path relative to "worktrees".</param>
    private static bool IsWorktreeChange(WatcherChangeTypes changeType, string? name)
        => name?.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) switch
        {
            // "Changed" is raised for the directory of a worktree whenever a file is created in it
            [_] => changeType != WatcherChangeTypes.Changed,
            [_, HeadFileName or "locked" or "gitdir"] => true,
            _ => false
        };

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(WorktreesWatcher worktreesWatcher)
    {
        public static bool IsWorktreeChange(WatcherChangeTypes changeType, string? name)
            => WorktreesWatcher.IsWorktreeChange(changeType, name);

        public bool IsContentWatched
        {
            get
            {
                lock (worktreesWatcher._syncRoot)
                {
                    return worktreesWatcher._contentWatcher is not null;
                }
            }
        }

        public bool IsStarted
        {
            get
            {
                lock (worktreesWatcher._syncRoot)
                {
                    return worktreesWatcher._directoryWatcher is not null;
                }
            }
        }

        public void RaiseChanged(WatcherChangeTypes changeType, string name)
            => worktreesWatcher.contentWatcher_Changed(worktreesWatcher, new FileSystemEventArgs(changeType, worktreesWatcher._worktreesPath, name));

        public void RaiseDirectoryError() => worktreesWatcher.directoryWatcher_Error(worktreesWatcher, new ErrorEventArgs(new IOException()));

        public void RaiseError(Exception exception, bool isCurrentWatcher = true)
        {
            object? sender = isCurrentWatcher ? worktreesWatcher._contentWatcher : worktreesWatcher;
            worktreesWatcher.contentWatcher_Error(sender ?? worktreesWatcher, new ErrorEventArgs(exception));
        }
    }
}
