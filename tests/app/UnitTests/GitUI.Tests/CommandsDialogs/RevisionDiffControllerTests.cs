using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using NSubstitute;

namespace GitUITests.CommandsDialogs;

[SetCulture("en-US")]
[SetUICulture("en-US")]
public class RevisionDiffControllerTests
{
    private IGitModule _module = null!;
    private RevisionDiffController _controller = null!;

    [SetUp]
    public void Setup()
    {
        _module = Substitute.For<IGitModule>();
        _module.WorkingDir.Returns(Path.GetTempPath());
        _controller = new(new PinnedGitModuleProvider(_module));
    }

    [Test]
    public void SaveFiles_should_throw_if_files_null()
    {
        ((Action)(() => _controller.SaveFiles(files: null!, userSelection: null!))).Should()
            .Throw<ArgumentNullException>()
            .WithMessage("Value cannot be null. (Parameter 'files')");
    }

    [Test]
    public void SaveFiles_should_not_throw_if_userSelection_null_when_files_empty()
    {
        List<FileStatusItem> files = [];

        ((Action)(() => _controller.SaveFiles(files, userSelection: null!))).Should().NotThrow();
    }

    [Test]
    public void SaveFiles_should_throw_if_userSelection_null_when_files_notnull()
    {
        List<FileStatusItem> files =
        [
            new(default, new(ObjectId.Random()), new(""))
        ];

        ((Action)(() => _controller.SaveFiles(files, userSelection: null!))).Should()
            .Throw<ArgumentNullException>()
            .WithMessage("Value cannot be null. (Parameter 'userSelection')");
    }

    [Test]
    public void SaveFiles_should_not_save_single_file_if_selection_cancelled()
    {
        FileStatusItem item = new(default, new(ObjectId.Random()), new(""));
        List<FileStatusItem> files =
        [
            item
        ];

        // User cancelled the dialog
        Func<string, string?> userSelection = (_) => null;

        _controller.SaveFiles(files, userSelection);

        _module.Received(0).SaveBlobAs(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public void SaveFiles_should_keep_the_original_repository_when_selection_switches_repos()
    {
        IGitModule other = Substitute.For<IGitModule>();
        IGitModule current = _module;
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(ICurrentGitModuleProvider)).Returns(_ => new PinnedGitModuleProvider(current));
        RevisionDiffController controller = new(services);
        FileStatusItem item = new(default, new(ObjectId.Random()), new("file.txt"));
        string fullPath = Path.Combine(_module.WorkingDir, item.Item.Name);

        controller.SaveFiles([item], path =>
        {
            path.Should().Be(fullPath);
            current = other;
            return path;
        });

        _module.Received(1).SaveBlobAs(fullPath, Arg.Any<string>());
        other.DidNotReceiveWithAnyArgs().SaveBlobAs(default!, default!);
    }

    [Test]
    public void SaveFiles_should_not_save_multi_files_if_selection_cancelled()
    {
        FileStatusItem item1 = new(default, new(ObjectId.Random()), new("item1"));
        FileStatusItem item2 = new(default, new(ObjectId.Random()), new("item2"));
        List<FileStatusItem> files =
        [
            item1,
            item2
        ];

        // User cancelled the dialog
        Func<string, string?> userSelection = (_) => null;

        _controller.SaveFiles(files, userSelection);

        _module.Received(0).SaveBlobAs(Arg.Any<string>(), Arg.Any<string>());
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void SaveFiles_should_preserve_relative_paths(bool saveInsideSource, bool trailingSeparator)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory();
        try
        {
            string source = temp.CreateSubdirectory("repo").FullName;
            string target = saveInsideSource ? source : Path.Combine(temp.FullName, "destination");
            _module.WorkingDir.Returns(source);
            List<FileStatusItem> files = [.. new[] { "a.txt", "folder/b.txt", "folder/nested/c.txt" }
                .Select(name => new FileStatusItem(default, new(ObjectId.Random()), new(name)))];

            _controller.SaveFiles(files, path =>
            {
                Path.TrimEndingDirectorySeparator(path).Should().Be(source);
                return trailingSeparator ? target + Path.DirectorySeparatorChar : target;
            });

            foreach (FileStatusItem item in files)
            {
                _module.Received(1).SaveBlobAs(Path.Combine(target, item.Item.Name.ToNativePath()), Arg.Any<string>());
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static ContextMenuSelectionInfo CreateContextMenuSelectionInfo(
        GitRevision? selectedRevision = null,
        RelativePath? relativePath = null,
        bool isDisplayOnlyDiff = false,
        bool isStatusOnly = false,
        int selectedGitItemCount = 1,
        bool isAnyItemIndex = false,
        bool isAnyItemWorkTree = false,
        bool isBareRepository = false,
        bool allFilesExist = true,
        bool allDirectoriesExist = false,
        bool allFilesOrUntrackedDirectoriesExist = false,
        bool isAnyTracked = true,
        bool supportPatches = true,
        bool isDeleted = false,
        bool isAnySubmodule = false)
    {
        return new ContextMenuSelectionInfo(
            selectedRevision,
            relativePath,
            isDisplayOnlyDiff,
            isStatusOnly,
            selectedGitItemCount,
            isAnyItemIndex,
            isAnyItemWorkTree,
            isBareRepository,
            allFilesExist,
            allDirectoriesExist,
            allFilesOrUntrackedDirectoriesExist,
            isAnyTracked,
            supportPatches,
            isDeleted,
            isAnySubmodule);
    }

    #region difftool menu

    [Test]
    public void BrowseDiff_DifftoolMenu_Default()
    {
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo();
        _controller.ShouldShowDifftoolMenus(selectionInfo).Should().BeTrue();
    }

    [TestCase(0)]
    [TestCase(1)]
    public void BrowseDiff_DifftoolMenu_Selected(int t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, selectedGitItemCount: t);
        _controller.ShouldShowDifftoolMenus(selectionInfo).Should().Be(t > 0);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_DifftoolMenu_BareRepo(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isBareRepository: t);
        _controller.ShouldShowDifftoolMenus(selectionInfo).Should().BeTrue();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_DifftoolMenu_DisplayOnly(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isDisplayOnlyDiff: t);
        _controller.ShouldShowDifftoolMenus(selectionInfo).Should().Be(!t);
    }

    #endregion

    #region reset menu

    [Test]
    public void BrowseDiff_ResetMenu_Default()
    {
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo();
        _controller.ShouldShowResetFileMenus(selectionInfo).Should().BeTrue();
    }

    [TestCase(0)]
    [TestCase(1)]
    public void BrowseDiff_ResetMenu_Selected(int t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, selectedGitItemCount: t);
        _controller.ShouldShowResetFileMenus(selectionInfo).Should().Be(t > 0);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_ResetMenu_Tracked(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnyTracked: t);
        _controller.ShouldShowResetFileMenus(selectionInfo).Should().Be(t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_ResetMenu_BareRepo(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isBareRepository: t);
        _controller.ShouldShowResetFileMenus(selectionInfo).Should().Be(!t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_ResetMenu_DisplayOnly(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isDisplayOnlyDiff: t);
        _controller.ShouldShowResetFileMenus(selectionInfo).Should().Be(!t);
    }

    #endregion

    #region main menu

    [Test]
    public void BrowseDiff_MainMenus_NoSelection()
    {
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(selectedGitItemCount: 0, allFilesExist: false, isAnyTracked: false, supportPatches: false);
        _controller.ShouldShowMenuSaveAs(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuCherryPick(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuStage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuUnstage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowSubmoduleMenus(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuDeleteFile(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuCopyFileName(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuShowInFolder(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuShowInFileTree(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuFileHistory(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuBlame(selectionInfo).Should().BeFalse();
    }

    [Test]
    public void BrowseDiff_MainMenus_Default()
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(selectedRevision: rev);
        _controller.ShouldShowMenuSaveAs(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuCherryPick(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuStage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuUnstage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowSubmoduleMenus(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuDeleteFile(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuCopyFileName(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuShowInFolder(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuShowInFileTree(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuFileHistory(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuBlame(selectionInfo).Should().BeTrue();
    }

    [TestCase(0)]
    [TestCase(1)]
    public void BrowseDiff_MainMenus_SingleSelected(int t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(selectedRevision: rev, selectedGitItemCount: t);
        _controller.ShouldShowMenuSaveAs(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuStage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuUnstage(selectionInfo).Should().BeFalse();
        _controller.ShouldShowSubmoduleMenus(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuDeleteFile(selectionInfo).Should().BeFalse();
        _controller.ShouldShowMenuCopyFileName(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuShowInFolder(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuShowInFileTree(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuFileHistory(selectionInfo).Should().Be(t != 0);
        _controller.ShouldShowMenuBlame(selectionInfo).Should().Be(t != 0);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_StageMenus_WorkTree(bool t)
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnyItemIndex: t);
        _controller.ShouldShowMenuUnstage(selectionInfo).Should().Be(t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_StageMenus_Index(bool t)
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnyItemWorkTree: t);
        _controller.ShouldShowMenuStage(selectionInfo).Should().Be(t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_EditOpen_IsAnySubmodule(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(selectedRevision: rev, isAnySubmodule: t);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().Be(!t);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void BrowseDiff_OpenRevisionFile_Commit(int t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, selectedGitItemCount: t);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().Be(t == 1);
    }

    [Test]
    public void BrowseDiff_OpenRevisionFile_WorkTree()
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeFalse();
    }

    [Test]
    public void BrowseDiff_OpenRevisionFile_Index()
    {
        GitRevision rev = new(ObjectId.IndexId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeFalse();
    }

    [Test]
    public void BrowseDiff_OpenRevisionFile_DisplayOnly()
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isDisplayOnlyDiff: true);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeFalse();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_SupportLinePatches(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, supportPatches: t);
        _controller.ShouldShowMenuSaveAs(selectionInfo).Should().BeTrue();
        _controller.ShouldShowMenuCherryPick(selectionInfo).Should().Be(t);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().BeTrue();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_DisplayOnlyDiff(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isDisplayOnlyDiff: t);
        _controller.ShouldShowMenuSaveAs(selectionInfo).Should().Be(!t);
        _controller.ShouldShowMenuOpenRevision(selectionInfo).Should().Be(!t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_StatusOnlyDiff(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isStatusOnly: t, isAnyTracked: !t);
        _controller.ShouldShowMenuCopyFileName(selectionInfo).Should().Be(!t);
        _controller.ShouldShowMenuShowInFolder(selectionInfo).Should().Be(!t);
        _controller.ShouldShowMenuShowInFileTree(selectionInfo).Should().Be(!t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_ShowInFileTree(bool t)
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isDeleted: t);
        _controller.ShouldShowMenuCopyFileName(selectionInfo).Should().Be(true);
        _controller.ShouldShowMenuShowInFolder(selectionInfo).Should().Be(true);
        _controller.ShouldShowMenuShowInFileTree(selectionInfo).Should().Be(!t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_DeleteFile_WorkTree(bool t)
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, allFilesOrUntrackedDirectoriesExist: t);
        _controller.ShouldShowMenuDeleteFile(selectionInfo).Should().Be(t);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BrowseDiff_DeleteFile_Index(bool t)
    {
        GitRevision rev = new(ObjectId.IndexId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, allFilesOrUntrackedDirectoriesExist: t);
        _controller.ShouldShowMenuDeleteFile(selectionInfo).Should().Be(t);
    }

    [TestCase(true, true, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, false)]
    public void BrowseDiff_Submodules_WorkTree(bool isAnySubmodule, bool submodulesExist, bool expected)
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnySubmodule: isAnySubmodule, allDirectoriesExist: submodulesExist);
        _controller.ShouldShowSubmoduleMenus(selectionInfo).Should().Be(expected);
    }

    [TestCase(1, true, false, false, true)]
    [TestCase(1, true, false, true, true)]
    [TestCase(1, true, true, false, true)]
    [TestCase(1, false, false, true, false)]
    [TestCase(1, false, true, true, false)]
    [TestCase(2, true, false, true, false)]
    [TestCase(2, true, true, true, false)]
    public void ShouldShowMenuStopTracking_should_include_submodules_in_worktree_view(int selectedGitItemCount, bool isAnyTracked, bool isAnySubmodule, bool isAnyItemIndex, bool expected)
    {
        GitRevision rev = new(isAnyItemIndex ? ObjectId.IndexId : ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, selectedGitItemCount: selectedGitItemCount, isAnyTracked: isAnyTracked, isAnySubmodule: isAnySubmodule, isAnyItemWorkTree: !isAnyItemIndex, isAnyItemIndex: isAnyItemIndex);
        _controller.ShouldShowMenuStopTracking(selectionInfo).Should().Be(expected);
    }

    [Test]
    public void ShouldShowMenuStopTracking_should_exclude_submodule_in_historical_revision()
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnyTracked: true, isAnySubmodule: true);
        _controller.ShouldShowMenuStopTracking(selectionInfo).Should().BeFalse();
    }

    [Test]
    public void ShouldShowMenuStopTracking_should_include_file_in_historical_revision_unchanged()
    {
        GitRevision rev = new(ObjectId.Random());
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, isAnyTracked: true, isAnySubmodule: false);
        _controller.ShouldShowMenuStopTracking(selectionInfo).Should().BeTrue();
    }

    [Test]
    public void ShouldShowMenuStopTracking_should_exclude_folder_selection_with_single_submodule()
    {
        GitRevision rev = new(ObjectId.WorkTreeId);
        ContextMenuSelectionInfo selectionInfo = CreateContextMenuSelectionInfo(rev, relativePath: new RelativePath("folder/"), isAnyTracked: true, isAnySubmodule: true, isAnyItemWorkTree: true);
        _controller.ShouldShowMenuStopTracking(selectionInfo).Should().BeFalse();
    }

    #endregion
}
