using System.ComponentModel;
using GitCommands;
using GitCommands.Git;
using GitCommands.Submodules;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.LeftPanel;
using GitUI.ScriptsEngine;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;

namespace GitUITests.LeftPanel;

[Apartment(ApartmentState.STA)]
public sealed class RepoObjectsTreeTests
{
    private RepoObjectsTree _tree = null!;
    private RepoObjectsTree.TestAccessor _testAccessor = default!;
    private IRevisionGridInfo _revisionGridInfo = null!;
    private CommandsHost _host = null!;

    [SetUp]
    public void SetUp()
    {
        IGitModule module = Substitute.For<IGitModule>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(ISubmoduleStatusProvider)).Returns(Substitute.For<ISubmoduleStatusProvider>());

        // The context menu of a local branch lists the user scripts.
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        scriptsManager.GetScripts().Returns(new BindingList<ScriptInfo>());
        commands.GetService(typeof(IScriptsManager)).Returns(scriptsManager);
        commands.GetService(typeof(ResourceManager.IHotkeySettingsLoader)).Returns(Substitute.For<ResourceManager.IHotkeySettingsLoader>());

        _revisionGridInfo = Substitute.For<IRevisionGridInfo>();
        _revisionGridInfo.GetCurrentBranch().Returns("main");

        // Initialize gets the command source from the parent, so that the trees are created with the grid info.
        _host = new CommandsHost(commands);
        _tree = new RepoObjectsTree();
        _host.Controls.Add(_tree);
        _tree.Initialize(
            Substitute.For<IAheadBehindDataProvider>(),
            _ => { },
            Substitute.For<ICheckRefs>(),
            _revisionGridInfo);
        _testAccessor = _tree.GetTestAccessor();

        // A tree view without a window handle defers setting its selected node,
        // which the context menu relies on.
        _ = _testAccessor.TreeView.Handle;
    }

    [TearDown]
    public void TearDown()
    {
        _tree.Dispose();
        _host.Dispose();
    }

    [Test]
    public void AddTree_should_add_the_bisect_tree_as_the_first_root_node()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);

        _testAccessor.TreeView.Nodes[0].Tag.Should().BeSameAs(_testAccessor.BisectTree);
        _testAccessor.TreeView.Nodes[0].Text.Should().Be(TranslatedStrings.Bisect);
    }

    [Test]
    public void AddTree_should_add_the_bisect_tree_first_and_the_other_trees_in_position_index_order()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);

        _testAccessor.TreeView.Nodes.Cast<TreeNode>().Select(node => node.Text).Should().Equal(
            TranslatedStrings.Bisect,
            TranslatedStrings.Branches,
            TranslatedStrings.Remotes,
            TranslatedStrings.Worktrees,
            TranslatedStrings.Tags,
            TranslatedStrings.Submodules,
            TranslatedStrings.Stashes);
    }

    [Test]
    public void ReorderTreeNode_should_not_move_the_bisect_tree_up_or_down()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);
        TreeNode bisectNode = _testAccessor.TreeView.Nodes[0];
        string[] orderBefore = GetNodeTexts();

        _testAccessor.ReorderTreeNode(bisectNode, up: true);
        _testAccessor.ReorderTreeNode(bisectNode, up: false);

        GetNodeTexts().Should().Equal(orderBefore);
    }

    [Test]
    public void ReorderTreeNode_should_not_move_a_tree_above_the_bisect_tree()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);
        TreeNode nodeBelowBisect = _testAccessor.TreeView.Nodes[1];
        string[] orderBefore = GetNodeTexts();

        _testAccessor.ReorderTreeNode(nodeBelowBisect, up: true);

        GetNodeTexts().Should().Equal(orderBefore);
    }

    [Test]
    public void context_menu_should_hide_move_up_and_down_for_the_bisect_tree()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);
        _testAccessor.SelectTree(_testAccessor.BisectTree);
        _testAccessor.OpenContextMenu();

        // Assert Enabled rather than Visible: a ToolStripItem's Visible always reads false
        // while the ContextMenuStrip is not shown, which is the case in unit tests.
        _testAccessor.ContextMenu.Items["mnubtnMoveUp"]!.Enabled.Should().BeFalse();
        _testAccessor.ContextMenu.Items["mnubtnMoveDown"]!.Enabled.Should().BeFalse();
    }

    [Test]
    public void context_menu_should_disable_move_up_for_the_tree_below_the_bisect_tree()
    {
        _testAccessor.AddTree(_testAccessor.BisectTree);
        Tree treeBelowBisect = (Tree)_testAccessor.TreeView.Nodes[1].Tag!;
        _testAccessor.SelectTree(treeBelowBisect);
        _testAccessor.OpenContextMenu();

        // Assert Enabled rather than Visible: a ToolStripItem's Visible always reads false
        // while the ContextMenuStrip is not shown, which is the case in unit tests.
        _testAccessor.ContextMenu.Items["mnubtnMoveUp"]!.Enabled.Should().BeFalse();
        _testAccessor.ContextMenu.Items["mnubtnMoveDown"]!.Enabled.Should().BeTrue();
    }

    [Test]
    public void context_menu_should_offer_worktree_actions_on_worktrees_and_folder_actions_on_their_folders()
    {
        _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\project.worktrees\agent\one", GitWorktreeHeadType.Branch, Sha1: null, "one", IsDeleted: false),
                new(@"C:\repos\project.worktrees\agent\two", GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
                new(@"C:\repos\project.worktrees\release\three", GitWorktreeHeadType.Branch, Sha1: null, "three", IsDeleted: false),
            ],
            @"C:\repos\project");
        string worktrees = _testAccessor.WorktreeTree.TreeViewNode.Text;

        _testAccessor.SelectNode<WorktreeFolderNode>([worktrees, "agent"]);
        _testAccessor.OpenContextMenu();

        _testAccessor.ContextMenu.Items["mnubtnOpenWorktree"]!.Enabled.Should().BeFalse();
        _testAccessor.ContextMenu.Items["mnubtnDeleteWorktree"]!.Enabled.Should().BeFalse();
        _testAccessor.ContextMenu.Items["mnubtnDeleteFolderWorktrees"]!.Enabled.Should().BeTrue();
        _testAccessor.ContextMenu.Items["mnubtnCopyWorktreePath"]!.Enabled.Should().BeTrue();
        _testAccessor.ContextMenu.Items["mnubtnExpand"]!.Enabled.Should().BeTrue();

        _testAccessor.SelectNode<WorktreeNode>([worktrees, "agent", "one (one)"]);
        _testAccessor.OpenContextMenu();

        _testAccessor.ContextMenu.Items["mnubtnOpenWorktree"]!.Enabled.Should().BeTrue();
        _testAccessor.ContextMenu.Items["mnubtnDeleteWorktree"]!.Enabled.Should().BeTrue();
        _testAccessor.ContextMenu.Items["mnubtnDeleteFolderWorktrees"]!.Enabled.Should().BeFalse();
        _testAccessor.ContextMenu.Items["mnubtnCopyWorktreePath"]!.Enabled.Should().BeTrue();
    }

    [Test]
    public void SelectGitRef_should_select_the_tag_and_not_a_worktree_folder_with_the_same_name()
    {
        // The worktrees are shown before the tags.
        _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\project.worktrees\release\one", GitWorktreeHeadType.Branch, Sha1: null, "one", IsDeleted: false),
                new(@"C:\repos\project.worktrees\agent\two", GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
            ],
            @"C:\repos\project");
        Tree tagTree = _testAccessor.TagTree;
        Nodes tags = new(tagTree);
        tags.AddNode(new TagNode(tagTree, ObjectId.Parse("1111111111111111111111111111111111111111"), "release", visible: true));
        tagTree.GetTreeTestAccessor().ReplaceNodes(tags, firstTime: true);

        _tree.SelectGitRef("release");

        _testAccessor.TreeView.SelectedNode.Should().NotBeNull();
        _testAccessor.TreeView.SelectedNode!.Tag.Should().BeOfType<TagNode>().Which.FullPath.Should().Be("release");
    }

    [Test]
    public void context_menu_should_disable_deleting_the_worktrees_of_a_folder_when_all_are_locked()
    {
        _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\project.worktrees\agent\one", GitWorktreeHeadType.Branch, Sha1: null, "one", IsDeleted: false) { IsLocked = true },
                new(@"C:\repos\project.worktrees\agent\two", GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false) { IsLocked = true },
                new(@"C:\repos\project.worktrees\release\three", GitWorktreeHeadType.Branch, Sha1: null, "three", IsDeleted: false),
            ],
            @"C:\repos\project");
        string worktrees = _testAccessor.WorktreeTree.TreeViewNode.Text;

        _testAccessor.SelectNode<WorktreeFolderNode>([worktrees, "agent"]);
        _testAccessor.OpenContextMenu();

        _testAccessor.ContextMenu.Items["mnubtnDeleteFolderWorktrees"]!.Enabled.Should().BeFalse();
    }

    [Test]
    public void BranchTree_should_mark_the_branches_checked_out_in_another_worktree()
    {
        FillBranches("main", "feature/one", "two", "three", "four");
        FillWorktrees(@"C:\repos\project");

        LocalBranchNode one = GetBranch("feature/one");
        one.Worktree.Should().NotBeNull();
        one.Worktree!.Path.Should().Be(@"C:\repos\project.worktrees\agent\one");
        one.TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalWorktreeImageKey);
        one.TreeViewNode.ToolTipText.Should().Be(string.Format(TranslatedStrings.BranchCheckedOutInWorktree, @"C:\repos\project.worktrees\agent\one"));
        GetBranch("two").Worktree.Should().NotBeNull();

        // The current branch is shown in bold, without the mark.
        LocalBranchNode main = GetBranch("main");
        main.Worktree!.Path.Should().Be(@"C:\repos\project");
        main.TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
        main.TreeViewNode.ToolTipText.Should().BeEmpty();

        // A detached worktree has no branch, and "four" is not checked out.
        GetBranch("three").Worktree.Should().BeNull();
        GetBranch("four").Worktree.Should().BeNull();
        GetBranch("four").TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
    }

    [Test]
    public void BranchTree_should_mark_the_branch_of_the_main_worktree_from_a_linked_worktree()
    {
        _revisionGridInfo.GetCurrentBranch().Returns("feature/one");
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project.worktrees\agent\one");

        GetBranch("main").Worktree!.Path.Should().Be(@"C:\repos\project");
        GetBranch("main").TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalWorktreeImageKey);
        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
    }

    [Test]
    public void BranchTree_should_mark_the_branches_whichever_tree_is_loaded_first()
    {
        FillWorktrees(@"C:\repos\project");
        FillBranches("main", "feature/one");

        GetBranch("feature/one").Worktree.Should().NotBeNull();
        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalWorktreeImageKey);
    }

    [Test]
    public void BranchTree_should_unmark_a_branch_when_its_worktree_is_gone()
    {
        FillBranches("main", "feature/one", "two");
        FillWorktrees(@"C:\repos\project");

        _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\project.worktrees\agent\two", GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
            ],
            @"C:\repos\project",
            firstTime: false);

        LocalBranchNode one = GetBranch("feature/one");
        one.Worktree.Should().BeNull();
        one.TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
        one.TreeViewNode.ToolTipText.Should().BeEmpty();
        GetBranch("two").Worktree.Should().NotBeNull();
    }

    [Test]
    public void BranchTree_should_unmark_the_branches_while_the_worktrees_are_hidden()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");

        _testAccessor.RemoveTree(_testAccessor.WorktreeTree);

        GetBranch("main").Worktree.Should().BeNull();
        GetBranch("feature/one").Worktree.Should().BeNull();
        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));

        // Shown again, the tree is not reloaded.
        _testAccessor.AddTree(_testAccessor.WorktreeTree);

        GetBranch("feature/one").Worktree.Should().NotBeNull();
        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalWorktreeImageKey);
    }

    [Test]
    public void BranchTree_should_unmark_the_branches_of_the_previous_repository()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");

        _host.RaiseUICommandsChanged();
        FillBranches("main", "feature/one");

        GetBranch("feature/one").Worktree.Should().BeNull();
    }

    [Test]
    public void BranchTree_should_not_mark_the_branches_with_the_hidden_worktrees_of_the_previous_repository()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");
        _testAccessor.RemoveTree(_testAccessor.WorktreeTree);

        // Switch to another repository with the same branches, as FormBrowse does.
        _tree.ClearTrees();
        _host.RaiseUICommandsChanged();
        FillBranches("main", "feature/one");

        // Shown again, the tree is not reloaded.
        _testAccessor.AddTree(_testAccessor.WorktreeTree);

        GetBranch("feature/one").Worktree.Should().BeNull();
        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
        _testAccessor.WorktreeTree.FindWorktree(@"C:\repos\project.worktrees\agent\one").Should().BeNull();
    }

    [Test]
    public void BranchTree_should_restyle_the_branches_when_shown_again_after_the_worktrees_were_hidden()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");

        _testAccessor.RemoveTree(_testAccessor.BranchTree);
        _testAccessor.RemoveTree(_testAccessor.WorktreeTree);
        _testAccessor.AddTree(_testAccessor.BranchTree);

        LocalBranchNode one = GetBranch("feature/one");
        one.Worktree.Should().BeNull();
        one.TreeViewNode.ImageKey.Should().Be(nameof(GitUI.Properties.Images.BranchLocal));
        one.TreeViewNode.ToolTipText.Should().BeEmpty();
        one.TreeViewNode.ForeColor.Should().Be(_testAccessor.TreeView.ForeColor);

        // The other way round: the branches get the worktrees shown while they were hidden.
        _testAccessor.RemoveTree(_testAccessor.BranchTree);
        _testAccessor.AddTree(_testAccessor.WorktreeTree);
        _testAccessor.AddTree(_testAccessor.BranchTree);

        one.Worktree.Should().NotBeNull();
        one.TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalWorktreeImageKey);
        one.TreeViewNode.ToolTipText.Should().Be(string.Format(TranslatedStrings.BranchCheckedOutInWorktree, @"C:\repos\project.worktrees\agent\one"));
        one.TreeViewNode.ForeColor.Should().Be(_testAccessor.TreeView.ForeColor);

        // The worktrees reloaded while the branches are hidden, with a worktree moved elsewhere.
        _testAccessor.RemoveTree(_testAccessor.BranchTree);
        _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\moved", GitWorktreeHeadType.Branch, Sha1: null, "feature/one", IsDeleted: false),
            ],
            @"C:\repos\project",
            firstTime: false);
        _testAccessor.AddTree(_testAccessor.BranchTree);

        one.TreeViewNode.ToolTipText.Should().Be(string.Format(TranslatedStrings.BranchCheckedOutInWorktree, @"C:\repos\moved"));
        one.TreeViewNode.ForeColor.Should().Be(_testAccessor.TreeView.ForeColor);
    }

    [Test]
    public void ShowBranch_should_be_hidden_for_a_branch_of_the_previous_repository()
    {
        FillBranches("main", "feature/one");

        // Switch to another repository, whose worktrees are loaded before its branches.
        _tree.ClearTrees();
        _host.RaiseUICommandsChanged();
        FillWorktrees(@"C:\repos\project");
        string worktrees = _testAccessor.WorktreeTree.TreeViewNode.Text;

        _testAccessor.SelectNode<WorktreeNode>([worktrees, "agent", "one (feature/one)"]);
        _testAccessor.OpenContextMenu();

        _testAccessor.ContextMenu.Items["mnubtnShowWorktreeBranch"]!.Enabled.Should().BeFalse();
    }

    [Test]
    public void BranchTree_should_show_the_merged_icon_with_the_worktree_badge()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");

        GetBranch("feature/one").IsMerged = true;

        GetBranch("feature/one").TreeViewNode.ImageKey.Should().Be(LocalBranchNode.BranchLocalMergedWorktreeImageKey);
        GetBranch("feature/one").TreeViewNode.ToolTipText.Should().EndWith(string.Format(TranslatedStrings.BranchCheckedOutInWorktree, @"C:\repos\project.worktrees\agent\one"));
    }

    [Test]
    public void ShowBranch_should_be_hidden_while_the_branches_are_hidden()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");
        string worktrees = _testAccessor.WorktreeTree.TreeViewNode.Text;

        _testAccessor.RemoveTree(_testAccessor.BranchTree);
        _testAccessor.SelectNode<WorktreeNode>([worktrees, "agent", "one (feature/one)"]);
        _testAccessor.OpenContextMenu();

        _testAccessor.ContextMenu.Items["mnubtnShowWorktreeBranch"]!.Enabled.Should().BeFalse();
    }

    [Test]
    public void ShowWorktree_should_select_the_worktree_of_the_branch_and_expand_its_folder()
    {
        FillBranches("main", "feature/one", "four");
        FillWorktrees(@"C:\repos\project");
        WorktreeNode worktree = _testAccessor.WorktreeTree.FindWorktree(@"C:\repos\project.worktrees\agent\one")!;
        worktree.TreeViewNode.Parent!.Collapse();
        _testAccessor.WorktreeTree.TreeViewNode.Collapse();
        string branches = _testAccessor.BranchTree.TreeViewNode.Text;

        _testAccessor.SelectNode<LocalBranchNode>([branches, "four"]);
        _testAccessor.OpenContextMenu();
        _testAccessor.ContextMenu.Items["mnubtnShowBranchWorktree"]!.Enabled.Should().BeFalse();

        _testAccessor.SelectNode<LocalBranchNode>([branches, "feature", "one"]);
        _testAccessor.OpenContextMenu();
        ToolStripItem showWorktree = _testAccessor.ContextMenu.Items["mnubtnShowBranchWorktree"]!;
        showWorktree.Enabled.Should().BeTrue();
        showWorktree.PerformClick();

        _testAccessor.TreeView.SelectedNode.Should().BeSameAs(worktree.TreeViewNode);
        worktree.TreeViewNode.Parent!.IsExpanded.Should().BeTrue();
        _testAccessor.WorktreeTree.TreeViewNode.IsExpanded.Should().BeTrue();

        // The current branch shows the current worktree.
        _testAccessor.SelectNode<LocalBranchNode>([branches, "main"]);
        _testAccessor.OpenContextMenu();
        showWorktree.Enabled.Should().BeTrue();
        showWorktree.PerformClick();

        _testAccessor.TreeView.SelectedNode.Should().BeSameAs(_testAccessor.WorktreeTree.FindWorktree(@"C:\repos\project")!.TreeViewNode);
    }

    [Test]
    public void ShowBranch_should_select_the_branch_of_the_worktree_and_expand_its_folder()
    {
        FillBranches("main", "feature/one");
        FillWorktrees(@"C:\repos\project");
        LocalBranchNode branch = GetBranch("feature/one");
        branch.TreeViewNode.Parent!.Collapse();
        string worktrees = _testAccessor.WorktreeTree.TreeViewNode.Text;

        // The detached worktree has no branch, and the branch "two" is not shown.
        _testAccessor.SelectNode<WorktreeNode>([worktrees, "three (detached at 3333333)"]);
        _testAccessor.OpenContextMenu();
        _testAccessor.ContextMenu.Items["mnubtnShowWorktreeBranch"]!.Enabled.Should().BeFalse();

        _testAccessor.SelectNode<WorktreeNode>([worktrees, "agent", "two (two)"]);
        _testAccessor.OpenContextMenu();
        _testAccessor.ContextMenu.Items["mnubtnShowWorktreeBranch"]!.Enabled.Should().BeFalse();

        _testAccessor.SelectNode<WorktreeNode>([worktrees, "agent", "one (feature/one)"]);
        _testAccessor.OpenContextMenu();
        ToolStripItem showBranch = _testAccessor.ContextMenu.Items["mnubtnShowWorktreeBranch"]!;
        showBranch.Enabled.Should().BeTrue();
        showBranch.PerformClick();

        _testAccessor.TreeView.SelectedNode.Should().BeSameAs(branch.TreeViewNode);
        branch.TreeViewNode.Parent!.IsExpanded.Should().BeTrue();
    }

    private void FillBranches(params string[] names)
        => _testAccessor.BranchTree.GetTestAccessor().FillTree(
            [.. names.Select(name => new GitRef(null!, ObjectId.Parse("1111111111111111111111111111111111111111"), $"refs/heads/{name}"))]);

    // The worktrees of the main project and three linked ones; one of them is detached.
    private void FillWorktrees(string workingDir)
        => _testAccessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(@"C:\repos\project", GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(@"C:\repos\project.worktrees\agent\one", GitWorktreeHeadType.Branch, Sha1: null, "feature/one", IsDeleted: false),
                new(@"C:\repos\project.worktrees\agent\two", GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
                new(@"C:\repos\project.worktrees\three", GitWorktreeHeadType.Detached, Sha1: "3333333333333333333333333333333333333333", Branch: null, IsDeleted: false),
            ],
            workingDir);

    private LocalBranchNode GetBranch(string name)
        => _testAccessor.BranchTree.DepthEnumerator<LocalBranchNode>().Single(node => node.FullPath == name);

    private string[] GetNodeTexts()
        => _testAccessor.TreeView.Nodes.Cast<TreeNode>().Select(node => node.Text).ToArray();

    private sealed class CommandsHost(IGitUICommands commands) : Control, IGitUICommandsSource
    {
        public event EventHandler<GitUICommandsChangedEventArgs>? UICommandsChanged;

        public IGitUICommands UICommands => commands;

        public void RaiseUICommandsChanged()
            => UICommandsChanged?.Invoke(this, new GitUICommandsChangedEventArgs(commands));
    }
}
