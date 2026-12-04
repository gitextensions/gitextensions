using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitUITests.UserControls;

public class FileStatusDiffCalculatorTests
{
    private IGitModule _module;
    private ICurrentGitModuleProvider _provider;
    private FileStatusDiffCalculator _calculator;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();
        _provider = Substitute.For<ICurrentGitModuleProvider>();
        _provider.Get().Returns(_module);
        _calculator = new FileStatusDiffCalculator(_provider);
        _calculator.SetDiff([new GitRevision(ObjectId.Random())], ObjectId.Random(), allowMultiDiff: false);
    }

    [Test]
    public void Calculate_must_not_run_git_if_the_repository_was_closed()
    {
        _module.IsValidGitWorkingDir().Returns(false);

        ((Action)(() => _calculator.Calculate(prevList: [], refreshDiff: true, refreshGrep: false, CancellationToken.None)))
            .Should().Throw<OperationCanceledException>();

        _module.DidNotReceiveWithAnyArgs().GetDiffFilesWithSubmodulesStatus(default, default, default, default, default);
    }

    [Test]
    public void Calculate_must_run_git_for_a_valid_repository()
    {
        _module.IsValidGitWorkingDir().Returns(true);

        ((Action)(() => _calculator.Calculate(prevList: [], refreshDiff: true, refreshGrep: false, CancellationToken.None)))
            .Should().NotThrow<OperationCanceledException>();
    }

    [Test]
    public void Calculate_should_keep_a_queued_request_on_its_repository_and_follow_navigation_on_the_next_request()
    {
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_provider);
        _module.IsValidGitWorkingDir().Returns(true);
        PinnedGitModuleProvider queued = PinnedGitModuleProvider.Capture(services);
        IGitModule other = Substitute.For<IGitModule>();
        other.IsValidGitWorkingDir().Returns(true);
        _provider.Get().Returns(other);

        _calculator.Calculate(queued, prevList: [], refreshDiff: true, refreshGrep: false, CancellationToken.None);
        _module.ReceivedWithAnyArgs(1).GetDiffFilesWithSubmodulesStatus(default, default, default);
        other.DidNotReceiveWithAnyArgs().GetDiffFilesWithSubmodulesStatus(default, default, default);

        _calculator.Calculate(prevList: [], refreshDiff: true, refreshGrep: false, CancellationToken.None);
        other.ReceivedWithAnyArgs(1).GetDiffFilesWithSubmodulesStatus(default, default, default);
    }
}
