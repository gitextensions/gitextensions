using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.Plugins.GitlabIntegration;
using GitExtensions.Plugins.GitlabIntegration.ApiClient;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.BuildServerIntegration;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SharedUpstreamTests
{
    [Test]
    public async Task GetRevisionAsync_should_parse_the_real_git_log_record_before_trailing_records()
    {
        using ReferenceRepository repository = new(createCommit: true);
        GitModule realModule = repository.Module;
        IGitModule module = Substitute.For<IGitModule>();
        IGitCommandRunner commandRunner = Substitute.For<IGitCommandRunner>();
        module.GitCommandRunner.Returns(commandRunner);
        module.LogOutputEncoding.Returns(realModule.LogOutputEncoding);
        commandRunner.RunDetached(Arg.Any<CancellationToken>(), Arg.Any<ArgumentString>(), Arg.Any<bool>(),
                Arg.Any<bool>(), redirectOutput: true, outputEncoding: null, throwOnErrorExit: false)
            .Returns(call =>
            {
                ExecutionResult log = realModule.GitExecutable.Execute(call.ArgAt<ArgumentString>(1));
                log.ExitedSuccessfully.Should().BeTrue(log.AllOutput);
                byte[] records = Encoding.UTF8.GetBytes(log.StandardOutput + "\0\0extra\0");
                IProcess process = Substitute.For<IProcess>();
                process.StandardOutput.Returns(new StreamReader(new MemoryStream(records)));
                process.StandardError.Returns(string.Empty);
                process.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(0));
                return process;
            });
        RevisionReader reader = new(module, allBodies: true);

        GitRevision? revision = await reader.GetRevisionAsync("HEAD", hasNotes: false, throwOnError: true, CancellationToken.None);

        revision.Should().NotBeNull();
        revision!.ObjectId.ToString().Should().Be(repository.CommitHash);
        revision.Subject.Should().Be(realModule.GitExecutable.GetOutput("log -1 --format=%s").Trim());
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("gitlab.example.test")]
    [TestCase("../relative/path")]
    public async Task Gitlab_should_complete_without_a_client_when_instance_url_is_invalid(string? url)
    {
        MemorySettings settings = new();
        if (url is not null)
        {
            settings.SetString("InstanceUrl", url);
        }

        IGitlabApiClientFactory factory = Substitute.For<IGitlabApiClientFactory>();
        using GitlabAdapter adapter = new(factory);
        adapter.Initialize(Substitute.For<IBuildServerWatcher>(), settings, () => { });
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));

        BuildInfo[] finished = await adapter.GetFinishedBuildsSince(ImmediateScheduler.Instance).ToArray().ToTask(timeout.Token);
        BuildInfo[] running = await adapter.GetRunningBuilds(ImmediateScheduler.Instance).ToArray().ToTask(timeout.Token);

        finished.Should().BeEmpty();
        running.Should().BeEmpty();
        factory.DidNotReceive().CreateGitlabApiClient(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>());
    }

    [Test]
    public void Gitlab_should_create_a_client_when_instance_url_is_absolute()
    {
        const string url = "https://gitlab.example.test";
        MemorySettings settings = new();
        settings.SetString("InstanceUrl", url);
        IGitlabApiClientFactory factory = Substitute.For<IGitlabApiClientFactory>();
        using GitlabAdapter adapter = new(factory);

        adapter.Initialize(Substitute.For<IBuildServerWatcher>(), settings, () => { });

        factory.Received(1).CreateGitlabApiClient(url, Arg.Any<string>(), Arg.Any<int>());
    }
}
