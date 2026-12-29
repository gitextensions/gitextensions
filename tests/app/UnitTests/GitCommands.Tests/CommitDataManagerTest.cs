using System.Text;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitCommandsTests;
public class CommitDataManagerTest
{
    private CommitDataManager _commitDataManager = null!;
    private IExecutable _executable = null!;
    private IGitModule _module = null!;
    private Func<IGitModule> _getModule = null!;
    private IProcess _process = null!;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();
        _executable = Substitute.For<IExecutable>();
        _process = Substitute.For<IProcess>();
        _module.GitExecutable.Returns(_executable);
        _module.ReEncodeStringFromLossless(Arg.Any<string>()).Returns(x => x[0]);
        _module.ReEncodeCommitMessage(Arg.Any<string>()).Returns(x => x[0]);
        _process.StandardError.Returns("");
        _process.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(0);
        _executable.Start(
            Arg.Any<ArgumentString>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<Encoding>(),
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>()).Returns(_process);

        _getModule = () => _module;
        _commitDataManager = new CommitDataManager(_getModule);
    }

    [TearDown]
    public void TearDown()
    {
        _process.Dispose();
    }

    [TestCase("commit body" + RevisionReader.NotesMarkerWithoutTrailingLF + "\nnotes", "commit body", "notes")]
    [TestCase("commit body" + RevisionReader.NotesMarkerWithoutTrailingLF + "\n", "commit body", "")]
    [TestCase("commit body without notes marker", "commit body without notes marker", "")]
    public void UpdateBodyAndNotes_should_split_body_and_notes(string output, string expectedBody, string expectedNotes)
    {
        _process.StandardOutput.Returns(new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(output))));
        GitRevision revision = new(ObjectId.Random());

        _commitDataManager.UpdateBodyAndNotes(revision);

        revision.Body.Should().Be(expectedBody);
        revision.Notes.Should().Be(expectedNotes);
    }
}
