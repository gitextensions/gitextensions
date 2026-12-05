using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitCommandsTests;

public class CommitDataManagerTest
{
    [Test]
    public void CreateFromRevision_should_not_resolve_a_module()
    {
        ICurrentGitModuleProvider provider = Substitute.For<ICurrentGitModuleProvider>();
        CommitDataManager manager = new(provider);
        GitRevision revision = new(ObjectId.Random()) { Body = "Already loaded" };

        manager.CreateFromRevision(revision, children: null).Body.Should().Be(revision.Body);

        provider.DidNotReceive().Get();
    }

    [Test]
    public void Constructor_should_require_a_module_provider()
    {
        Action construct = () => _ = new CommitDataManager(null!);
        construct.Should().Throw<ArgumentNullException>().WithParameterName("moduleProvider");
    }

    [Test]
    public void UpdateBodyAndNotes_should_use_one_module_per_request_across_switches()
    {
        MockExecutable gitA = new();
        MockExecutable gitB = new();
        IGitModule a = CreateModule("A", gitA);
        IGitModule b = CreateModule("B", gitB);
        IGitModule current = a;
        ICurrentGitModuleProvider provider = Substitute.For<ICurrentGitModuleProvider>();
        provider.Get().Returns(_ => current);
        CommitDataManager manager = new(provider);
        GitRevision revision = new(ObjectId.Random()) { Body = "Commit body" };
        string args = GetNotesArguments(revision);

        // Switch after choosing the executable but before decoding its output.
        a.GitExecutable.Returns(_ =>
        {
            current = b;
            return gitA;
        });

        using (gitA.StageOutput(args, "first"))
        {
            manager.UpdateBodyAndNotes(revision);
            revision.Notes.Should().Be("A: first");
        }

        using (gitB.StageOutput(args, "second"))
        {
            manager.UpdateBodyAndNotes(revision);
            revision.Notes.Should().Be("B: second");
        }

        current = a;
        using (gitA.StageOutput(args, "third"))
        {
            manager.UpdateBodyAndNotes(revision);
            revision.Notes.Should().Be("A: third");
        }

        provider.Received(3).Get();
    }

    [Test]
    public void UpdateBodyAndNotes_should_not_run_git_or_publish_details_on_the_dashboard()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(string.Empty);
        CommitDataManager manager = new(new PinnedGitModuleProvider(module));
        GitRevision revision = new(ObjectId.Random()) { Body = "Already loaded" };
        using var monitor = manager.Monitor();

        manager.UpdateBodyAndNotes(revision);

        revision.Notes.Should().BeNull();
        monitor.Should().NotRaise(nameof(manager.RevisionDetailsLoaded));
        _ = module.DidNotReceive().GitExecutable;
    }

    [Test]
    public async Task InitiateDelayedLoadingOfDetails_should_keep_the_requesting_repository()
    {
        MockExecutable git = new();
        IGitModule current = CreateModule("original", git);
        ICurrentGitModuleProvider provider = Substitute.For<ICurrentGitModuleProvider>();
        provider.Get().Returns(_ => current);
        CommitDataManager manager = new(provider);
        GitRevision revision = new(ObjectId.Random()) { Body = "Already loaded" };

        using IDisposable output = git.StageOutput(GetNotesArguments(revision), "notes");
        manager.InitiateDelayedLoadingOfDetails(revision);
        provider.Received(1).Get();
        current = CreateModule("other", new MockExecutable());

        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

        revision.Notes.Should().Be("original: notes");
        provider.Received(1).Get();
    }

    private static IGitModule CreateModule(string name, MockExecutable git)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(name);
        module.GitExecutable.Returns(git);
        module.ReEncodeCommitMessage(Arg.Any<string>()).Returns(call => $"{name}: {call.Arg<string>()}");
        return module;
    }

    private static string GetNotesArguments(GitRevision revision)
        => new GitArgumentBuilder("log") { "-1", "--pretty=\"format:%N\"", revision.Guid.Quote() }.ToString();
}
