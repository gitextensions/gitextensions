using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid;

[TestFixture]
public sealed class IndexWatcherWorktreesTests
{
    private static readonly TimeSpan _changeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _noChangeTimeout = TimeSpan.FromSeconds(1);

    private string _gitDir = null!;
    private string _worktreesDir = null!;
    private IGitUICommands _uiCommands = null!;
    private IndexWatcher _watcher = null!;
    private ManualResetEventSlim _changed = null!;

    [SetUp]
    public void SetUp()
    {
        _gitDir = Path.Join(Path.GetTempPath(), "GitExtensionsTests", Path.GetRandomFileName());
        _worktreesDir = Path.Join(_gitDir, "worktrees");
        CreateRepo(_gitDir);

        _uiCommands = Substitute.For<IGitUICommands>();
        IGitModule module = CreateModule(_gitDir, _gitDir);
        _uiCommands.Module.Returns(module);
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
    [TestCase("switch")]
    [TestCase("lock")]
    [TestCase("unlock")]
    [TestCase("move")]
    public void Should_report_worktree_change(string change)
    {
        string worktree = CreateWorktree("wt1");
        if (change == "unlock")
        {
            File.WriteAllText(Path.Join(worktree, "locked"), "");
        }

        Reset();

        switch (change)
        {
            case "add":
                CreateWorktree("wt2");
                break;
            case "remove":
                Directory.Delete(worktree, recursive: true);
                break;
            case "switch":
                ReplaceByLockFile(Path.Join(worktree, "HEAD"), "ref: refs/heads/other");
                break;
            case "lock":
                File.WriteAllText(Path.Join(worktree, "locked"), "");
                break;
            case "unlock":
                File.Delete(Path.Join(worktree, "locked"));
                break;
            case "move":
                File.WriteAllText(Path.Join(worktree, "gitdir"), "moved/.git");
                break;
        }

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_report_worktree_change_after_reset_without_change()
    {
        string worktree = CreateWorktree("wt1");
        Reset();
        Reset();

        ReplaceByLockFile(Path.Join(worktree, "HEAD"), "ref: refs/heads/other");

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_report_main_worktree_switch_if_linked_worktree_is_open()
    {
        string worktree = CreateWorktree("wt1");
        IGitModule module = CreateModule(worktree, _gitDir);
        _uiCommands.Module.Returns(module);
        Reset();

        ReplaceByLockFile(Path.Join(_gitDir, "HEAD"), "ref: refs/heads/other");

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
        File.AppendAllText(Path.Join(worktree, "logs", "HEAD"), "entry");
        ReplaceByLockFile(Path.Join(worktree, "ORIG_HEAD"), "");

        _changed.Wait(_noChangeTimeout).Should().BeFalse();

        // Still watching
        ReplaceByLockFile(Path.Join(worktree, "HEAD"), "ref: refs/heads/other");
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_watch_recreated_worktrees_directory_after_reset()
    {
        CreateWorktree("wt1");
        Reset();

        // "git worktree remove" of the last worktree, "git worktree prune"
        Directory.Delete(_worktreesDir, recursive: true);
        _changed.Wait(_changeTimeout).Should().BeTrue();

        string worktree = CreateWorktree("wt2");

        // Late notifications of the deletion use the time of "worktrees"
        Directory.SetLastWriteTimeUtc(_worktreesDir, DateTime.UtcNow.AddMinutes(-1));
        Reset();

        ReplaceByLockFile(Path.Join(worktree, "HEAD"), "ref: refs/heads/other");
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_watch_worktrees_of_opened_repo_only()
    {
        CreateWorktree("wt1");
        Reset();
        string otherGitDir = Path.Join(_gitDir, "other");
        CreateRepo(otherGitDir);
        IGitModule module = CreateModule(otherGitDir, otherGitDir);
        _uiCommands.Module.Returns(module);
        _watcher.Clear();
        Reset();

        CreateWorktree("wt2");
        ReplaceByLockFile(Path.Join(_worktreesDir, "wt1", "HEAD"), "ref: refs/heads/other");
        _changed.Wait(_noChangeTimeout).Should().BeFalse();

        Directory.CreateDirectory(Path.Join(otherGitDir, "worktrees", "wt1"));
        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_keep_watching_for_worktrees_directory_if_it_cannot_be_watched()
    {
        // A junction to a deleted directory "exists", but cannot be watched
        string target = Path.Join(_gitDir, "target");
        Directory.CreateDirectory(target);
        using (System.Diagnostics.Process mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{_worktreesDir}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            mklink.WaitForExit();
            mklink.ExitCode.Should().Be(0);
        }

        Directory.Delete(target);
        Reset();

        Directory.Delete(_worktreesDir);
        CreateWorktree("wt1");

        _changed.Wait(_changeTimeout).Should().BeTrue();
    }

    [Test]
    public void Should_not_raise_Changed_after_Dispose()
    {
        CreateWorktree("wt1");
        Reset();
        IndexWatcher.TestAccessor accessor = _watcher.GetTestAccessor();
        string head = Path.Join(_worktreesDir, "wt1", "HEAD");
        int changes = 0;
        _watcher.Changed += (_, _) => Interlocked.Increment(ref changes);

        _watcher.Dispose();

        // Notifications being delivered while disposing
        File.SetLastWriteTimeUtc(head, DateTime.UtcNow.AddMinutes(1));
        accessor.RaiseChanged(head);
        accessor.RaiseWorktreesError();

        changes.Should().Be(0);
    }

    [Test]
    public void Should_report_error_of_worktrees_watcher_as_change()
    {
        CreateWorktree("wt1");
        Reset();

        _watcher.GetTestAccessor().RaiseWorktreesError();

        _watcher.IndexChanged.Should().BeTrue();
    }

    [TestCase(WatcherChangeTypes.Created, "wt1", true)]
    [TestCase(WatcherChangeTypes.Deleted, "wt1", true)]
    [TestCase(WatcherChangeTypes.Renamed, "wt1", true)]
    [TestCase(WatcherChangeTypes.Changed, "wt1", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\HEAD", true)]
    [TestCase(WatcherChangeTypes.Deleted, @"wt1\HEAD", true)]
    [TestCase(WatcherChangeTypes.Created, @"wt1\locked", true)]
    [TestCase(WatcherChangeTypes.Deleted, @"wt1\locked", true)]
    [TestCase(WatcherChangeTypes.Changed, @"wt1\gitdir", true)]
    [TestCase(WatcherChangeTypes.Changed, "wt1/HEAD", true)]
    [TestCase(WatcherChangeTypes.Created, @"wt1\HEAD.lock", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\index", false)]
    [TestCase(WatcherChangeTypes.Changed, @"wt1\logs\HEAD", false)]
    [TestCase(WatcherChangeTypes.Renamed, @"wt1\ORIG_HEAD", false)]
    [TestCase(WatcherChangeTypes.Created, @"wt1\refs\HEAD", false)]
    [TestCase(WatcherChangeTypes.Changed, "", false)]
    [TestCase(WatcherChangeTypes.Changed, null, false)]
    public void IsWorktreeChange(WatcherChangeTypes changeType, string? name, bool expected)
    {
        IndexWatcher.TestAccessor.IsWorktreeChange(changeType, name).Should().Be(expected);
    }

    private static IGitModule CreateModule(string gitDir, string gitCommonDir)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.WorkingDirGitDir.Returns(gitDir);
        module.GitCommonDirectory.Returns(gitCommonDir);
        return module;
    }

    private static void CreateRepo(string gitDir)
    {
        Directory.CreateDirectory(Path.Join(gitDir, "refs"));
        File.WriteAllText(Path.Join(gitDir, "index"), "");
        File.WriteAllText(Path.Join(gitDir, "HEAD"), "ref: refs/heads/master");
    }

    private string CreateWorktree(string name)
    {
        string worktree = Path.Join(_worktreesDir, name);
        Directory.CreateDirectory(Path.Join(worktree, "logs"));
        File.WriteAllText(Path.Join(worktree, "HEAD"), "ref: refs/heads/master");
        File.WriteAllText(Path.Join(worktree, "gitdir"), $"{name}/.git");
        File.WriteAllText(Path.Join(worktree, "index"), "");
        File.WriteAllText(Path.Join(worktree, "logs", "HEAD"), "");
        File.WriteAllText(Path.Join(worktree, "ORIG_HEAD"), "");
        return worktree;
    }

    private void Reset()
    {
        _watcher.Reset();
        _watcher.IndexChanged.Should().BeFalse();
        _changed.Reset();
    }

    // Git writes "<file>.lock" and renames it over "<file>".
    private static void ReplaceByLockFile(string path, string content)
    {
        File.WriteAllText($"{path}.lock", content);
        File.Move($"{path}.lock", path, overwrite: true);
    }
}
