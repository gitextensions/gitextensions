using System.Security.AccessControl;
using System.Security.Principal;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid;

[TestFixture]
public sealed class IndexWatcherWorktreesTests
{
    private const string Head = "HEAD";
    private const string OtherBranch = "ref: refs/heads/other";
    private static readonly TimeSpan _changeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _noChangeTimeout = TimeSpan.FromSeconds(1);

    private string _gitDir;
    private string _worktreesDir;
    private IGitUICommands _uiCommands;
    private IndexWatcher _watcher;
    private ManualResetEventSlim _changed;

    [SetUp]
    public void SetUp()
    {
        _gitDir = Path.Join(Path.GetTempPath(), "GitExtensionsTests", Path.GetRandomFileName());
        _worktreesDir = Path.Join(_gitDir, "worktrees");
        CreateRepo(_gitDir);

        _uiCommands = Substitute.For<IGitUICommands>();
        SetModule(_gitDir, _gitDir);
        IGitUICommandsSource uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        uiCommandsSource.UICommands.Returns(_uiCommands);
        _watcher = new IndexWatcher(uiCommandsSource);
        _changed = new ManualResetEventSlim(initialState: false);
        _watcher.Changed += (_, e) =>
        {
            if (e.IsIndexChanged)
            {
                _changed.Set();
            }
        };
    }

    [TearDown]
    public void TearDown()
    {
        _watcher.Dispose();
        _changed.Dispose();
        Directory.Delete(_gitDir, recursive: true);
    }

    [Test]
    public void Should_report_first_worktree_added()
    {
        Reset();

        // "git worktree add" creates "worktrees" if there is no linked worktree yet
        CreateWorktree("wt1");

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [TestCase("add")]
    [TestCase("remove")]
    [TestCase("rename")]
    [TestCase("switch")]
    [TestCase("lock")]
    [TestCase("unlock")]
    [TestCase("move")]
    public void Should_report_worktree_change(string change)
    {
        string worktree = CreateWorktree("wt1");
        string locked = Path.Join(worktree, "locked");
        if (change == "unlock")
        {
            File.WriteAllText(locked, "");
        }

        // A renamed directory keeps its time
        Directory.SetLastWriteTimeUtc(worktree, DateTime.UtcNow.AddHours(-1));
        Reset();

        switch (change)
        {
            case "add":
                CreateWorktree("wt2");
                break;
            case "remove":
                Directory.Delete(worktree, recursive: true);
                break;
            case "rename":
                Directory.Move(worktree, Path.Join(_worktreesDir, "wt2"));
                break;
            case "switch":
                ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);
                break;
            case "lock":
                File.WriteAllText(locked, "");
                break;
            case "unlock":
                File.Delete(locked);
                break;
            case "move":
                File.WriteAllText(Path.Join(worktree, "gitdir"), "moved/.git");
                break;
        }

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_report_main_worktree_switch_if_linked_worktree_is_open()
    {
        SetModule(CreateWorktree("wt1"), _gitDir);
        Reset();

        ReplaceByLockFile(Path.Join(_gitDir, Head), OtherBranch);

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_not_report_files_written_while_a_worktree_is_used()
    {
        string worktree = CreateWorktree("wt1");
        Reset();

        // "git status", a commit on a branch (the ref is updated in the common "refs"), a reflog entry
        ReplaceByLockFile(Path.Join(worktree, "index"), "status");
        File.WriteAllText(Path.Join(worktree, "HEAD.lock"), "");
        File.Delete(Path.Join(worktree, "HEAD.lock"));
        File.AppendAllText(Path.Join(worktree, "logs", Head), "entry");
        ReplaceByLockFile(Path.Join(worktree, "ORIG_HEAD"), "");

        _changed.Wait(_noChangeTimeout).Should().BeFalse();

        // Still watching
        ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_not_report_the_index_refresh_by_the_own_git_status_in_a_linked_worktree()
    {
        using GitModuleTestHelper repo = new();
        repo.CreateRepoFile("a.txt", "a");
        repo.Module.GitExecutable.GetOutput("add a.txt");
        repo.Module.GitExecutable.GetOutput("commit -m initial");
        string worktreePath = Path.Join(repo.TemporaryPath, "linked");
        repo.Module.GitExecutable.GetOutput($"worktree add --detach {worktreePath.ToPosixPath().Quote()}");
        GitModule module = new(new GitExecutorProvider(new GitDirectoryResolver()), worktreePath);
        _uiCommands.Module.Returns(module);
        string indexPath = Path.Join(module.WorkingDirGitDir, "index");

        // The index must have been written before the reset cutoff, else no baseline is captured
        File.SetLastWriteTimeUtc(indexPath, DateTime.UtcNow.AddMinutes(-1));
        Reset();
        _watcher.GetTestAccessor().WaitForIndexContentHashAtReset(_changeTimeout).Should().BeTrue();
        DateTime indexTimeBefore = File.GetLastWriteTimeUtc(indexPath);

        File.SetLastWriteTimeUtc(Path.Join(worktreePath, "a.txt"), DateTime.UtcNow.AddHours(1));
        module.GitExecutable.GetOutput("status");

        File.GetLastWriteTimeUtc(indexPath).Should().NotBe(indexTimeBefore, "the status must have rewritten the index");
        _changed.Wait(_noChangeTimeout).Should().BeFalse();

        // Still watching
        repo.Module.GitExecutable.GetOutput($"worktree lock {worktreePath.ToPosixPath().Quote()}");
        _changed.Wait(_changeTimeout).Should().BeTrue();
        repo.Module.GitExecutable.GetOutput($"worktree unlock {worktreePath.ToPosixPath().Quote()}");
    }

    [Test]
    public void Should_watch_recreated_worktrees_directory()
    {
        CreateWorktree("wt1");
        Reset();

        // "git worktree remove" of the last worktree, "git worktree prune"
        Directory.Delete(_worktreesDir, recursive: true);
        _changed.Wait(_changeTimeout).Should().BeTrue();
        SetTimesToPast();
        Reset();

        string worktree = CreateWorktree("wt2");
        _changed.Wait(_changeTimeout).Should().BeTrue();
        SetTimesToPast();
        Reset();

        // The watcher of the deleted directory does not report anything anymore, so this requires a new one
        SpinWait.SpinUntil(
            () =>
            {
                ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);
                return _changed.Wait(TimeSpan.FromMilliseconds(100));
            },
            _changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_not_restart_the_watcher_when_the_revisions_are_refreshed()
    {
        string worktree = CreateWorktree("wt1");
        Reset();
        WorktreesWatcher? worktreesWatcher = _watcher.GetTestAccessor().WorktreesWatcher;

        Reset();
        _watcher.GetTestAccessor().WorktreesWatcher.Should().BeSameAs(worktreesWatcher);
        ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);
        _changed.Wait(_changeTimeout).Should().BeTrue();

        SetTimesToPast();
        Reset();
        _watcher.GetTestAccessor().WorktreesWatcher.Should().BeSameAs(worktreesWatcher);
        ReplaceByLockFile(Path.Join(worktree, Head), "ref: refs/heads/third");
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_watch_worktrees_of_opened_repo_only()
    {
        CreateWorktree("wt1");
        Reset();
        string otherGitDir = Path.Join(_gitDir, "other");
        CreateRepo(otherGitDir);
        SetModule(otherGitDir, otherGitDir);
        _watcher.Clear();
        Reset();

        CreateWorktree("wt2");
        ReplaceByLockFile(Path.Join(_worktreesDir, "wt1", Head), OtherBranch);
        _changed.Wait(_noChangeTimeout).Should().BeFalse();

        Directory.CreateDirectory(Path.Join(otherGitDir, "worktrees", "wt1"));
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_watch_again_if_the_same_repo_is_reopened()
    {
        string worktree = CreateWorktree("wt1");
        Reset();
        _watcher.Clear();
        _watcher.GetTestAccessor().WorktreesWatcher.Should().BeNull();
        Reset();

        ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_not_watch_if_the_status_is_not_shown_in_the_toolbar()
    {
        CreateWorktree("wt1");
        bool original = AppSettings.ShowGitStatusInBrowseToolbar.Value;
        try
        {
            Reset();
            AppSettings.ShowGitStatusInBrowseToolbar.Value = false;
            _watcher.Reset();
            _watcher.GetTestAccessor().WorktreesWatcher.Should().BeNull();

            AppSettings.ShowGitStatusInBrowseToolbar.Value = true;
            Reset();
            _watcher.GetTestAccessor().WorktreesWatcher.Should().NotBeNull();
        }
        finally
        {
            AppSettings.ShowGitStatusInBrowseToolbar.Value = original;
        }
    }

    [TestCase(-1, false)]
    [TestCase(1, true)]
    public void Should_report_lost_notifications_only_if_worktrees_changed_since_reset(int changeMinutesAfterReset, bool expected)
    {
        // Changed before watching, so that it is not reported by a notification
        string worktree = CreateWorktree("wt1");
        SetTimesToPast();
        File.SetLastWriteTimeUtc(Path.Join(worktree, Head), DateTime.UtcNow.AddMinutes(changeMinutesAfterReset));
        Reset();

        // E.g. a buffer overflow by changes made before the reset, which is reported late
        RaiseError();

        _watcher.IndexChanged.Should().Be(expected);
    }

    [TestCase(-1, false)]
    [TestCase(1, true)]
    public void Should_report_late_notification_only_if_changed_since_reset(int changeMinutesAfterReset, bool expected)
    {
        string worktree = CreateWorktree("wt1");
        SetTimesToPast();
        File.SetLastWriteTimeUtc(Path.Join(worktree, Head), DateTime.UtcNow.AddMinutes(changeMinutesAfterReset));
        Reset();

        GetWorktreesWatcherAccessor().RaiseChanged(WatcherChangeTypes.Renamed, Path.Join("wt1", Head));

        _watcher.IndexChanged.Should().Be(expected);
    }

    [Test]
    public void Should_not_report_late_notification_of_previous_repo()
    {
        string worktree = CreateWorktree("wt1");
        File.SetLastWriteTimeUtc(Path.Join(worktree, Head), DateTime.UtcNow.AddMinutes(1));
        Reset();
        WorktreesWatcher.TestAccessor previous = GetWorktreesWatcherAccessor();
        string otherGitDir = Path.Join(_gitDir, "other");
        CreateRepo(otherGitDir);
        SetModule(otherGitDir, otherGitDir);
        _watcher.Clear();
        Reset();

        previous.RaiseChanged(WatcherChangeTypes.Renamed, Path.Join("wt1", Head));
        previous.RaiseError(new InternalBufferOverflowException());

        _watcher.IndexChanged.Should().BeFalse();
    }

    [Test]
    public void Should_ignore_notification_if_the_file_time_cannot_be_read()
    {
        CreateWorktree("wt1");
        Reset();

        // An invalid path fails like a lost network connection: with an exception instead of the time of a missing file
        Action raise = () => GetWorktreesWatcherAccessor().RaiseChanged(WatcherChangeTypes.Renamed, Path.Join("a|b", Head));

        raise.Should().NotThrow();
        _watcher.IndexChanged.Should().BeFalse();
    }

    [Test]
    public void Should_watch_again_at_the_next_refresh_after_a_failure()
    {
        string worktree = CreateWorktree("wt1");
        SetTimesToPast();
        Reset();
        WorktreesWatcher? failedWatcher = _watcher.GetTestAccessor().WorktreesWatcher;

        GetWorktreesWatcherAccessor().RaiseDirectoryError();
        _watcher.IndexChanged.Should().BeFalse("nothing has changed");

        Reset();
        _watcher.GetTestAccessor().WorktreesWatcher.Should().NotBeSameAs(failedWatcher);
        ReplaceByLockFile(Path.Join(worktree, Head), OtherBranch);
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_fail_if_the_git_directory_cannot_be_watched()
    {
        string missingDir = Path.Join(_gitDir, "missing");
        using WorktreesWatcher worktreesWatcher = new(missingDir, missingDir);

        worktreesWatcher.Start();

        worktreesWatcher.HasFailed.Should().BeTrue();
    }

    [Test]
    public void Should_fail_if_the_worktrees_directory_cannot_be_watched()
    {
        CreateWorktree("wt1");
        DirectoryInfo directory = new(_worktreesDir);
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        FileSystemAccessRule rule = new(user.Name, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectorySecurity security = directory.GetAccessControl();
        security.AddAccessRule(rule);
        directory.SetAccessControl(security);
        try
        {
            using WorktreesWatcher worktreesWatcher = new(_gitDir, _gitDir);

            worktreesWatcher.Start();

            worktreesWatcher.HasFailed.Should().BeTrue();
        }
        finally
        {
            security.RemoveAccessRule(rule);
            directory.SetAccessControl(security);
        }
    }

    [TestCase(false, true, true, true)]
    [TestCase(false, true, false, false)]
    [TestCase(false, false, true, false)]
    [TestCase(true, true, true, false)]
    public void Should_fail_if_the_watcher_of_the_worktrees_directory_stops(bool isOverflow, bool isCurrentWatcher, bool directoryExists, bool expected)
    {
        CreateWorktree("wt1");
        using WorktreesWatcher worktreesWatcher = new(_gitDir, _gitDir);
        worktreesWatcher.Start();
        if (!directoryExists)
        {
            Directory.Delete(_worktreesDir, recursive: true);
        }

        worktreesWatcher.GetTestAccessor().RaiseError(isOverflow ? new InternalBufferOverflowException() : new IOException(), isCurrentWatcher);

        worktreesWatcher.HasFailed.Should().Be(expected);
    }

    [Test]
    public void Should_not_fail_if_there_are_no_linked_worktrees()
    {
        using WorktreesWatcher worktreesWatcher = new(_gitDir, _gitDir);

        worktreesWatcher.Start();

        worktreesWatcher.HasFailed.Should().BeFalse();
    }

    [Test]
    public void Reset_should_not_wait_until_the_worktrees_are_watched()
    {
        CreateWorktree("wt1");

        // The background thread can be faster occasionally, but not always
        Enumerable.Range(0, 50).Any(_ =>
        {
            _watcher.Clear();
            _watcher.Reset();
            return !GetWorktreesWatcherAccessor().IsContentWatched;
        }).Should().BeTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Should_watch_main_worktree_HEAD_only_if_linked_worktree_is_open(bool isLinkedWorktree)
    {
        // The paths of the same directory can differ in the trailing separator, e.g. in a submodule
        string gitDir = isLinkedWorktree ? CreateWorktree("wt1") : $"{_gitDir}{Path.DirectorySeparatorChar}";
        using WorktreesWatcher worktreesWatcher = new(gitDir, _gitDir);
        using ManualResetEventSlim changed = new(initialState: false);
        worktreesWatcher.Changed += (_, _) => changed.Set();
        worktreesWatcher.Start();

        ReplaceByLockFile(Path.Join(_gitDir, Head), OtherBranch);

        changed.Wait(isLinkedWorktree ? _changeTimeout : _noChangeTimeout).Should().Be(isLinkedWorktree);
    }

    [Test]
    public void Should_not_watch_invalid_repo()
    {
        _uiCommands.Module.IsValidGitWorkingDir().Returns(false);

        _watcher.Reset();

        _watcher.GetTestAccessor().WorktreesWatcher.Should().BeNull();
    }

    [Test]
    public void Should_not_report_after_Dispose()
    {
        string worktree = CreateWorktree("wt1");
        File.SetLastWriteTimeUtc(Path.Join(worktree, Head), DateTime.UtcNow.AddMinutes(1));
        Reset();
        WorktreesWatcher.TestAccessor accessor = GetWorktreesWatcherAccessor();
        int changes = 0;
        _watcher.Changed += (_, _) => Interlocked.Increment(ref changes);

        _watcher.Dispose();
        accessor.RaiseError(new InternalBufferOverflowException());
        accessor.RaiseChanged(WatcherChangeTypes.Changed, Path.Join("wt1", Head));

        changes.Should().Be(0);
    }

    [Test]
    public void Should_not_start_if_disposed_meanwhile()
    {
        CreateWorktree("wt1");
        WorktreesWatcher worktreesWatcher = new(_gitDir, _gitDir);
        worktreesWatcher.Dispose();

        worktreesWatcher.Start();

        worktreesWatcher.GetTestAccessor().IsStarted.Should().BeFalse();
        worktreesWatcher.GetTestAccessor().IsContentWatched.Should().BeFalse();
    }

    [TestCase(WatcherChangeTypes.Created, "wt1", true)]
    [TestCase(WatcherChangeTypes.Deleted, "wt1", true)]
    [TestCase(WatcherChangeTypes.Renamed, "wt1", true)]
    [TestCase(WatcherChangeTypes.Changed, "wt1", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\HEAD", true)]
    [TestCase(WatcherChangeTypes.Changed, "wt1/HEAD", true)]
    [TestCase(WatcherChangeTypes.Created, @"wt1\locked", true)]
    [TestCase(WatcherChangeTypes.Deleted, @"wt1\locked", true)]
    [TestCase(WatcherChangeTypes.Changed, @"wt1\gitdir", true)]
    [TestCase(WatcherChangeTypes.Created, @"wt1\HEAD.lock", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\index", false)]
    [TestCase(WatcherChangeTypes.Changed, @"wt1\logs\HEAD", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\ORIG_HEAD", false)]
    [TestCase(WatcherChangeTypes.Changed, null, false)]
    public void IsWorktreeChange(WatcherChangeTypes changeType, string? name, bool expected)
    {
        WorktreesWatcher.TestAccessor.IsWorktreeChange(changeType, name).Should().Be(expected);
    }

    private void SetModule(string gitDir, string gitCommonDir)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.WorkingDirGitDir.Returns(gitDir);
        module.GitCommonDirectory.Returns(gitCommonDir);
        _uiCommands.Module.Returns(module);
    }

    private static void CreateRepo(string gitDir)
    {
        Directory.CreateDirectory(Path.Join(gitDir, "refs"));
        File.WriteAllText(Path.Join(gitDir, "index"), "");
        File.WriteAllText(Path.Join(gitDir, Head), "ref: refs/heads/master");
    }

    private string CreateWorktree(string name)
    {
        string worktree = Path.Join(_worktreesDir, name);
        Directory.CreateDirectory(Path.Join(worktree, "logs"));
        foreach (string file in new[] { Head, "gitdir", "index", Path.Join("logs", Head), "ORIG_HEAD" })
        {
            File.WriteAllText(Path.Join(worktree, file), "initial");
        }

        return worktree;
    }

    private WorktreesWatcher.TestAccessor GetWorktreesWatcherAccessor()
        => _watcher.GetTestAccessor().WorktreesWatcher?.GetTestAccessor() ?? throw new InvalidOperationException("The worktrees are not watched.");

    private void RaiseError() => GetWorktreesWatcherAccessor().RaiseError(new InternalBufferOverflowException());

    /// <summary>
    ///  Resets the watcher and waits until the worktrees are watched, which is started in the background.
    /// </summary>
    private void Reset()
    {
        _watcher.Reset();
        SpinWait.SpinUntil(
            () => GetWorktreesWatcherAccessor() is { IsStarted: true } accessor
                && (accessor.IsContentWatched || !Directory.Exists(Path.Join(_uiCommands.Module.GitCommonDirectory, "worktrees"))),
            _changeTimeout).Should().BeTrue();
        _watcher.IndexChanged.Should().BeFalse();
        _changed.Reset();
    }

    /// <summary>
    ///  Makes the late notifications of the previous changes stale at the next <see cref="Reset"/>.
    /// </summary>
    private void SetTimesToPast()
    {
        DateTime past = DateTime.UtcNow.AddMinutes(-1);
        Directory.SetLastWriteTimeUtc(_gitDir, past);
        if (!Directory.Exists(_worktreesDir))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_worktreesDir, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, past);
        }

        foreach (string directory in Directory.EnumerateDirectories(_worktreesDir))
        {
            Directory.SetLastWriteTimeUtc(directory, past);
        }

        Directory.SetLastWriteTimeUtc(_worktreesDir, past);
    }

    // Git writes "<file>.lock" and renames it over "<file>".
    private static void ReplaceByLockFile(string path, string content)
    {
        File.WriteAllText($"{path}.lock", content);
        File.Move($"{path}.lock", path, overwrite: true);
    }
}
