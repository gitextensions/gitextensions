using CommonTestUtils;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace GitUITests.UserControls.RevisionGrid;

[TestFixture]
public sealed class IndexWatcherTests
{
    private static readonly string _gitDirectory = Path.Join(AppContext.BaseDirectory, "repo", ".git");

    [Test]
    public void Reset_should_ignore_late_notifications_of_changes_made_before()
    {
        using GitModuleTestHelper repo = new();
        IGitUICommandsSource uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        uiCommandsSource.UICommands.Module.Returns(repo.Module);
        using IndexWatcher indexWatcher = new(uiCommandsSource);
        IndexWatcher.TestAccessor accessor = indexWatcher.GetTestAccessor();
        // Outside of the watched paths, so that only the injected notifications are handled
        string refPath = Path.Join(repo.TemporaryPath, "branch");
        File.WriteAllText(refPath, "");

        indexWatcher.Reset();

        // Notification delivered after Reset for a change made before, e.g. by the fetch that triggered the refresh
        File.SetLastWriteTimeUtc(refPath, DateTime.UtcNow.AddMinutes(-1));
        accessor.RaiseChanged(refPath);
        indexWatcher.IndexChanged.Should().BeFalse();

        File.SetLastWriteTimeUtc(refPath, DateTime.UtcNow.AddMinutes(1));
        accessor.RaiseChanged(refPath);
        indexWatcher.IndexChanged.Should().BeTrue();

        // A change made just after Reset can get an older time stamp because the file system clock is coarse,
        // hence the cutoff is earlier than the time of the Reset
        indexWatcher.Reset();
        indexWatcher.IndexChanged.Should().BeFalse();
        File.SetLastWriteTimeUtc(refPath, accessor.LastResetUtc.AddTicks(-1));
        accessor.RaiseChanged(refPath);
        indexWatcher.IndexChanged.Should().BeFalse();
        File.SetLastWriteTimeUtc(refPath, accessor.LastResetUtc);
        accessor.RaiseChanged(refPath);
        indexWatcher.IndexChanged.Should().BeTrue();
    }

    [Test]
    public void Notification_of_a_no_longer_existing_file_should_use_the_time_of_its_directory()
    {
        using GitModuleTestHelper repo = new();
        IGitUICommandsSource uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        uiCommandsSource.UICommands.Module.Returns(repo.Module);
        using IndexWatcher indexWatcher = new(uiCommandsSource);
        IndexWatcher.TestAccessor accessor = indexWatcher.GetTestAccessor();

        // Outside of the watched paths, so that only the injected notifications are handled
        string refsPath = Path.Join(repo.TemporaryPath, "refs");
        Directory.CreateDirectory(refsPath);
        string lockPath = Path.Join(refsPath, "stash.lock"); // renamed to "stash" before the notification is handled

        indexWatcher.Reset();

        // Renamed before Reset
        Directory.SetLastWriteTimeUtc(refsPath, DateTime.UtcNow.AddMinutes(-1));
        accessor.RaiseChanged(lockPath);
        indexWatcher.IndexChanged.Should().BeFalse();

        // Renamed after Reset
        Directory.SetLastWriteTimeUtc(refsPath, DateTime.UtcNow.AddMinutes(1));
        accessor.RaiseChanged(lockPath);
        indexWatcher.IndexChanged.Should().BeTrue();
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public async Task ResetAsync_should_run_the_git_command_on_the_calling_thread_and_reset_on_the_main_thread()
    {
        bool? resolvedOnMainThread = null;
        bool? resetOnMainThread = null;
        IGitModule module = CreateModule(() => resolvedOnMainThread ??= ThreadHelper.JoinableTaskContext.IsOnMainThread);
        using IndexWatcher watcher = CreateWatcher(module, out _);
        watcher.Changed += (_, _) => resetOnMainThread = ThreadHelper.JoinableTaskContext.IsOnMainThread;

        ThreadHelper.FileAndForget(() => watcher.ResetAsync(module, CancellationToken.None));
        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

        resolvedOnMainThread.Should().BeFalse();
        resetOnMainThread.Should().BeTrue();
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public async Task ResetAsync_should_not_reset_if_another_repo_has_been_opened_meanwhile()
    {
        TaskCompletionSource resolving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim repoOpened = new();
        IGitModule module = CreateModule(() =>
        {
            resolving.TrySetResult();
            repoOpened.Wait(AsyncTestHelper.UnexpectedTimeout);
        });
        using IndexWatcher watcher = CreateWatcher(module, out IGitUICommands uiCommands);
        int resets = 0;
        watcher.Changed += (_, _) => resets++;

        ThreadHelper.FileAndForget(() => watcher.ResetAsync(module, CancellationToken.None));
        await resolving.Task;
        IGitModule otherModule = CreateModule();
        uiCommands.Module.Returns(otherModule);
        repoOpened.Set();
        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

        resets.Should().Be(0);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public async Task ResetAsync_should_not_reset_if_cancelled_meanwhile()
    {
        TaskCompletionSource resolving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim cancelled = new();
        IGitModule module = CreateModule(() =>
        {
            resolving.TrySetResult();
            cancelled.Wait(AsyncTestHelper.UnexpectedTimeout);
        });
        using IndexWatcher watcher = CreateWatcher(module, out _);
        int resets = 0;
        watcher.Changed += (_, _) => resets++;
        using CancellationTokenSource cancellationTokenSource = new();

        ThreadHelper.FileAndForget(() => watcher.ResetAsync(module, cancellationTokenSource.Token));
        await resolving.Task;
        await cancellationTokenSource.CancelAsync();
        cancelled.Set();
        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

        resets.Should().Be(0);
    }

    private static IGitModule CreateModule(Action? onGitCommonDirectory = null)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.WorkingDirGitDir.Returns(_gitDirectory);
        module.GitCommonDirectory.Returns(_ =>
        {
            onGitCommonDirectory?.Invoke();
            return _gitDirectory;
        });
        return module;
    }

    private static IndexWatcher CreateWatcher(IGitModule module, out IGitUICommands uiCommands)
    {
        uiCommands = Substitute.For<IGitUICommands>();
        uiCommands.Module.Returns(module);
        IGitUICommandsSource uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        uiCommandsSource.UICommands.Returns(uiCommands);
        return new IndexWatcher(uiCommandsSource);
    }
}
