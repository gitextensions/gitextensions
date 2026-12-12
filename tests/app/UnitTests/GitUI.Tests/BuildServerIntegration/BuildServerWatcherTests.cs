using GitExtensions.Extensibility.Git;
using GitUI.BuildServerIntegration;
using GitUIPluginInterfaces.BuildServerIntegration;
using NSubstitute;

namespace GitUITests.BuildServerIntegration;

public class BuildServerWatcherTests
{
    [Test]
    public async Task AdapterWatcher_should_forward_only_while_its_repository_is_active()
    {
        IBuildServerWatcher owner = Substitute.For<IBuildServerWatcher>();
        IBuildServerAdapter adapter = Substitute.For<IBuildServerAdapter>();
        IBuildServerCredentials credentials = Substitute.For<IBuildServerCredentials>();
        owner.GetBuildServerCredentials(adapter, true).Returns(credentials);
        using CancellationTokenSource lifetime = new();
        BuildServerWatcher.AdapterWatcher callbacks = new(owner, Substitute.For<IGitModule>(), lifetime.Token);

        callbacks.GetBuildServerCredentials(adapter, true).Should().BeSameAs(credentials);
        await callbacks.LaunchBuildServerInfoFetchOperationAsync();
        callbacks.CancelBuildStatusFetchOperation();
        await lifetime.CancelAsync();

        callbacks.GetBuildServerCredentials(adapter, true).Should().BeNull();
        callbacks.LaunchBuildServerInfoFetchOperationAsync().IsCanceled.Should().BeTrue();
        callbacks.CancelBuildStatusFetchOperation();
        owner.Received(1).GetBuildServerCredentials(adapter, true);
        await owner.Received(1).LaunchBuildServerInfoFetchOperationAsync();
        owner.Received(1).CancelBuildStatusFetchOperation();
    }

    [Test]
    public void ReplaceVariables_should_use_the_adapters_repository_even_after_navigation()
    {
        IBuildServerWatcher owner = Substitute.For<IBuildServerWatcher>();
        IGitModule module = Substitute.For<IGitModule>();
        module.GetCurrentRemote().Returns("origin");
        module.GetSetting("remote.origin.url").Returns("https://example.test/team/first.git");
        using CancellationTokenSource lifetime = new();
        BuildServerWatcher.AdapterWatcher adapterContext = new(owner, module, lifetime.Token);

        lifetime.Cancel();

        adapterContext.ReplaceVariables("{cRepoProject}/{cRepoShortName}").Should().Be("team/first");
        adapterContext.CancelBuildStatusFetchOperation();
        adapterContext.LaunchBuildServerInfoFetchOperationAsync().IsCanceled.Should().BeTrue();
        owner.DidNotReceive().CancelBuildStatusFetchOperation();
    }
}
