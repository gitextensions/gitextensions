using System.Runtime.CompilerServices;
using Avalonia.Headless.NUnit;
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
    [TestCase("fsmonitor--daemon/cookies", true, true)]
    [TestCase("worktrees/linked/fsmonitor--daemon/cookies", true, true)]
    [TestCase("modules/group/module/fsmonitor--daemon/cookies", true, true)]
    [TestCase("nested/.git/fsmonitor--daemon/cookies", false, true)]
    [TestCase("fsmonitor--daemon/cookies-backup", true, false)]
    public void Watcher_should_ignore_only_fsmonitor_cookie_events(string relativePath, bool gitDirectory, bool ignored)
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
            RaiseCreated(watcher, new FileSystemEventArgs(WatcherChangeTypes.Created, directory, "cookie"));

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
}
