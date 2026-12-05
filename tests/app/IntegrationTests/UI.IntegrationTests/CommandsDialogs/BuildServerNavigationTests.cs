using System.ComponentModel.Design;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using CommonTestUtils;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.UITests;
using GitUI;
using GitUI.BuildServerIntegration;
using GitUI.CommandsDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces.BuildServerIntegration;
using NSubstitute;

namespace UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public sealed class BuildServerNavigationTests
{
    [Test]
    public void SetWorkingDir_should_discard_queued_builds_even_for_a_commit_shared_by_both_repositories()
    {
        using Subject<BuildInfo> firstFeed = new();
        using Subject<BuildInfo> secondFeed = new();
        IBuildServerAdapter firstAdapter = CreateAdapter(firstFeed);
        IBuildServerAdapter secondAdapter = CreateAdapter(secondFeed);
        RunWithSharedCommit(async (form, grid, secondPath, sharedCommit) =>
        {
            BuildServerWatcher watcher = grid.GetTestAccessor().BuildServerWatcher;
            await watcher.LaunchBuildServerInfoFetchOperationAsync((_, _) => Task.FromResult<IBuildServerAdapter?>(firstAdapter));
            BuildInfo firstStatus = new() { CommitHashList = [sharedCommit], Status = BuildStatus.InProgress };
            firstFeed.OnNext(firstStatus);
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            grid.GetRevision(sharedCommit).BuildStatus.Should().BeSameAs(firstStatus);

            // Queue a newer result on the UI thread, then navigate before the message loop delivers it.
            BuildInfo staleStatus = new() { CommitHashList = [sharedCommit], Status = BuildStatus.Failure, StartDate = DateTime.MaxValue };
            firstFeed.OnNext(staleStatus);
            form.SetWorkingDir(secondPath);
            firstFeed.HasObservers.Should().BeFalse();
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            grid.GetRevision(sharedCommit).BuildStatus.Should().BeNull();

            await watcher.LaunchBuildServerInfoFetchOperationAsync((_, _) => Task.FromResult<IBuildServerAdapter?>(secondAdapter));
            BuildInfo secondStatus = new() { CommitHashList = [sharedCommit], Status = BuildStatus.Success };
            secondFeed.OnNext(secondStatus);
            firstFeed.OnNext(staleStatus);
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            grid.GetRevision(sharedCommit).BuildStatus.Should().BeSameAs(secondStatus);
        });
    }

    [Test]
    public void LaunchBuildServerInfoFetchOperationAsync_should_not_install_an_adapter_discovered_after_navigation()
    {
        using Subject<BuildInfo> feed = new();
        IBuildServerAdapter activeAdapter = CreateAdapter(feed);
        IBuildServerAdapter obsoleteAdapter = Substitute.For<IBuildServerAdapter>();
        RunWithSharedCommit(async (form, grid, secondPath, sharedCommit) =>
        {
            BuildServerWatcher watcher = grid.GetTestAccessor().BuildServerWatcher;
            string firstPath = form.Module.WorkingDir;
            TaskCompletionSource<string> discoveryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<IBuildServerAdapter?> finishDiscovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task obsoleteLaunch = watcher.LaunchBuildServerInfoFetchOperationAsync((module, _) =>
            {
                discoveryStarted.SetResult(module.WorkingDir);
                return finishDiscovery.Task.WaitAsync(AsyncTestHelper.UnexpectedTimeout);
            });

            try
            {
                (await discoveryStarted.Task.WaitAsync(AsyncTestHelper.UnexpectedTimeout)).Should().Be(firstPath);
                form.SetWorkingDir(secondPath);
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
                await watcher.LaunchBuildServerInfoFetchOperationAsync((_, _) => Task.FromResult<IBuildServerAdapter?>(activeAdapter));
            }
            finally
            {
                finishDiscovery.SetResult(obsoleteAdapter);
                await obsoleteLaunch.WaitAsync(AsyncTestHelper.UnexpectedTimeout);
            }

            obsoleteAdapter.Received(1).Dispose();
            activeAdapter.DidNotReceive().Dispose();
            BuildInfo secondStatus = new() { CommitHashList = [sharedCommit], Status = BuildStatus.Success };
            feed.OnNext(secondStatus);
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            grid.GetRevision(sharedCommit).BuildStatus.Should().BeSameAs(secondStatus);
        });
    }

    private static IBuildServerAdapter CreateAdapter(Subject<BuildInfo> feed)
    {
        IBuildServerAdapter adapter = Substitute.For<IBuildServerAdapter>();
        adapter.GetRunningBuilds(Arg.Any<IScheduler>()).Returns(feed);
        adapter.GetFinishedBuildsSince(Arg.Any<IScheduler>(), Arg.Any<DateTime?>()).Returns(Observable.Never<BuildInfo>());
        return adapter;
    }

    private static void RunWithSharedCommit(Func<FormBrowse, RevisionGridControl, string, ObjectId, Task> test)
    {
        using ReferenceRepository first = new();
        using ReferenceRepository second = new();
        ObjectId sharedCommit = first.Module.GetCurrentCheckout();
        second.Module.GetCurrentCheckout().Should().Be(sharedCommit);
        using ServiceContainer services = GlobalServiceContainer.CreateDefaultMockServiceContainer();
        GitUICommands commands = new(services, first.Module);
        UITest.RunForm<FormBrowse>(() => commands.StartBrowseDialog(owner: null), async form =>
        {
            RevisionGridControl grid = form.GetTestAccessor().RevisionGrid;
            grid.ShowBuildServerInfo = false;
            await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            await test(form, grid, second.Module.WorkingDir, sharedCommit);
        });
    }
}
