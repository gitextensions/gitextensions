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
        IServiceProvider services = Substitute.For<IServiceProvider>();
        CommitDataManager manager = new(services);
        GitRevision revision = new(ObjectId.Random()) { Body = "Already loaded" };

        manager.CreateFromRevision(revision, children: null).Body.Should().Be(revision.Body);

        services.DidNotReceive().GetService(Arg.Any<Type>());
    }

    [Test]
    public void GetCommitData_should_report_a_missing_module_provider_when_the_read_starts()
    {
        IServiceProvider services = Substitute.For<IServiceProvider>();
        CommitDataManager manager = new(services);

        Action read = () => manager.GetCommitData("HEAD");

        read.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ICurrentGitModuleProvider)}*");
    }

    [Test]
    public void UpdateBodyAndNotes_should_use_one_module_per_request_across_switches()
    {
        MockExecutable gitA = new();
        MockExecutable gitB = new();
        IGitModule a = CreateModule("A", gitA);
        IGitModule b = CreateModule("B", gitB);
        IGitModule current = a;
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_ => new PinnedGitModuleProvider(current));
        CommitDataManager manager = new(services);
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

        services.Received(3).GetService(typeof(ICurrentGitModuleProvider));
    }

    [Test]
    public async Task InitiateDelayedLoadingOfDetails_should_keep_the_requesting_repository()
    {
        MockExecutable git = new();
        IGitModule current = CreateModule("original", git);
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_ => new PinnedGitModuleProvider(current));
        CommitDataManager manager = new(services);
        GitRevision revision = new(ObjectId.Random()) { Body = "Already loaded" };

        using IDisposable output = git.StageOutput(GetNotesArguments(revision), "notes");
        manager.InitiateDelayedLoadingOfDetails(revision);
        services.Received(1).GetService(typeof(ICurrentGitModuleProvider));
        current = CreateModule("other", new MockExecutable());

        await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

        revision.Notes.Should().Be("original: notes");
        services.Received(1).GetService(typeof(ICurrentGitModuleProvider));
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
