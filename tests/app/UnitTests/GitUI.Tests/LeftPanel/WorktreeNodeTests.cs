using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.LeftPanel;
using GitUI.Properties;
using NSubstitute;

namespace GitUITests.LeftPanel;

[Apartment(ApartmentState.STA)]
public sealed class WorktreeNodeTests
{
    private const string BranchName = "feature";
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    private TreeView _treeView = null!;
    private TestTree _tree = null!;

    [SetUp]
    public void Setup()
    {
        _treeView = new TreeView();
        _ = _treeView.Handle;
        _tree = new TestTree(_treeView.Nodes.Add("Worktrees"), Substitute.For<IGitUICommandsSource>());
    }

    [TearDown]
    public void TearDown()
    {
        _tree.Dispose();
        _treeView.Dispose();
    }

    [Test]
    public void ApplyStyle_should_show_the_worktree_icon_for_a_plain_worktree()
    {
        TreeNode node = Style(new GitWorktree(Path.Combine("repos", BranchName), GitWorktreeHeadType.Branch, Sha, BranchName, IsDeleted: false));

        node.ImageKey.Should().Be(nameof(Images.WorkTree));
        node.SelectedImageKey.Should().Be(nameof(Images.WorkTree));
        node.ForeColor.Should().NotBe(SystemColors.GrayText);
        node.ToolTipText.Should().NotContain("Locked").And.NotContain("Prunable");
    }

    [Test]
    public void ApplyStyle_should_show_the_locked_icon_and_reason_for_a_locked_worktree()
    {
        TreeNode node = Style(new GitWorktree(Path.Combine("repos", BranchName), GitWorktreeHeadType.Branch, Sha, BranchName, IsDeleted: false)
        {
            IsLocked = true,
            LockReason = "on USB drive"
        });

        node.ImageKey.Should().Be(nameof(Images.Lock));
        node.SelectedImageKey.Should().Be(nameof(Images.Lock));
        node.ToolTipText.Should().EndWith("\nLocked: on USB drive");
    }

    [Test]
    public void ApplyStyle_should_prefer_the_locked_icon_for_a_locked_worktree_whose_directory_is_missing()
    {
        // Locking keeps a worktree on a removable drive from being pruned while the drive is unplugged.
        TreeNode node = Style(new GitWorktree(Path.Combine("removable", BranchName), GitWorktreeHeadType.Branch, Sha, BranchName, IsDeleted: true)
        {
            IsLocked = true
        });

        node.ImageKey.Should().Be(nameof(Images.Lock));
        node.ForeColor.Should().Be(SystemColors.GrayText);
        node.ToolTipText.Should().EndWith("\nLocked");
    }

    [Test]
    public void ApplyStyle_should_show_the_deleted_icon_for_a_deleted_worktree()
    {
        TreeNode node = Style(new GitWorktree(@"C:\repos\gone", GitWorktreeHeadType.Branch, Sha, "gone", IsDeleted: true));

        node.ImageKey.Should().Be(nameof(Images.DeleteFile));
        node.ForeColor.Should().Be(SystemColors.GrayText);
    }

    [Test]
    public void ApplyStyle_should_show_the_deleted_icon_and_reason_for_a_prunable_worktree()
    {
        TreeNode node = Style(new GitWorktree(@"C:\repos\broken", GitWorktreeHeadType.Branch, Sha, "broken", IsDeleted: false)
        {
            IsPrunable = true,
            PrunableReason = "gitdir file points to non-existent location"
        });

        node.ImageKey.Should().Be(nameof(Images.DeleteFile));
        node.ForeColor.Should().Be(SystemColors.GrayText);
        node.ToolTipText.Should().EndWith("\nPrunable: gitdir file points to non-existent location");
    }

    [Test]
    public void OnSelected_should_preview_the_worktree_head_without_a_missing_revision_dialog()
    {
        IBrowseRepo browseRepo = Substitute.For<IBrowseRepo>();
        _tree.UICommands.BrowseRepo.Returns(browseRepo);
        TreeNode node = Style(new GitWorktree(Path.Combine("repos", BranchName), GitWorktreeHeadType.Branch, Sha, BranchName, IsDeleted: false));

        Node.GetNode(node).OnSelected();
        Application.DoEvents();

        browseRepo.Received(1).GoToRef(Sha, showNoRevisionMsg: Arg.Is(false), toggleSelection: Arg.Any<bool>());
    }

    private TreeNode Style(GitWorktree worktree)
    {
        WorktreeNode node = new(_tree, worktree, isCurrent: false, displayPath: Path.GetFileName(worktree.Path));
        _tree.Nodes.AddNode(node);
        _tree.Nodes.FillTreeViewNode(_tree.TreeViewNode);

        return node.TreeViewNode;
    }

    private sealed class TestTree : Tree
    {
        public TestTree(TreeNode treeNode, IGitUICommandsSource uiCommands)
            : base(treeNode, uiCommands)
        {
        }
    }
}
