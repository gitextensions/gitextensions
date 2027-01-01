using CommonTestUtils;
using GitExtensions.Extensibility.Git;
using GitExtensions.UITests;
using GitUI;
using GitUI.Editor;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using NSubstitute;

namespace UITests.Editor;

[Apartment(ApartmentState.STA)]
public sealed class FileViewerTests
{
    private const string _fileName = "new.txt";
    private const string _fileText = "text of the new file";

    // Created once for each test
    private ReferenceRepository _referenceRepository = null!;
    private FileViewer _fileViewer = null!;

    [SetUp]
    public void SetUp()
    {
        _referenceRepository = new ReferenceRepository();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), _referenceRepository.Module);
        IGitUICommandsSource uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        uiCommandsSource.UICommands.Returns(commands);
        _fileViewer = new FileViewer { UICommandsSource = uiCommandsSource };
    }

    [TearDown]
    public void TearDown()
    {
        _fileViewer.Dispose();
        _referenceRepository.Dispose();
    }

    [Test]
    public async Task GetChangesTextAsync_should_return_the_text_of_a_new_file_in_a_commit()
    {
        ObjectId parentId = ObjectId.Parse(_referenceRepository.CommitHash!);
        ObjectId commitId = ObjectId.Parse(_referenceRepository.CreateCommit("add a file", _fileText, _fileName));
        GitRevision revision = new(commitId) { ParentIds = [parentId] };
        FileStatusItem item = new(firstRev: null, revision, new GitItemStatus(_fileName) { IsNew = true });

        string? text = await _fileViewer.GetChangesTextAsync(item, forceFileView: false, CancellationToken.None);

        text.Should().Be(_fileText);
    }

    [Test]
    public async Task GetChangesTextAsync_should_return_the_text_of_a_new_file_in_the_worktree()
    {
        _referenceRepository.CreateRepoFile(_fileName, _fileText);
        GitRevision revision = new(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] };
        FileStatusItem item = new(firstRev: null, revision, new GitItemStatus(_fileName) { IsNew = true });

        string? text = await _fileViewer.GetChangesTextAsync(item, forceFileView: false, CancellationToken.None);

        text.Should().Be(_fileText);
    }
}
