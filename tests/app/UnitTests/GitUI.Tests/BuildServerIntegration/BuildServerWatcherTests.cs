using GitExtensions.Extensibility.Git;
using GitUI.BuildServerIntegration;
using GitUIPluginInterfaces.BuildServerIntegration;
using NSubstitute;

namespace GitUITests.BuildServerIntegration;

public class BuildServerWatcherTests
{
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
