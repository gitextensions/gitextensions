using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Headless.NUnit;
using CommonTestUtils;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.BrowseDialog;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class GitStatusMonitorTests
{
    [AvaloniaTest]
    [Platform("Win")]
    public void Desktop_route_should_watch_the_worktree_for_a_WSL_git_link()
    {
        string? workTree = Environment.GetEnvironmentVariable("GE_TEST_WSL_LINK_WORKTREE");
        if (string.IsNullOrEmpty(workTree))
        {
            Assert.Ignore("Set GE_TEST_WSL_LINK_WORKTREE to a WSL directory containing a .git directory symlink.");
        }

        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        string git = Path.Join(workTree, ".git");
        Directory.Exists(git).Should().BeFalse();
        GitCommands.PathUtil.IsWslLink(git).Should().BeTrue();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(workTree!);
        module.WorkingDirGitDir.Returns(git);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using GitStatusMonitor monitor = new(source, () => true);
        GetGitDirWatcher(monitor).Path.Should().Be(workTree);
        GetSubmodulesPath(monitor).Should().Be(Path.Join(git, "modules"));

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_submodulesPath")]
        static extern ref string? GetSubmodulesPath(GitStatusMonitor monitor);
    }

    [AvaloniaTest]
    [TestCase("fsmonitor--daemon/cookies", true, true)]
    [TestCase("worktrees/linked/fsmonitor--daemon/cookies", true, true)]
    [TestCase("modules/group/module/fsmonitor--daemon/cookies", true, true)]
    [TestCase("nested/.git/fsmonitor--daemon/cookies", false, true)]
    [TestCase("fsmonitor--daemon/cookies-backup", true, false)]
    [TestCase("nested/.git", false, true, "index.lock")]
    [TestCase("nested/working", false, false, "index.lock")]
    public void Watcher_should_ignore_only_fsmonitor_cookie_events(string relativePath, bool gitDirectory, bool ignored, string fileName = "cookie")
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        string root = Directory.CreateTempSubdirectory("GitExtensions.Avalonia.FsMonitor-").FullName;
        try
        {
            string workTree = Path.Join(root, "worktree");
            string git = gitDirectory ? Path.Join(root, "repository.git") : Path.Join(workTree, ".git");
            Directory.CreateDirectory(workTree);
            Directory.CreateDirectory(git);
            string directory = Path.Join(gitDirectory ? git : workTree, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directory);
            IGitModule module = Substitute.For<IGitModule>();
            module.WorkingDir.Returns(workTree);
            module.WorkingDirGitDir.Returns(git);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            using GitStatusMonitor monitor = new(source, () => true);
            FileSystemWatcher watcher = gitDirectory ? GetGitDirWatcher(monitor) : GetWorkTreeWatcher(monitor);
            watcher.Path.Should().Be(gitDirectory ? git : workTree);
            bool wasEnabled = watcher.EnableRaisingEvents;
            int scheduledUpdate = Environment.TickCount + (int)TimeSpan.FromMinutes(5).TotalMilliseconds;
            GetNextUpdateTime(monitor) = scheduledUpdate;

            // Deliver the filesystem event through the monitor's actual watcher subscription.
            // Scheduling can be verified even when the test host cannot enable another native watcher.
            RaiseCreated(watcher, new FileSystemEventArgs(WatcherChangeTypes.Created, directory, fileName));

            int scheduleChange = GetNextUpdateTime(monitor) - scheduledUpdate;
            if (ignored)
            {
                scheduleChange.Should().Be(0);
            }
            else
            {
                scheduleChange.Should().BeNegative();
            }

            if (wasEnabled)
            {
                watcher.EnableRaisingEvents.Should().Be(ignored);
            }
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    public void Disposed_monitor_should_release_command_events_and_ignore_late_refresh_requests()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        GitStatusMonitor monitor = new(source, () => false);
        int changes = 0;
        monitor.GitStatusMonitorStateChanged += (_, _) => changes++;

        monitor.Dispose();
        monitor.Dispose();
        monitor.RequestRefresh();
        commands.PreCheckoutBranch += Raise.EventWith(new GitUIEventArgs(null, commands));
        commands.PostCheckoutBranch += Raise.EventWith(new GitUIPostActionEventArgs(null, commands, actionDone: true));
        commands.PreCheckoutRevision += Raise.EventWith(new GitUIEventArgs(null, commands));
        commands.PostCheckoutRevision += Raise.EventWith(new GitUIPostActionEventArgs(null, commands, actionDone: true));
        commands.PostRepositoryChanged += Raise.EventWith(new GitUIEventArgs(null, commands));
        source.UICommandsChanged += Raise.EventWith(new GitUICommandsChangedEventArgs(commands));

        changes.Should().Be(0);
        monitor.Active.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Changing_repository_should_detach_the_old_commands_and_observe_the_new_commands()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IGitUICommands oldCommands = Substitute.For<IGitUICommands>();
        IGitUICommands newCommands = Substitute.For<IGitUICommands>();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(oldCommands);
        using GitStatusMonitor monitor = new(source, () => false);
        source.UICommands.Returns(newCommands);
        source.UICommandsChanged += Raise.EventWith(source, new GitUICommandsChangedEventArgs(oldCommands));
        monitor.Active = true;
        int changes = 0;
        monitor.GitStatusMonitorStateChanged += (_, _) => changes++;

        oldCommands.PreCheckoutBranch += Raise.EventWith(new GitUIEventArgs(null, oldCommands));
        changes.Should().Be(0);

        newCommands.PreCheckoutBranch += Raise.EventWith(new GitUIEventArgs(null, newCommands));
        changes.Should().Be(1);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_gitDirWatcher")]
    private static extern ref readonly FileSystemWatcher GetGitDirWatcher(GitStatusMonitor monitor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_workTreeWatcher")]
    private static extern ref readonly FileSystemWatcher GetWorkTreeWatcher(GitStatusMonitor monitor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_nextUpdateTime")]
    private static extern ref int GetNextUpdateTime(GitStatusMonitor monitor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnCreated")]
    private static extern void RaiseCreated(FileSystemWatcher watcher, FileSystemEventArgs e);

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Status_refresh_should_replace_a_pending_request_after_repository_switch_or_checkout(bool checkout)
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        string root = Directory.CreateTempSubdirectory("GitExtensions.Avalonia.StatusSwitch-").FullName;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(12));
        using ManualResetEventSlim releaseOld = new();
        TaskCompletionSource<CancellationToken> oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IExecutable oldExecutable = Substitute.For<IExecutable>();
        oldExecutable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                oldStarted.TrySetResult(call.ArgAt<CancellationToken>(7));
                releaseOld.Wait(deadline.Token);
                throw new IOException("Previous repository status command failed.");
            });
        MockExecutable currentExecutable = new();
        string command = Commands.GetAllChangedFiles(excludeIgnoredFiles: true, UntrackedFilesMode.Default, noLocks: true);
        _ = currentExecutable.StageOutput(command, "? current.txt\0");
        try
        {
            IGitUICommands oldCommands = CreateCommands("previous", oldExecutable);
            IGitUICommands currentCommands = CreateCommands("current", currentExecutable);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(oldCommands);
            using GitStatusMonitor monitor = new(source, () => false);
            TaskCompletionSource<IReadOnlyList<GitItemStatus>> updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
            monitor.GitWorkingDirectoryStatusChanged += (_, e) =>
            {
                if (e?.ItemStatuses is { Count: > 0 } statuses)
                {
                    updated.TrySetResult(statuses);
                }
            };

            try
            {
                monitor.RequestRefresh();
                DeliverDueTimerTick(monitor);
                CancellationToken oldToken = await oldStarted.Task.WaitAsync(deadline.Token);
                if (checkout)
                {
                    oldCommands.PreCheckoutBranch += Raise.EventWith(oldCommands, new GitUIEventArgs(null, oldCommands));
                    oldToken.IsCancellationRequested.Should().BeTrue("the running status command must stop while checkout owns the worktree");
                    oldCommands.Module.GitExecutable.Returns(currentExecutable);
                    oldCommands.PostCheckoutBranch += Raise.EventWith(oldCommands, new GitUIPostActionEventArgs(null, oldCommands, actionDone: true));
                }
                else
                {
                    source.UICommands.Returns(currentCommands);
                    source.UICommandsChanged += Raise.EventWith(source, new GitUICommandsChangedEventArgs(oldCommands));
                }

                oldToken.IsCancellationRequested.Should().BeTrue();
                (GetNextUpdateTime(monitor) - Environment.TickCount).Should().BeLessThan(5000);
                DeliverDueTimerTick(monitor);
                (await updated.Task.WaitAsync(deadline.Token)).Should().ContainSingle().Which.Name.Should().Be("current.txt");
            }
            finally
            {
                releaseOld.Set();
                await GetTaskManager(monitor).JoinPendingOperationsAsync(deadline.Token);
            }

            monitor.Active.Should().BeTrue();
            GetConsecutiveErrorCount(monitor).Should().Be(0);
            currentExecutable.Verify();
        }
        finally
        {
            TestDirectory.Delete(root);
        }

        IGitUICommands CreateCommands(string name, IExecutable executable)
        {
            string workTree = Path.Join(root, name);
            string git = Path.Join(workTree, ".git");
            Directory.CreateDirectory(git);
            IGitModule module = Substitute.For<IGitModule>();
            module.WorkingDir.Returns(workTree);
            module.WorkingDirGitDir.Returns(git);
            module.GitExecutable.Returns(executable);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
            return commands;
        }

        static void DeliverDueTimerTick(GitStatusMonitor monitor)
        {
            GetNextUpdateTime(monitor) = Environment.TickCount;
            RaiseTimerTick(monitor, null, EventArgs.Empty);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Checkout_notifications_should_leave_status_monitoring_disabled(bool disableDuringCheckout)
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using GitStatusMonitor monitor = new(source, () => false) { Active = disableDuringCheckout };
        List<GitStatusMonitorState> states = [];
        monitor.GitStatusMonitorStateChanged += (_, args) => states.Add(args.State);

        commands.PreCheckoutRevision += Raise.EventWith(commands, new GitUIEventArgs(null, commands));
        if (disableDuringCheckout)
        {
            monitor.Active = false;
        }

        commands.PostCheckoutRevision += Raise.EventWith(commands, new GitUIPostActionEventArgs(null, commands, actionDone: true));

        monitor.Active.Should().BeFalse();
        states.Should().Equal(disableDuringCheckout ? [GitStatusMonitorState.Paused, GitStatusMonitorState.Stopped] : []);
    }

    [AvaloniaTest]
    public void Status_monitor_should_ignore_checkout_notifications_for_a_previous_command_owner()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IGitUICommands previous = Substitute.For<IGitUICommands>();
        IGitUICommands current = Substitute.For<IGitUICommands>();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(current);
        using GitStatusMonitor monitor = new(source, () => false) { Active = true };
        List<GitStatusMonitorState> states = [];
        monitor.GitStatusMonitorStateChanged += (_, args) => states.Add(args.State);

        current.PreCheckoutBranch += Raise.EventWith(current, new GitUIEventArgs(null, previous));
        current.PostCheckoutBranch += Raise.EventWith(current, new GitUIPostActionEventArgs(null, previous, actionDone: false));
        current.PostRepositoryChanged += Raise.EventWith(current, new GitUIEventArgs(null, previous));

        states.Should().BeEmpty();
        monitor.Active.Should().BeTrue();
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_taskManager")]
    private static extern ref readonly TaskManager GetTaskManager(GitStatusMonitor monitor);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_consecutiveErrorCount")]
    private static extern ref int GetConsecutiveErrorCount(GitStatusMonitor monitor);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TimerRefreshTick")]
    private static extern void RaiseTimerTick(GitStatusMonitor monitor, object? sender, EventArgs e);
}
