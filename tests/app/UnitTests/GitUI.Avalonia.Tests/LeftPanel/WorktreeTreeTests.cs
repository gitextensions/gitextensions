using System.Collections;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.Compat;
using GitUI.LeftPanel;
using GitUI.Properties;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using TreeNode = Avalonia.Controls.TreeViewItem;

namespace GitExtensionsTests.LeftPanel;

[NonParallelizable]
public sealed class WorktreeTreeTests
{
    private const string Sha = "1111111111111111111111111111111111111111";
    private static readonly string Main = NativePath(@"C:\repos\project");

    private static readonly char Sep = Path.DirectorySeparatorChar;

    private AppSettingsTestScope _settings = null!;
    private JoinableTaskContext? _previousContext;
    private JoinableTaskContext _context = null!;
    private RepoObjectsTree _owner = null!;
    private TreeView _treeView = null!;
    private WorktreeTree _tree = null!;

    [SetUp]
    public void Setup()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        _previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        _context = new JoinableTaskContext(Thread.CurrentThread, SynchronizationContext.Current);
        ThreadHelper.JoinableTaskContext = _context;
        _settings = new AppSettingsTestScope();
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;

        _owner = RepoObjectsTreeTestExtensions.Create();
        RepoObjectsTree.TestAccessor accessor = _owner.GetTestAccessor();
        _treeView = accessor.TreeView;
        _tree = accessor.WorktreeTree;
    }

    [TearDown]
    public void TearDown()
    {
        ((IDisposable)_owner).Dispose();
        _settings.Dispose();
        ThreadHelper.JoinableTaskContext = _previousContext!;
        _context.Dispose();
    }

    [AvaloniaTest]
    public void FillTree_should_keep_flat_siblings_flat()
    {
        FillTree(Main, Worktree(Main, "main"), Worktree(NativePath(@"C:\repos\project_dev"), "dev"), Worktree(NativePath(@"C:\repos\project_test"), "test"));

        DumpTree().Should().Equal(
            "project (main)",
            "dev (dev)",
            "test (test)");
        IImage worktreeImage = NativeTreeImageListImage.Create(Images.WorkTree);
        _tree.TreeViewNode.Items.Cast<TreeNode>().Select(NodeImage).Should().OnlyContain(image => ReferenceEquals(image, worktreeImage));
    }

    [AvaloniaTest]
    public void FillTree_should_group_worktrees_into_folders_by_path()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\task-1"), "agent/task-1"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\task-2"), "agent/task-2"),
            Worktree(NativePath(@"C:\repos\project.worktrees\plain"), "plain"),
            Worktree(NativePath(@"C:\repos\project.worktrees\release\v1"), "release/v1"));

        DumpTree().Should().Equal(
            "project (main)",
            "agent/",
            "  task-1 (agent/task-1)",
            "  task-2 (agent/task-2)",
            "plain (plain)",
            "release/",
            "  v1 (release/v1)");

        TreeNode agent = (TreeNode)_tree.TreeViewNode.Items[1]!;
        NodeImage(agent).Should().BeSameAs(NativeTreeImageListImage.Create(Images.BranchFolder));
        NodeImage((TreeNode)agent.Items[0]!).Should().BeSameAs(NativeTreeImageListImage.Create(Images.WorkTree));
        ((TreeNode)agent.Items[0]!).Tag.Should().BeOfType<WorktreeNode>();
    }

    [AvaloniaTest]
    public void FillTree_should_compact_single_child_folder_chains()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\d\two"), "two"));

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/",
            "  one (one)",
            "d/",
            "  two (two)");
    }

    [AvaloniaTest]
    public void FillTree_should_not_compact_a_folder_which_also_holds_a_worktree()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\x\y"), "y"),
            Worktree(NativePath(@"C:\repos\project.worktrees\x\y\z\w"), "w"),
            Worktree(NativePath(@"C:\repos\project.worktrees\other"), "other"));

        DumpTree().Should().Equal(
            "project (main)",
            "x/",
            "  y (y)",
            "  y/z/",
            "    w (w)",
            "other (other)");
    }

    [AvaloniaTest]
    public void FillTree_should_keep_folders_that_differ_only_in_case_apart()
    {
        // The paths are shown as git lists them, since the file system may be case-sensitive.
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\Team\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\team\two"), "two"),
            Worktree(NativePath(@"C:\repos\project.worktrees\other\three"), "three"));

        DumpTree().Should().Equal(
            "project (main)",
            "Team/",
            "  one (one)",
            "team/",
            "  two (two)",
            "other/",
            "  three (three)");
    }

    [AvaloniaTest]
    public void FillTree_should_keep_the_main_worktree_first_and_at_the_top_level()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project\.worktrees\a\one"), "one"),
            Worktree(NativePath(@"C:\repos\project\.worktrees\b\two"), "two"));

        DumpTree().Should().Equal(
            "project (main)",
            "a/",
            "  one (one)",
            "b/",
            "  two (two)");
        ((TreeNode)_tree.TreeViewNode.Items[0]!).Tag.Should().BeOfType<WorktreeNode>().Which.Worktree.IsMain.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FillTree_should_show_worktrees_outside_the_common_root_with_their_full_path_at_the_top_level()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\team\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\team\two"), "two"),
            Worktree(NativePath(@"C:\elsewhere\nested\three"), "three"),
            Worktree(NativePath(@"D:\other-drive\four"), "four"));

        DumpTree().Should().Equal(
            "project (main)",
            "project.worktrees/team/",
            "  one (one)",
            "  two (two)",
            NativePath(@"C:\elsewhere\nested\three (three)"),
            NativePath(@"D:\other-drive\four (four)"));
    }

    [AvaloniaTest]
    public void FillTree_should_keep_a_single_linked_worktree_outside_the_parent_folder_at_the_top_level()
    {
        // With one linked worktree there is no common prefix to strip, so its relative path starts with "..".
        FillTree(Main, Worktree(Main, "main"), Worktree(NativePath(@"C:\worktrees\project\one"), "one"));

        DumpTree().Should().Equal(
            "project (main)",
            NativePath(@"C:\worktrees\project\one (one)"));
    }

    [AvaloniaTest]
    public void FillTree_should_keep_the_full_path_of_worktrees_outside_the_parent_folder_which_share_a_prefix()
    {
        // Their relative paths share "..\worktrees\project\", which must not be stripped like a common prefix inside the parent folder.
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\worktrees\project\a"), "a"),
            Worktree(NativePath(@"C:\worktrees\project\b"), "b"));

        DumpTree().Should().Equal(
            "project (main)",
            NativePath(@"C:\worktrees\project\a (a)"),
            NativePath(@"C:\worktrees\project\b (b)"));
    }

    [AvaloniaTest]
    public void FillTree_should_keep_the_full_path_of_worktrees_on_another_drive_which_share_a_prefix()
    {
        // Their relative paths are rooted and share "D:\worktrees\".
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"D:\worktrees\a"), "a"),
            Worktree(NativePath(@"D:\worktrees\b"), "b"));

        DumpTree().Should().Equal(
            "project (main)",
            NativePath(@"D:\worktrees\a (a)"),
            NativePath(@"D:\worktrees\b (b)"));
    }

    [AvaloniaTest]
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
    [TestCase("HOME")]
    public void FillTree_should_abbreviate_a_full_path_in_a_special_folder(string variable)
        => WithFolderVariable(variable, folder =>
        {
            string path = Path.Combine(folder, "tool", "session", "one");
            FillTree(Main, Worktree(Main, "main"), Worktree(path, "one"));

            DumpTree().Should().Equal(
                "project (main)",
                $"%{variable}%{Sep}tool{Sep}session{Sep}one (one)");
        });

    [AvaloniaTest]
    public void FillTree_should_not_abbreviate_a_folder_which_only_starts_like_a_special_folder()
        => WithFolderVariable("USERPROFILE", folder =>
        {
            string path = Path.Combine(folder + "-other", "one");
            FillTree(Main, Worktree(Main, "main"), Worktree(path, "one"));

            DumpTree().Should().Equal(
                "project (main)",
                $"{path} (one)");
        });

    [AvaloniaTest]
    public void FillTree_should_show_the_current_worktree_in_bold_and_expand_its_folders()
    {
        string current = NativePath(@"C:\repos\project.worktrees\agent\task-2");
        FillTree(
            current,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\task-1"), "agent/task-1"),
            Worktree(current, "agent/task-2"),
            Worktree(NativePath(@"C:\repos\project.worktrees\release\v1"), "release/v1"));

        TreeNode agent = (TreeNode)_tree.TreeViewNode.Items[1]!;
        TreeNode release = (TreeNode)_tree.TreeViewNode.Items[2]!;

        _tree.TreeViewNode.IsExpanded.Should().BeTrue();
        agent.IsExpanded.Should().BeTrue();
        release.IsExpanded.Should().BeFalse();
        ((TreeNode)agent.Items[1]!).Tag.Should().BeOfType<WorktreeNode>().Which.IsCurrent.Should().BeTrue();
        NodeFont((TreeNode)agent.Items[1]!).Should().Be(FontWeight.Bold);
        NodeFont((TreeNode)agent.Items[0]!).Should().Be(FontWeight.Normal);
        NodeFont(agent).Should().Be(FontWeight.Normal);
    }

    [AvaloniaTest]
    public void FillTree_should_give_folders_their_directory()
    {
        FillTree(
            Main,
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\two"), "two"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\three"), "three"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\four"), "four"));

        ((WorktreeFolderNode)FindFolder("agent").Tag!).Directory.Should().Be(NativePath(@"C:\repos\project.worktrees\agent"));
        ((WorktreeFolderNode)FindFolder("a/b/c").Tag!).Directory.Should().Be(NativePath(@"C:\repos\project.worktrees\a\b\c"));
    }

    [AvaloniaTest]
    public void Refresh_should_split_a_compacted_folder_when_a_worktree_is_created_beside_it()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\d\two"), "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a/b/c").IsExpanded = true;
        _treeView.SelectedItem = FindFolder("a/b/c").Items[0];

        RefreshTree(Main, [.. worktrees, Worktree(NativePath(@"C:\repos\project.worktrees\a\x\three"), "three")]);

        SelectedWorktreePath().Should().Be(NativePath(@"C:\repos\project.worktrees\a\b\c\one"));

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

    [AvaloniaTest]
    public void Refresh_should_compact_a_folder_again_when_a_worktree_is_deleted()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\x\three"), "three"),
            Worktree(NativePath(@"C:\repos\project.worktrees\d\two"), "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").IsExpanded = true;
        FindFolder("a", "b/c").IsExpanded = true;
        _treeView.SelectedItem = FindFolder("a", "b/c").Items[0];

        RefreshTree(Main, [.. worktrees.Where(worktree => worktree.Branch != "three")]);

        SelectedWorktreePath().Should().Be(NativePath(@"C:\repos\project.worktrees\a\b\c\one"));

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/ +",
            "  one (one)",
            "d/",
            "  two (two)");
    }

    [AvaloniaTest]
    public void Refresh_should_remove_a_folder_when_its_last_worktree_is_deleted()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\d\two"), "two"),
            Worktree(NativePath(@"C:\repos\project.worktrees\e\three"), "three"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").IsExpanded = true;
        FindFolder("e").IsExpanded = true;

        RefreshTree(Main, [.. worktrees.Where(worktree => worktree.Branch != "one")]);

        DumpTree().Should().Equal(
            "project (main)",
            "d/",
            "  two (two)",
            "e/ +",
            "  three (three)");
    }

    [AvaloniaTest]
    public void Refresh_should_keep_the_folder_state_and_selection_when_the_common_prefix_changes()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\b\c\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\d\two"), "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a/b/c").IsExpanded = true;
        _treeView.SelectedItem = FindFolder("a/b/c");

        // A worktree outside project.worktrees ends the common prefix, so the folders get it in their path.
        RefreshTree(Main, [.. worktrees, Worktree(NativePath(@"C:\repos\scratch"), "scratch")]);

        DumpTree().Should().Equal(
            "project (main)",
            "project.worktrees/ +",
            "  a/b/c/ +",
            "    one (one)",
            "  d/",
            "    two (two)",
            "scratch (scratch)");
        _treeView.SelectedItem.Should().BeSameAs(FindFolder("project.worktrees", "a/b/c"));

        RefreshTree(Main, worktrees);

        DumpTree().Should().Equal(
            "project (main)",
            "a/b/c/ +",
            "  one (one)",
            "d/",
            "  two (two)");
        _treeView.SelectedItem.Should().BeSameAs(FindFolder("a/b/c"));
    }

    [AvaloniaTest]
    public void Refresh_should_not_expand_another_folder_shown_where_an_expanded_folder_was()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\a\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\b\two"), "two"),
        ];
        FillTree(Main, worktrees);
        FindFolder("a").IsExpanded = true;

        // The common prefix ends, so "a" moves into "project.worktrees" and another "a" is shown at the top level.
        RefreshTree(Main, [.. worktrees, Worktree(NativePath(@"C:\repos\a\three"), "three")]);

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

    [AvaloniaTest]
    public async Task Reload_should_keep_a_folder_collapsed_when_it_is_collapsed_while_the_worktrees_load()
    {
        GitWorktree[] worktrees =
        [
            Worktree(Main, "main"),
            Worktree(NativePath(@"C:\repos\project.worktrees\agent\one"), "one"),
            Worktree(NativePath(@"C:\repos\project.worktrees\release\two"), "two"),
        ];
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        TaskCompletionSource loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim loaded = new(initialState: true);
        IGitModule module = _tree.UICommands.Module;
        module.IsValidGitWorkingDir().Returns(true);
        module.WorkingDir.Returns(Main);
        module.GetWorktrees().Returns(_ =>
        {
            loading.TrySetResult();
            loaded.Wait(timeout);
            return worktrees;
        });
        _tree.Attached();

        // The first load after opening the repository does not restore the folders.
        await _tree.GetTestAccessor().ReloadWorktrees().JoinAsync().WaitAsync(timeout);
        FindFolder("agent").IsExpanded = true;
        loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        loaded.Reset();

        JoinableTask reload = _tree.GetTestAccessor().ReloadWorktrees();
        try
        {
            await loading.Task.WaitAsync(timeout);
            FindFolder("agent").IsExpanded = false;
        }
        finally
        {
            loaded.Set();
        }

        await reload.JoinAsync().WaitAsync(timeout);

        DumpTree().Should().Equal(
            "project (main)",
            "agent/",
            "  one (one)",
            "release/",
            "  two (two)");
    }

    private static IImage NodeImage(TreeNode node)
        => NativeTreeImageListImage.Create(((StackPanel)node.Header!).Children.OfType<Image>().Single().Source!);

    private static FontWeight NodeFont(TreeNode node)
        => ((StackPanel)node.Header!).Children.OfType<TextBlock>().Single().FontWeight;

    private static string NativePath(string windowsPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return windowsPath;
        }

        if (windowsPath.StartsWith("C:", StringComparison.Ordinal))
        {
            return windowsPath[2..].Replace('\\', '/');
        }

        return windowsPath.Replace("D:", "/other-volume", StringComparison.Ordinal).Replace('\\', '/');
    }

    private static void WithFolderVariable(string variable, Action<string> test)
    {
        string? previousFolder = Environment.GetEnvironmentVariable(variable);
        string folder = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, $"ge-worktree-variable-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable(variable, folder);
        try
        {
            test(folder);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousFolder);
        }
    }

    private void FillTree(string workingDir, params GitWorktree[] worktrees)
        => _tree.GetTestAccessor().FillTree(worktrees, workingDir);

    private string? SelectedWorktreePath()
        => ((_treeView.SelectedItem as TreeNode)?.Tag as WorktreeNode)?.Worktree.Path;

    private void RefreshTree(string workingDir, GitWorktree[] worktrees)
        => _tree.GetTestAccessor().FillTree(worktrees, workingDir, firstTime: false);

    private TreeNode FindFolder(params string[] texts)
    {
        TreeNode node = _tree.TreeViewNode;
        foreach (string text in texts)
        {
            node = node.Items.Cast<TreeNode>().Single(child => child.GetText() == text);
        }

        return node;
    }

    private static GitWorktree Worktree(string path, string branch)
        => new(path, GitWorktreeHeadType.Branch, Sha, branch, IsDeleted: false) { IsMain = path == Main };

    private string[] DumpTree()
    {
        List<string> lines = [];
        Dump(_tree.TreeViewNode.Items.OfType<TreeNode>(), "");
        return [.. lines];

        void Dump(IEnumerable<TreeNode> nodes, string indent)
        {
            foreach (TreeNode node in nodes)
            {
                // A folder is marked with "/", and with " +" when it is expanded.
                lines.Add(node.Tag is BasePathNode
                    ? $"{indent}{node.GetText()}/{(node.IsExpanded ? " +" : "")}"
                    : $"{indent}{node.GetText()}");
                Dump(node.Items.OfType<TreeNode>(), indent + "  ");
            }
        }
    }

    [AvaloniaTest]
    public void AbbreviateFolder_should_use_the_longest_folder_including_one_defined_by_the_user()
    {
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["USERPROFILE"] = NativePath(@"C:\Users\me"),
            ["WORKTREES"] = NativePath(@"C:\Users\me\src\worktrees"),
        });

        WorktreeTree.TestAccessor.AbbreviateFolder(NativePath(@"C:\Users\me\src\worktrees\project\one"), variables).Should().Be(NativePath(@"%WORKTREES%\project\one"));
        WorktreeTree.TestAccessor.AbbreviateFolder(NativePath(@"C:\Users\me\other\one"), variables).Should().Be(NativePath(@"%USERPROFILE%\other\one"));
        WorktreeTree.TestAccessor.AbbreviateFolder(NativePath(@"C:\Users\me\src\worktrees-other\one"), variables).Should().Be(NativePath(@"%USERPROFILE%\src\worktrees-other\one"));
    }

    [AvaloniaTest]
    [TestCase("")]
    [TestCase("C:")]
    [TestCase(@"C:\")]
    [TestCase(@"\\server\share")]
    [TestCase(@"\tools")]
    [TestCase(@"tools\bin")]
    [TestCase(@"C:\tools;C:\other")]
    public void GetFolderVariables_should_skip_a_value_which_is_not_a_folder_below_a_root(string value)
    {
        if (!OperatingSystem.IsWindows())
        {
            value = value switch
            {
                @"C:\" or @"\\server\share" => "/",
                @"C:\tools;C:\other" => "/tools:/other",
                _ => value,
            };
        }

        WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable { ["VALUE"] = value }).Should().BeEmpty();
    }

    [AvaloniaTest]
    public void GetFolderVariables_should_keep_one_variable_per_folder_preferring_a_special_folder_then_the_shortest_name()
    {
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["HOME"] = NativePath(@"C:\Users\me"),
            ["USERPROFILE"] = NativePath(@"C:\Users\me\"),
            ["OneDriveConsumer"] = NativePath(@"C:\Users\me\OneDrive"),
            ["OneDrive"] = NativePath(@"C:\Users\me\OneDrive"),
            ["WORK"] = NativePath(@"D:\work"),
            ["WT"] = NativePath(@"D:\work"),
            ["W"] = NativePath(@"D:\work"),
        });

        variables.Select(variable => variable.Name).Should().BeEquivalentTo("USERPROFILE", "ONEDRIVE", "W");
    }

    [AvaloniaTest]
    public void AbbreviateFolder_should_not_use_a_folder_which_differs_only_in_case()
    {
        // The file system may be case-sensitive, so D:\Work and D:\work can be two folders.
        IReadOnlyList<(string Name, string Folder)> variables = WorktreeTree.TestAccessor.GetFolderVariables(new Hashtable
        {
            ["WORK"] = NativePath(@"D:\Work"),
            ["W"] = NativePath(@"D:\work"),
        });

        variables.Select(variable => variable.Name).Should().BeEquivalentTo("WORK", "W");
        WorktreeTree.TestAccessor.AbbreviateFolder(NativePath(@"D:\Work\one"), variables).Should().Be(NativePath(@"%WORK%\one"));
        WorktreeTree.TestAccessor.AbbreviateFolder(NativePath(@"D:\WORK\one"), variables).Should().Be(NativePath(@"D:\WORK\one"));
    }

    [AvaloniaTest]
    public void GetCommonPrefix_should_return_empty_for_no_paths()
    {
        string result = WorktreeTree.GetCommonPrefix([]);

        result.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void GetCommonPrefix_should_return_empty_for_single_path()
    {
        // A single path has nothing to compare against — no common prefix to strip.
        string[] paths = [$"worktrees{Sep}feature-a"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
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

    [AvaloniaTest]
    public void GetCommonPrefix_should_not_split_mid_word()
    {
        string[] paths = ["apricot", "apple"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void GetCommonPrefix_should_return_empty_for_single_path_without_boundary()
    {
        string[] paths = ["worktree"];

        string result = WorktreeTree.GetCommonPrefix(paths);

        result.Should().BeEmpty();
    }

    [AvaloniaTest]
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
