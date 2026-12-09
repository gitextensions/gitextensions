using System.Collections;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.LeftPanel;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitUITests.LeftPanel;

[Apartment(ApartmentState.STA)]
public sealed class WorktreeTreeTests
{
    private const string Sha = "1111111111111111111111111111111111111111";
    private const string Main = @"C:\repos\project";

    private static readonly char Sep = Path.DirectorySeparatorChar;

    private TreeView _treeView = null!;
    private IGitUICommandsSource _uiCommandsSource = null!;
    private WorktreeTree _tree = null!;

    [SetUp]
    public void Setup()
    {
        _treeView = new TreeView();
        _ = _treeView.Handle;
        _uiCommandsSource = Substitute.For<IGitUICommandsSource>();
        _tree = new WorktreeTree(_treeView.Nodes.Add("Worktrees"), _uiCommandsSource);
    }

    [TearDown]
    public void TearDown()
    {
        _tree.Dispose();
        _treeView.Dispose();
    }

    [Test]
    public void FillTree_should_keep_flat_siblings_flat()
    {
        FillTree(Main, Worktree(Main, "main"), Worktree(@"C:\repos\project_dev", "dev"), Worktree(@"C:\repos\project_test", "test"));

        DumpTree().Should().Equal(
            "project (main)",
            "dev (dev)",
            "test (test)");
        _tree.TreeViewNode.Nodes.Cast<TreeNode>().Select(node => node.ImageKey).Should().AllBe("WorkTree");
    }

    [Test]
    public void FillTree_should_group_worktrees_into_folders_by_path()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\task-1", "agent/task-1"),
            Worktree(@"C:\repos\project.worktrees\agent\task-2", "agent/task-2"),
            Worktree(@"C:\repos\project.worktrees\plain", "plain"),
            Worktree(@"C:\repos\project.worktrees\release\v1", "release/v1"));

        DumpTree().Should().Equal(
            "project (main)",
            "agent/",
            "  task-1 (agent/task-1)",
            "  task-2 (agent/task-2)",
            "plain (plain)",
            "release/",
            "  v1 (release/v1)");

        TreeNode agent = _tree.TreeViewNode.Nodes[1];
        agent.ImageKey.Should().Be("BranchFolder");
        agent.Nodes[0].ImageKey.Should().Be("WorkTree");
        agent.Nodes[0].Tag.Should().BeOfType<WorktreeNode>();
    }

    [Test]
    public void FillTree_should_compact_single_child_folder_chains()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\one", "one"),
            Worktree(@"C:\repos\project.worktrees\d\two", "two"));

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/",
            "  one (one)",
            "d/",
            "  two (two)");
    }

    [Test]
    public void FillTree_should_not_compact_a_folder_which_also_holds_a_worktree()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\x\y", "y"),
            Worktree(@"C:\repos\project.worktrees\x\y\z\w", "w"),
            Worktree(@"C:\repos\project.worktrees\other", "other"));

        DumpTree().Should().Equal(
            "project (main)",
            "x/",
            "  y (y)",
            "  y/z/",
            "    w (w)",
            "other (other)");
    }

    [Test]
    public void FillTree_should_keep_folders_that_differ_only_in_case_apart()
    {
        // The paths are shown as git lists them, since the file system may be case-sensitive.
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\Team\one", "one"),
            Worktree(@"C:\repos\project.worktrees\team\two", "two"),
            Worktree(@"C:\repos\project.worktrees\other\three", "three"));

        DumpTree().Should().Equal(
            "project (main)",
            "Team/",
            "  one (one)",
            "team/",
            "  two (two)",
            "other/",
            "  three (three)");
    }

    [Test]
    public void FillTree_should_keep_the_main_worktree_first_and_at_the_top_level()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project\.worktrees\a\one", "one"),
            Worktree(@"C:\repos\project\.worktrees\b\two", "two"));

        DumpTree().Should().Equal(
            "project (main)",
            "a/",
            "  one (one)",
            "b/",
            "  two (two)");
        _tree.TreeViewNode.Nodes[0].Tag.Should().BeOfType<WorktreeNode>().Which.Worktree.IsMain.Should().BeTrue();
    }

    [Test]
    public void FillTree_should_show_worktrees_outside_the_common_root_with_their_full_path_at_the_top_level()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\team\one", "one"),
            Worktree(@"C:\repos\project.worktrees\team\two", "two"),
            Worktree(@"C:\elsewhere\nested\three", "three"),
            Worktree(@"D:\other-drive\four", "four"));

        DumpTree().Should().Equal(
            "project (main)",
            "project.worktrees/team/",
            "  one (one)",
            "  two (two)",
            @"C:\elsewhere\nested\three (three)",
            @"D:\other-drive\four (four)");
    }

    [Test]
    public void FillTree_should_keep_a_single_linked_worktree_outside_the_parent_folder_at_the_top_level()
    {
        // With one linked worktree there is no common prefix to strip, so its relative path starts with "..".
        FillTree(Main, Worktree(Main, "main"), Worktree(@"C:\worktrees\project\one", "one"));

        DumpTree().Should().Equal(
            "project (main)",
            @"C:\worktrees\project\one (one)");
    }

    [Test]
    public void FillTree_should_keep_the_full_path_of_worktrees_outside_the_parent_folder_which_share_a_prefix()
    {
        // Their relative paths share "..\worktrees\project\", which must not be stripped like a common prefix inside the parent folder.
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\worktrees\project\a", "a"),
            Worktree(@"C:\worktrees\project\b", "b"));

        DumpTree().Should().Equal(
            "project (main)",
            @"C:\worktrees\project\a (a)",
            @"C:\worktrees\project\b (b)");
    }

    [Test]
    public void FillTree_should_keep_the_full_path_of_worktrees_on_another_drive_which_share_a_prefix()
    {
        // Their relative paths are rooted and share "D:\worktrees\".
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"D:\worktrees\a", "a"),
            Worktree(@"D:\worktrees\b", "b"));

        DumpTree().Should().Equal(
            "project (main)",
            @"D:\worktrees\a (a)",
            @"D:\worktrees\b (b)");
    }

    [TestCase("TEMP")]
    [TestCase("LOCALAPPDATA")]
    [TestCase("APPDATA")]
    [TestCase("ONEDRIVE")]
    [TestCase("USERPROFILE")]
    [TestCase("PUBLIC")]
    [TestCase("PROGRAMDATA")]
    [TestCase("PROGRAMFILES")]
    [TestCase("PROGRAMFILES(X86)")]
    [TestCase("SYSTEMROOT")]
    public void FillTree_should_abbreviate_a_full_path_in_a_special_folder(string variable)
    {
        string? folder = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Ignore($"%{variable}% is not set.");
        }

        string path = Path.Combine(folder, "tool", "session", "one");
        FillTree(Main, Worktree(Main, "main"), Worktree(path, "one"));

        DumpTree().Should().Equal(
            "project (main)",
            $@"%{variable}%\tool\session\one (one)");
    }

    [Test]
    public void FillTree_should_not_abbreviate_a_folder_which_only_starts_like_a_special_folder()
    {
        string path = Environment.GetEnvironmentVariable("USERPROFILE") + @"-other\one";
        FillTree(Main, Worktree(Main, "main"), Worktree(path, "one"));

        DumpTree().Should().Equal(
            "project (main)",
            $"{path} (one)");
    }

    [Test]
    public void FillTree_should_show_the_current_worktree_in_bold_and_expand_its_folders()
    {
        string current = @"C:\repos\project.worktrees\agent\task-2";
        FillTree(
            current,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\task-1", "agent/task-1"),
            Worktree(current, "agent/task-2"),
            Worktree(@"C:\repos\project.worktrees\release\v1", "release/v1"));

        TreeNode agent = _tree.TreeViewNode.Nodes[1];
        TreeNode release = _tree.TreeViewNode.Nodes[2];

        _tree.TreeViewNode.IsExpanded.Should().BeTrue();
        agent.IsExpanded.Should().BeTrue();
        release.IsExpanded.Should().BeFalse();
        agent.Nodes[1].Tag.Should().BeOfType<WorktreeNode>().Which.IsCurrent.Should().BeTrue();
        agent.Nodes[1].NodeFont!.Bold.Should().BeTrue();
        agent.Nodes[0].NodeFont.Should().BeNull();
        agent.NodeFont.Should().BeNull();
    }

    [Test]
    public void FillTree_should_give_folders_their_directory()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one"),
            Worktree(@"C:\repos\project.worktrees\agent\two", "two"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\three", "three"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\four", "four"));

        ((WorktreeFolderNode)FindFolder("agent").Tag!).Directory.Should().Be(@"C:\repos\project.worktrees\agent");
        ((WorktreeFolderNode)FindFolder("a/b/c").Tag!).Directory.Should().Be(@"C:\repos\project.worktrees\a\b\c");
    }

    [Test]
    public void Refresh_should_split_a_compacted_folder_when_a_worktree_is_created_beside_it()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\one", "one"),
            Worktree(@"C:\repos\project.worktrees\d\two", "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a/b/c").Expand();
        _treeView.SelectedNode = FindFolder("a/b/c").Nodes[0];

        RefreshTree(Main, [.. worktrees, Worktree(@"C:\repos\project.worktrees\a\x\three", "three")]);

        SelectedWorktreePath().Should().Be(@"C:\repos\project.worktrees\a\b\c\one");

        DumpTree().Should().Equal(
            "project (main)",
            "a/ +",
            "  b/c/ +",
            "    one (one)",
            "  x/",
            "    three (three)",
            "d/",
            "  two (two)");
    }

    [Test]
    public void Refresh_should_compact_a_folder_again_when_a_worktree_is_deleted()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\one", "one"),
            Worktree(@"C:\repos\project.worktrees\a\x\three", "three"),
            Worktree(@"C:\repos\project.worktrees\d\two", "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").Expand();
        FindFolder("a", "b/c").Expand();
        _treeView.SelectedNode = FindFolder("a", "b/c").Nodes[0];

        RefreshTree(Main, [.. worktrees.Where(worktree => worktree.Branch != "three")]);

        SelectedWorktreePath().Should().Be(@"C:\repos\project.worktrees\a\b\c\one");

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/ +",
            "  one (one)",
            "d/",
            "  two (two)");
    }

    [Test]
    public void Refresh_should_remove_a_folder_when_its_last_worktree_is_deleted()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\one", "one"),
            Worktree(@"C:\repos\project.worktrees\d\two", "two"),
            Worktree(@"C:\repos\project.worktrees\e\three", "three"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").Expand();
        FindFolder("e").Expand();

        RefreshTree(Main, [.. worktrees.Where(worktree => worktree.Branch != "one")]);

        DumpTree().Should().Equal(
            "project (main)",
            "d/",
            "  two (two)",
            "e/ +",
            "  three (three)");
    }

    [Test]
    public void Refresh_should_keep_the_folder_state_and_selection_when_the_common_prefix_changes()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\b\c\one", "one"),
            Worktree(@"C:\repos\project.worktrees\d\two", "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a/b/c").Expand();
        _treeView.SelectedNode = FindFolder("a/b/c");

        // A worktree outside project.worktrees ends the common prefix, so the folders get it in their path.
        RefreshTree(Main, [.. worktrees, Worktree(@"C:\repos\scratch", "scratch")]);

        DumpTree().Should().Equal(
            "project (main)",
            "project.worktrees/ +",
            "  a/b/c/ +",
            "    one (one)",
            "  d/",
            "    two (two)",
            "scratch (scratch)");
        _treeView.SelectedNode.Should().BeSameAs(FindFolder("project.worktrees", "a/b/c"));

        RefreshTree(Main, worktrees);

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/ +",
            "  one (one)",
            "d/",
            "  two (two)");
        _treeView.SelectedNode.Should().BeSameAs(FindFolder("a/b/c"));
    }

    [Test]
    public void Refresh_should_not_expand_another_folder_shown_where_an_expanded_folder_was()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\a\one", "one"),
            Worktree(@"C:\repos\project.worktrees\b\two", "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").Expand();

        // The common prefix ends, so "a" moves into "project.worktrees" and another "a" is shown at the top level.
        RefreshTree(Main, [.. worktrees, Worktree(@"C:\repos\a\three", "three")]);

        DumpTree().Should().Equal(
            "project (main)",
            "project.worktrees/ +",
            "  a/ +",
            "    one (one)",
            "  b/",
            "    two (two)",
            "a/",
            "  three (three)");
    }

    [Test]
    public void Reload_should_keep_a_folder_collapsed_when_it_is_collapsed_while_the_worktrees_load()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one"),
            Worktree(@"C:\repos\project.worktrees\release\two", "two"),
        ];
        using ManualResetEventSlim loading = new();
        using ManualResetEventSlim loaded = new(initialState: true);
        IGitModule module = _tree.UICommands.Module;
        module.IsValidGitWorkingDir().Returns(true);
        module.WorkingDir.Returns(Main);
        module.GetWorktrees().Returns(_ =>
        {
            loading.Set();
            loaded.Wait(TimeSpan.FromSeconds(10));
            return worktrees;
        });
        _tree.Attached();

        // The first load after opening the repository does not restore the folders.
        ThreadHelper.JoinableTaskFactory.Run(() => _tree.GetTestAccessor().ReloadWorktrees().JoinAsync());
        FindFolder("agent").Expand();
        loading.Reset();
        loaded.Reset();

        JoinableTask reload = _tree.GetTestAccessor().ReloadWorktrees();
        loading.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        FindFolder("agent").Collapse();
        loaded.Set();
        ThreadHelper.JoinableTaskFactory.Run(() => reload.JoinAsync());

        DumpTree().Should().Equal(
            "project (main)",
            "agent/",
            "  one (one)",
            "release/",
            "  two (two)");
    }

    [Test]
    public void GetWorktreesToDelete_should_include_subfolders_and_keep_the_current_missing_and_locked_worktrees()
    {
        const string agent = @"C:\repos\project.worktrees\agent";
        FillTree(
            $@"{agent}\current",
            Worktree(Main, "main"),
            Worktree($@"{agent}\one", "one"),
            Worktree($@"{agent}\current", "current"),
            Worktree($@"{agent}\missing", "missing") with { IsDeleted = true },
            Worktree($@"{agent}\locked", "locked") with { IsLocked = true },
            Worktree($@"{agent}\reason", "reason") with { IsLocked = true, LockReason = "on a USB drive" },
            Worktree($@"{agent}\sub\two", "two"),
            Worktree($@"{agent}\sub\three", "three"),
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));

        (IReadOnlyList<string> toDelete, IReadOnlyList<string> kept) = ((WorktreeFolderNode)FindFolder("agent").Tag!).GetWorktreesToDelete();

        toDelete.Should().BeEquivalentTo($@"{agent}\one", $@"{agent}\sub\two", $@"{agent}\sub\three");
        kept.Should().BeEquivalentTo(
            $@"{agent}\current (current worktree)",
            $@"{agent}\missing (missing, use Prune worktrees)",
            $@"{agent}\locked (locked)",
            $@"{agent}\reason (locked: on a USB drive)");
    }

    [Test]
    public void DeleteWorktrees_should_delete_the_worktrees_of_a_folder_with_one_confirmation()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one"),
            Worktree(@"C:\repos\project.worktrees\agent\locked", "locked") with { IsLocked = true },
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));
        WorktreeFolderNode agent = (WorktreeFolderNode)FindFolder("agent").Tag!;

        agent.HasWorktreesToDelete().Should().BeTrue();
        agent.DeleteWorktrees();

        _uiCommandsSource.UICommands.Received(1).WorktreeDeleteAll(
            Arg.Any<IWin32Window?>(),
            Arg.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { @"C:\repos\project.worktrees\agent\one" })),
            Arg.Is<IReadOnlyList<string>>(kept => kept.SequenceEqual(new[] { @"C:\repos\project.worktrees\agent\locked (locked)" })));
    }

    [Test]
    public void DeleteWorktrees_should_do_nothing_when_all_worktrees_of_a_folder_are_kept()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one") with { IsLocked = true },
            Worktree(@"C:\repos\project.worktrees\agent\two", "two") with { IsDeleted = true },
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));
        WorktreeFolderNode agent = (WorktreeFolderNode)FindFolder("agent").Tag!;

        agent.HasWorktreesToDelete().Should().BeFalse();
        agent.DeleteWorktrees();

        _uiCommandsSource.UICommands.DidNotReceiveWithAnyArgs().WorktreeDeleteAll(default, default!, default!);
    }

    [Test]
    public void GetWorktreesToDelete_should_keep_a_worktree_which_contains_a_kept_worktree()
    {
        // Deleting "outer" would delete its directory with the locked "inner" in it, and "around" the locked worktree two levels down.
        const string agent = @"C:\repos\project.worktrees\agent";
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree($@"{agent}\one", "one"),
            Worktree($@"{agent}\outer", "outer"),
            Worktree($@"{agent}\outer\inner", "inner") with { IsLocked = true },
            Worktree($@"{agent}\around", "around"),
            Worktree($@"{agent}\around\middle", "middle"),
            Worktree($@"{agent}\around\middle\locked", "locked") with { IsLocked = true },
            Worktree($@"{agent}\outer-sibling", "sibling"),
            Worktree($@"{agent}\gone", "gone"),
            Worktree($@"{agent}\gone\missing", "missing") with { IsDeleted = true },
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));

        (IReadOnlyList<string> toDelete, IReadOnlyList<string> kept) = ((WorktreeFolderNode)FindFolder("agent").Tag!).GetWorktreesToDelete();

        toDelete.Should().BeEquivalentTo($@"{agent}\one", $@"{agent}\outer-sibling", $@"{agent}\gone");
        kept.Should().BeEquivalentTo(
            $@"{agent}\outer\inner (locked)",
            $@"{agent}\around\middle\locked (locked)",
            $@"{agent}\gone\missing (missing, use Prune worktrees)",
            string.Format(TranslatedStrings.WorktreeKeptContains, $@"{agent}\outer", $@"{agent}\outer\inner"),
            string.Format(TranslatedStrings.WorktreeKeptContains, $@"{agent}\around\middle", $@"{agent}\around\middle\locked"),
            string.Format(TranslatedStrings.WorktreeKeptContains, $@"{agent}\around", $@"{agent}\around\middle\locked"));
    }

    [Test]
    public void GetWorktreesToDelete_should_keep_a_worktree_which_contains_the_current_worktree()
    {
        FillTree(
            @"C:\repos\project.worktrees\agent\outer\current",
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\outer", "outer"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one"),
            Worktree(@"C:\repos\project.worktrees\agent\outer\current", "current"),
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));

        (IReadOnlyList<string> toDelete, IReadOnlyList<string> kept) = ((WorktreeFolderNode)FindFolder("agent").Tag!).GetWorktreesToDelete();

        toDelete.Should().Equal(@"C:\repos\project.worktrees\agent\one");
        kept.Should().BeEquivalentTo(
            @"C:\repos\project.worktrees\agent\outer\current (current worktree)",
            string.Format(TranslatedStrings.WorktreeKeptContains, @"C:\repos\project.worktrees\agent\outer", @"C:\repos\project.worktrees\agent\outer\current"));
    }

    [Test]
    public void HasWorktreesToDelete_should_be_false_when_the_only_candidate_contains_a_kept_worktree()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\outer", "outer"),
            Worktree(@"C:\repos\project.worktrees\agent\outer\inner", "inner") with { IsLocked = true },
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));
        WorktreeFolderNode agent = (WorktreeFolderNode)FindFolder("agent").Tag!;

        agent.HasWorktreesToDelete().Should().BeFalse();
        agent.DeleteWorktrees();

        _uiCommandsSource.UICommands.DidNotReceiveWithAnyArgs().WorktreeDeleteAll(default, default!, default!);
    }

    [Test]
    public void GetWorktreesToDelete_should_show_the_lock_of_a_worktree_which_is_also_missing()
    {
        // E.g. a worktree on an unplugged drive: Prune keeps it while it is locked.
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(@"C:\repos\project.worktrees\agent\one", "one"),
            Worktree(@"C:\repos\project.worktrees\agent\usb", "usb") with { IsDeleted = true, IsLocked = true, LockReason = "on a USB drive" },
            Worktree(@"C:\repos\project.worktrees\agent\locked", "locked") with { IsDeleted = true, IsLocked = true },
            Worktree(@"C:\repos\project.worktrees\release\v1", "v1"));

        (_, IReadOnlyList<string> kept) = ((WorktreeFolderNode)FindFolder("agent").Tag!).GetWorktreesToDelete();

        kept.Should().BeEquivalentTo(
            @"C:\repos\project.worktrees\agent\usb (locked: on a USB drive)",
            @"C:\repos\project.worktrees\agent\locked (locked)");
    }

    private void FillTree(string workingDir, params GitWorktree[] worktrees)
        => _tree.GetTestAccessor().FillTree(worktrees, workingDir);

    private string? SelectedWorktreePath()
        => (_treeView.SelectedNode?.Tag as WorktreeNode)?.Worktree.Path;

    private void RefreshTree(string workingDir, GitWorktree[] worktrees)
        => _tree.GetTestAccessor().FillTree(worktrees, workingDir, firstTime: false);

    private TreeNode FindFolder(params string[] texts)
    {
        TreeNode node = _tree.TreeViewNode;
        foreach (string text in texts)
        {
            node = node.Nodes.Cast<TreeNode>().Single(child => child.Text == text);
        }

        return node;
    }

    private static GitWorktree Worktree(string path, string branch)
        => new(path, GitWorktreeHeadType.Branch, Sha, branch, IsDeleted: false) { IsMain = path == Main };

    private string[] DumpTree()
    {
        List<string> lines = [];
        Dump(_tree.TreeViewNode.Nodes, "");
        return [.. lines];

        void Dump(TreeNodeCollection nodes, string indent)
        {
            foreach (TreeNode node in nodes)
            {
                // A folder is marked with "/", and with " +" when it is expanded.
                lines.Add(node.Tag is BasePathNode
                    ? $"{indent}{node.Text}/{(node.IsExpanded ? " +" : "")}"
                    : $"{indent}{node.Text}");
                Dump(node.Nodes, indent + "  ");
            }
        }
    }

    [Test]
    public void AbbreviateFolder_should_use_the_longest_folder_including_one_defined_by_the_user()
    {
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["USERPROFILE"] = @"C:\Users\me",
            ["WORKTREES"] = @"C:\Users\me\src\worktrees",
        });

        WorktreeTree.TestAccessor.AbbreviateFolder(@"C:\Users\me\src\worktrees\project\one", variables).Should().Be(@"%WORKTREES%\project\one");
        WorktreeTree.TestAccessor.AbbreviateFolder(@"C:\Users\me\other\one", variables).Should().Be(@"%USERPROFILE%\other\one");
        WorktreeTree.TestAccessor.AbbreviateFolder(@"C:\Users\me\src\worktrees-other\one", variables).Should().Be(@"%USERPROFILE%\src\worktrees-other\one");
    }

    [TestCase("")]
    [TestCase("C:")]
    [TestCase(@"C:\")]
    [TestCase(@"\\server\share")]
    [TestCase(@"\tools")]
    [TestCase(@"tools\bin")]
    [TestCase(@"C:\tools;C:\other")]
    public void GetFolderVariables_should_skip_a_value_which_is_not_a_folder_below_a_root(string value)
        => WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable { ["VALUE"] = value }).Should().BeEmpty();

    [Test]
    public void GetFolderVariables_should_keep_one_variable_per_folder_preferring_a_special_folder_then_the_shortest_name()
    {
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["HOME"] = @"C:\Users\me",
            ["USERPROFILE"] = @"C:\Users\me\",
            ["OneDriveConsumer"] = @"C:\Users\me\OneDrive",
            ["OneDrive"] = @"C:\Users\me\OneDrive",
            ["WORK"] = @"D:\work",
            ["WT"] = @"D:\work",
            ["W"] = @"D:\work",
        });

        variables.Select(variable => variable.Name).Should().BeEquivalentTo("USERPROFILE", "ONEDRIVE", "W");
    }

    [Test]
    public void AbbreviateFolder_should_not_use_a_folder_which_differs_only_in_case()
    {
        // The file system may be case-sensitive, so D:\Work and D:\work can be two folders.
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["WORK"] = @"D:\Work",
            ["W"] = @"D:\work",
        });

        variables.Select(variable => variable.Name).Should().BeEquivalentTo("WORK", "W");
        WorktreeTree.TestAccessor.AbbreviateFolder(@"D:\Work\one", variables).Should().Be(@"%WORK%\one");
        WorktreeTree.TestAccessor.AbbreviateFolder(@"D:\WORK\one", variables).Should().Be(@"D:\WORK\one");
    }

    [Test]
    public void GetCommonPrefix_should_return_empty_for_no_paths()
    {
        string result = WorktreeTree.GetCommonPrefix([]);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_return_empty_for_single_path()
    {
        // A single path has nothing to compare against — no common prefix to strip.
        string[] paths = [$"worktrees{Sep}feature-a"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_return_common_prefix_for_sibling_paths()
    {
        string[] paths =
        [
            $"my-repo.worktrees{Sep}feature-a",
            $"my-repo.worktrees{Sep}feature-b",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be($"my-repo.worktrees{Sep}");
    }

    [Test]
    public void GetCommonPrefix_should_return_empty_when_paths_share_no_directory_prefix()
    {
        string[] paths =
        [
            $"folder-a{Sep}feature-a",
            $"folder-b{Sep}feature-b",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_return_partial_prefix_for_mixed_depth()
    {
        string[] paths =
        [
            $"root{Sep}team-a{Sep}feature-1",
            $"root{Sep}team-a{Sep}feature-2",
            $"root{Sep}team-b{Sep}feature-3",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be($"root{Sep}");
    }

    [Test]
    public void GetCommonPrefix_should_handle_nested_common_prefix()
    {
        string[] paths =
        [
            $"root{Sep}sub{Sep}feature-1",
            $"root{Sep}sub{Sep}feature-2",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be($"root{Sep}sub{Sep}");
    }

    [Test]
    public void GetCommonPrefix_should_be_case_sensitive()
    {
        string[] paths =
        [
            $"Worktrees{Sep}feature-a",
            $"worktrees{Sep}feature-b",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_strip_underscore_delimited_prefix()
    {
        string[] paths =
        [
            "gitextensions3_configdata",
            "gitextensions3_dev",
            "gitextensions3_test",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be("gitextensions3_");
    }

    [Test]
    public void GetCommonPrefix_should_strip_hyphen_delimited_prefix()
    {
        string[] paths =
        [
            "my-repo-feature-a",
            "my-repo-feature-b",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be("my-repo-feature-");
    }

    [Test]
    public void GetCommonPrefix_should_strip_dot_delimited_prefix()
    {
        string[] paths =
        [
            "repo.worktrees.alpha",
            "repo.worktrees.beta",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be("repo.worktrees.");
    }

    [Test]
    public void GetCommonPrefix_should_strip_space_delimited_prefix()
    {
        string[] paths =
        [
            "my repo feature-a",
            "my repo feature-b",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be("my repo feature-");
    }

    [Test]
    public void GetCommonPrefix_should_not_split_mid_word()
    {
        string[] paths = ["apricot", "apple"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_return_empty_for_single_path_without_boundary()
    {
        string[] paths = ["worktree"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [Test]
    public void GetCommonPrefix_should_snap_to_directory_separator_over_word_boundary()
    {
        // When paths contain directory separators, the prefix snaps to the last
        // directory separator even when word boundaries exist beyond it.
        string[] paths =
        [
            $"shared{Sep}gitextensions3_configdata",
            $"shared{Sep}gitextensions3_dev",
        ];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().Be($"shared{Sep}");
    }
}
