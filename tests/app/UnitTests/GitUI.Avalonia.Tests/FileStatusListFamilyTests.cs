using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensionsTests;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Hotkey;
using GitUI.Properties;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Avalonia.Tests;

public sealed class FileStatusListFamilyTests
{
    [Test]
    public void StatusSorter_should_compare_path_segments_before_extensions()
    {
        FileStatusList.StatusSorter.TestAccessor.Compare("dir/sub/file", "dir.ext/file").Should().Be(-1);
        FileStatusList.StatusSorter.TestAccessor.Compare("dir.ext/file", "dir/sub/file").Should().Be(1);
    }

    [TestCase("", "", "")]
    [TestCase("a", "a", "a")]
    [TestCase("a", "b", "")]
    [TestCase("a", "a/b/c", "a")]
    [TestCase("a/b", "a/bc", "a")]
    [TestCase("a/b/cc", "a/b/cc/de", "a/b/cc")]
    public void StatusSorter_should_find_only_complete_common_path_segments(string left, string right, string expected)
    {
        FileStatusList.StatusSorter.TestAccessor.GetCommonPath(left, right).Should().Be(expected);
        FileStatusList.StatusSorter.TestAccessor.GetCommonPath(right, left).Should().Be(expected);
    }

    [Test]
    public void StatusSorter_should_build_folder_nodes_and_optionally_merge_single_files()
    {
        GitItemStatus[] statuses = [new("one/a.txt"), new("one/two/b.txt"), new("root.txt")];
        FileStatusList.StatusSorter sorter = new();

        FileStatusList.StatusNode root = sorter.CreateTreeSortedByPath(
            statuses,
            flat: false,
            mergeSingleItemsWithFolder: false,
            status => new FileStatusList.StatusNode(status.Name) { Tag = status });

        root.Nodes.Should().HaveCount(2);
        root.Nodes[0].Tag.Should().BeOfType<RelativePath>();
        root.Nodes.SelectMany(Flatten).Select(node => node.Tag).OfType<GitItemStatus>()
            .Should().BeEquivalentTo(statuses);

        static IEnumerable<FileStatusList.StatusNode> Flatten(FileStatusList.StatusNode node)
        {
            yield return node;
            foreach (FileStatusList.StatusNode child in node.Nodes.SelectMany(Flatten))
            {
                yield return child;
            }
        }
    }

    [Test]
    public void PathFormatter_should_preserve_filename_priority_while_truncating_old_name()
    {
        TruncatePathMethod original = AppSettings.TruncatePathMethod;
        try
        {
            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.TrimStart;
            const string name = "file.ext";
            const string oldName = "very-long-old-name.ext";
            for (int step = 0; step <= oldName.Length; step++)
            {
                PathFormatter.TestAccessor.FormatString(name, oldName, step).text.Should().Be(name);
            }

            PathFormatter.TestAccessor.FormatString(name, oldName, oldName.Length + 1).text.Should().NotBe(name);
        }
        finally
        {
            AppSettings.TruncatePathMethod.Value = original;
        }
    }

    [TestCase(4, "...")]
    [TestCase(5, ".../")]
    [TestCase(14, ".../filena...")]
    [TestCase(18, "a.../filename.ext")]
    [TestCase(24, "alpha/b.../filename.ext")]
    public void PathFormatter_should_compact_the_directory_before_the_filename(int capacity, string expected)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.Compact;
        const string path = "alpha/beta/gamma/filename.ext";
        (string? prefix, string? name, string? suffix) = PathFormatter.TestAccessor.FormatString(path, oldName: null, path.Length - capacity);
        (prefix + name + suffix).Should().Be(expected);
    }

    [TestCase("path/name.ext", null, "name.ext", null)]
    [TestCase("path/name.ext", "old/old.ext", "name.ext", " (old.ext)")]
    public void PathFormatter_should_support_filename_only_mode(string name, string? oldName, string expectedText, string? expectedSuffix)
    {
        PathFormatter.FormatTextForFileNameOnly(name, oldName).Should().Be((expectedText, expectedSuffix));
    }

    [AvaloniaTest]
    public void MeasureString_should_include_literal_mnemonics_and_trailing_spaces_in_git_paths()
    {
        PathFormatter formatter = new(new Typeface(FontFamily.Default), 12);
        double plain = formatter.MeasureString("path/file").Width;
        double withAmpersand = formatter.MeasureString("path/&file").Width;

        withAmpersand.Should().BeGreaterThan(plain);
        formatter.MeasureString("path/", "&file ", null).Width.Should().BeGreaterThan(withAmpersand);
    }

    [AvaloniaTest]
    public void SortDiffListContextMenuItem_should_requery_and_write_all_six_sort_modes()
    {
        IDiffListSortService service = Substitute.For<IDiffListSortService>();
        service.DiffListSorting.Returns(DiffListSortType.FilePath);
        SortDiffListContextMenuItem menu = new(service);
        SortDiffListContextMenuItem.TestAccessor accessor = menu.GetTestAccessor();
        MenuItem[] items = [.. menu.Items.OfType<MenuItem>()];

        items.Should().HaveCount(6);
        items.Single(item => Equals(item.Tag, DiffListSortType.FilePath)).IsChecked.Should().BeTrue();

        service.DiffListSorting.Returns(DiffListSortType.FileStatusFlat);
        accessor.RaiseDropDownOpening();
        items.Single(item => Equals(item.Tag, DiffListSortType.FileStatusFlat)).IsChecked.Should().BeTrue();
    }

    [Test]
    public void ContextMenuController_should_gate_local_diff_variants()
    {
        FileStatusListContextMenuController controller = new();
        GitRevision revision = new(ObjectId.Random());

        controller.ShouldShowMenuFirstToSelected(new ContextMenuDiffToolInfo()).Should().BeFalse();
        controller.ShouldShowMenuFirstToLocal(new ContextMenuDiffToolInfo(selectedRevision: revision, localExists: false)).Should().BeFalse();
        controller.ShouldShowMenuSelectedToLocal(new ContextMenuDiffToolInfo(selectedRevision: revision, allAreDeleted: true)).Should().BeFalse();
        controller.ShouldShowMenuSelectedToLocal(new ContextMenuDiffToolInfo(selectedRevision: revision)).Should().BeTrue();
    }

    [Test]
    public void RememberController_should_emit_commitish_for_revision_and_worktree()
    {
        RememberFileContextMenuController controller = new();
        ObjectId id = ObjectId.Random();
        FileStatusItem revisionItem = new(new GitRevision(id), new GitRevision(id), new GitItemStatus("new.txt") { OldName = "old.txt" });
        FileStatusItem worktreeItem = new(new GitRevision(id), new GitRevision(ObjectId.WorkTreeId), new GitItemStatus("work.txt"));

        controller.GetGitCommit(null, revisionItem, isSecondRevision: false).Should().Be($"{id}:old.txt");
        controller.GetGitCommit(null, worktreeItem, isSecondRevision: true).Should().Be("work.txt");
    }

    [Test]
    public void RevisionDiff_hotkeys_should_preserve_all_upstream_commands_and_defaults()
    {
        string? serializedHotkeys = AppSettings.SerializedHotkeys;
        AppSettings.SerializedHotkeys.Value = string.Empty;
        try
        {
            IHotkeySettingsLoader loader = GitExtensionsTests.HotkeySettingsTestSupport.CreateManagerWithoutUserScripts();

            IReadOnlyList<HotkeyCommand> hotkeys = loader.LoadHotkeys(RevisionDiffControl.HotkeySettingsName);

            hotkeys.Should().HaveCount(Enum.GetValues<RevisionDiffControl.Command>().Length);
            hotkeys.Should().ContainSingle(command =>
                command.CommandCode == (int)RevisionDiffControl.Command.DeleteSelectedFiles
                && command.KeyData == WinFormsShims.Keys.Delete);
            hotkeys.Should().ContainSingle(command =>
                command.CommandCode == (int)RevisionDiffControl.Command.OpenWorkingDirectoryFileWith
                && command.KeyData == (WinFormsShims.Keys.Shift | WinFormsShims.Keys.Control | WinFormsShims.Keys.F4));
        }
        finally
        {
            AppSettings.SerializedHotkeys.Value = serializedHotkeys!;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_reload_context_menu_gestures_for_the_active_tab()
    {
        IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
        loader.LoadHotkeys(RevisionDiffControl.HotkeySettingsName).Returns(
        [
            Shortcut(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab, WinFormsShims.Keys.F8),
            Shortcut(RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_FileTreeTab, WinFormsShims.Keys.F9),
            Shortcut(RevisionDiffControl.Command.OpenInVisualStudio, WinFormsShims.Keys.F10),
            Shortcut(RevisionDiffControl.Command.AddFileToGitIgnore, WinFormsShims.Keys.F11),
        ]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(loader);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { UICommandsSource = source };
        MenuItem grep = control.FindControl<MenuItem>("tsmiOpenFindInCommitFilesGitGrepDialog")!;
        MenuItem save = control.FindControl<MenuItem>("tsmiSaveAs")!;

        control.ReloadHotkeys();
        grep.InputGesture.Should().Be(new KeyGesture(Key.F8));
        save.InputGesture.Should().Be(new KeyGesture(Key.S, KeyModifiers.Control));
        control.FindControl<MenuItem>("tsmiOpenInVisualStudio")!.InputGesture.Should().Be(new KeyGesture(Key.F10));
        control.FindControl<MenuItem>("tsmiAddFileToGitIgnore")!.InputGesture.Should().Be(new KeyGesture(Key.F11));

        control.SetDiffs([], isFileTreeMode: true);
        control.ReloadHotkeys();
        grep.InputGesture.Should().Be(new KeyGesture(Key.F9));

        loader.LoadHotkeys(RevisionDiffControl.HotkeySettingsName).Returns(Array.Empty<HotkeyCommand>());
        control.ReloadHotkeys();
        grep.InputGesture.Should().BeNull();
        save.InputGesture.Should().Be(new KeyGesture(Key.S, KeyModifiers.Control));

        static HotkeyCommand Shortcut(RevisionDiffControl.Command command, WinFormsShims.Keys key)
            => new((int)command, command.ToString()) { KeyData = key };
    }

    [AvaloniaTest]
    public void FileStatusList_should_expose_original_toolbar_and_full_context_menu_shape()
    {
        FileStatusList control = new();
        control.TranslateItems(Substitute.For<ITranslation>());

        control.FindControl<StackPanel>("Toolbar")!.Children.Should().NotBeEmpty();
        control.FindControl<MenuItem>("tsmiUpdateSubmodule").Should().NotBeNull();
        control.FindControl<MenuItem>("tsmiResetFileTo").Should().NotBeNull();
        control.FindControl<MenuItem>("tsmiOpenWithDifftool").Should().NotBeNull();
        control.FindControl<MenuItem>("tsmiSaveAs").Should().NotBeNull();
        control.FindControl<MenuItem>("tsmiSkipWorktree").Should().NotBeNull();
        control.FindControl<MenuItem>("tsmiStopTracking").Should().NotBeNull();
        ToolTip.GetTip(control.FindControl<Control>("btnSettings")!).Should().Be("Settings");
        AssertFilterButton("btnUnequalChange", "#FFFF0000");
        AssertFilterButton("btnOnlyB", "#FFBD7CFF");
        AssertFilterButton("btnOnlyA", "#FFA8A800");
        AssertFilterButton("btnSameChange", "#FF00A800");

        return;

        void AssertFilterButton(string name, string color)
        {
            ToggleButton button = control.FindControl<ToggleButton>(name)!;
            button.Width.Should().Be(23);
            button.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(color));
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_collapse_the_filter_row_only_for_the_empty_state()
    {
        FileStatusList control = new();
        TextBlock noFiles = control.FindControl<TextBlock>("NoFiles")!;

        control.ClearDiffs();

        noFiles.IsVisible.Should().BeTrue();
        Control filterRow = (Control)control.FindControl<ComboBox>("cboFilterComboBox")!.Parent!;
        filterRow.IsVisible.Should().BeFalse();
        ListBox files = control.FindControl<ListBox>("lstFiles")!;
        files.IsVisible.Should().BeTrue("the WinForms list remains visible in the empty state");
        noFiles.ZIndex.Should().BeGreaterThan(files.ZIndex, "the empty-state label paints above the list surface");
        control.FindControl<Button>("btnRefresh")!.IsEnabled.Should().BeFalse();
        control.FindControl<MenuItem>("tsmiShowSkipWorktreeFiles")!.IsEnabled.Should().BeFalse();
        control.FindControl<MenuItem>("tsmiShowUntrackedFiles")!.IsEnabled.Should().BeFalse();

        GitItemStatus worktree = new("tracked.txt")
        {
            IsChanged = true,
            IsTracked = true,
            Staged = StagedStatus.WorkTree,
        };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [worktree]);

        noFiles.IsVisible.Should().BeFalse();
        filterRow.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FileStatusList_context_menu_should_restore_dynamic_entries_state_and_action_routes()
    {
        FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        ContextMenu menu = control.FindControl<ContextMenu>("ItemContextMenu")!;
        MenuItem resetToParent = control.FindControl<MenuItem>("tsmiResetFileToParent")!;
        ListBox fileList = control.FindControl<ListBox>("lstFiles")!;
        GitItemStatus worktree = new("tracked.txt")
        {
            IsChanged = true,
            IsTracked = true,
            Staged = StagedStatus.WorkTree,
        };

        int stageCalls = 0;
        int filterCalls = 0;
        int showInTreeCalls = 0;
        control.BindContextMenu(
            blame: null,
            cherryPickChanges: () => Assert.Fail("A working-tree item cannot be cherry-picked."),
            filterFileInGrid: () => filterCalls++,
            refreshParent: () => { },
            openInFileTreeTab_AsBlame: _ => showInTreeCalls++,
            getCurrentRevision: null,
            getLineNumber: () => 0,
            getSelectedText: null,
            getSupportLinePatching: () => true);
        control.BindContextMenu(() => { }, canAutoRefresh: true, () => stageCalls++, unstage: null);

        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            window.Show();
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [worktree]);
            fileList.SelectedIndex = 0;

            OpenAlreadySelectedRow();
            control.FindControl<MenuItem>("tsmiStageFile")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiUnstageFile")!.IsVisible.Should().BeFalse();
            control.FindControl<MenuItem>("tsmiResetChunkOfFile")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiInteractiveAdd")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiResetFileTo")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiResetFileToSelected")!.IsVisible.Should().BeFalse();
            resetToParent.IsVisible.Should().BeTrue();
            resetToParent.Header.Should().Be("First: A Commit index");
            control.FindControl<MenuItem>("tsmiAddFileToGitIgnore")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiAddFileToGitInfoExclude")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiSkipWorktree")!.IsVisible.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiStopTracking")!.IsVisible.Should().BeTrue();
            MenuItem submoduleMenuItem = menu.Items.OfType<MenuItem>().Single(item => item.Name == "openSubmoduleMenuItem");
            submoduleMenuItem.IsVisible.Should().BeFalse();
            menu.Items.OfType<SortDiffListContextMenuItem>().Single().IsVisible.Should().BeTrue();
            menu.Items.OfType<SortDiffListContextMenuItem>().Should().ContainSingle();

            OpenAlreadySelectedRow();
            menu.Items.OfType<SortDiffListContextMenuItem>().Should().ContainSingle();

            menu.Close();
            control.ExecuteCommand(RevisionDiffControl.Command.StageSelectedFile).Should().BeTrue();
            control.ExecuteCommand(RevisionDiffControl.Command.FilterFileInGrid).Should().BeTrue();
            control.ExecuteCommand(RevisionDiffControl.Command.ShowFileTree).Should().BeTrue();
            stageCalls.Should().Be(1);
            filterCalls.Should().Be(1);
            showInTreeCalls.Should().Be(1);
            control.FindControl<ToggleButton>("btnByPath")!.Focus().Should().BeTrue();
            control.ExecuteCommand(RevisionDiffControl.Command.AddFileToGitIgnore).Should().BeFalse("the original route requires list focus");
            control.ExecuteCommand(RevisionDiffControl.Command.ResetSelectedFiles).Should().BeFalse("the original route requires list focus");
            control.ExecuteCommand(RevisionDiffControl.Command.SelectFirstGroupChanges).Should().BeFalse("the original route requires list focus");

            GitItemStatus submodule = new("submodule") { IsSubmodule = true, IsTracked = true };
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [submodule]);
            fileList.SelectedIndex = 0;
            OpenAlreadySelectedRow();
            submoduleMenuItem.IsVisible.Should().BeTrue();

            menu.Close();

            GitItemStatus statusOnly = new("summary") { IsStatusOnly = true };
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [statusOnly]);
            fileList.SelectedIndex = 0;
            OpenAlreadySelectedRow(expectedOpen: false);
        }
        finally
        {
            menu.Close();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }

        void OpenAlreadySelectedRow(bool expectedOpen = true)
        {
            menu.Close();
            window.UpdateLayout();
            ListBoxItem row = fileList.ContainerFromIndex(fileList.SelectedIndex).Should().BeOfType<ListBoxItem>().Which;
            RightClick(window, row);
            menu.IsOpen.Should().Be(expectedOpen);
        }
    }

    [AvaloniaTest]
    public void FileStatusList_file_context_menu_should_open_from_the_file_presenter_only()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
        FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        ListBox files = control.FindControl<ListBox>("lstFiles")!;
        ContextMenu menu = files.ContextMenu!;
        try
        {
            window.Show();
            GitItemStatus item = new("tracked.cs") { IsTracked = true, IsChanged = true };
            control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);
            control.SelectedGitItem.Should().BeSameAs(item);
            window.UpdateLayout();

            ToggleButton groupByPath = control.FindControl<ToggleButton>("btnByPath")!;
            RightClick(window, groupByPath);
            menu.IsOpen.Should().BeFalse("the source file context menu is attached to the file presenter");

            ListBoxItem row = files.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
            RightClick(window, row);
            menu.IsOpen.Should().BeTrue();
            control.SelectedGitItem.Should().BeSameAs(item);
        }
        finally
        {
            menu.Close();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_context_menu_should_render_derived_menu_items_with_the_standard_menu_theme()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        FileStatusList control = new();
        ListBox fileList = control.FindControl<ListBox>("lstFiles")!;
        ContextMenu menu = fileList.ContextMenu!;
        Window window = new() { Width = 660, Height = 380, Content = control };

        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            window.Show();
            GitItemStatus worktree = new("tracked.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree };
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [worktree]);
            window.UpdateLayout();

            ListBoxItem row = fileList.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
            RightClick(window, row);
            menu.IsOpen.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiCopyPaths")!.Bounds.Height.Should().BeGreaterThan(0);
            menu.Items.OfType<SortDiffListContextMenuItem>().Single().Bounds.Height.Should().BeGreaterThan(0);
        }
        finally
        {
            menu.Close();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    private static void RightClick(Window window, Control target)
    {
        target.IsEffectivelyVisible.Should().BeTrue();
        Point point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point, RawInputModifiers.None);
        window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FileStatusList_tree_context_menu_should_scope_expand_collapse_and_select_all_to_the_selected_subtree()
    {
        FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitRevision index = new(ObjectId.IndexId);
        GitRevision workTree = new(ObjectId.WorkTreeId);
        control.SetDiffs(
        [
            new FileStatusWithDescription(
                index,
                workTree,
                "working tree",
                [
                    new GitItemStatus("folder/first.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree },
                    new GitItemStatus("folder/nested/second.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree },
                ]),
        ],
        isFileTreeMode: true);
        TreeView tree = control.FindControl<TreeView>("tvFiles")!;
        ContextMenu menu = tree.ContextMenu!;
        Window window = new() { Width = 680, Height = 460, Content = control };
        try
        {
            window.Show();
            control.SelectFileOrFolder(RelativePath.From("folder")).Should().BeTrue();
            window.UpdateLayout();
            TreeViewItem root = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            OpenMenu();
            MenuItem selectAll = FindMenuItem("S_elect all");
            MenuItem collapseAll = FindMenuItem("C_ollapse all");
            MenuItem expandAll = FindMenuItem("E_xpand all");
            MenuItem collapseRoots = FindMenuItem("Collap_se root folders");
            expandAll.IsVisible.Should().BeTrue();
            collapseAll.IsVisible.Should().BeTrue();
            selectAll.IsVisible.Should().BeTrue();
            int selectAllIndex = menu.Items.IndexOf(selectAll);
            menu.Items.IndexOf(collapseAll).Should().Be(selectAllIndex + 1);
            menu.Items.IndexOf(expandAll).Should().Be(selectAllIndex + 2);
            selectAll.Icon.Should().BeOfType<Image>();
            collapseAll.Icon.Should().BeOfType<Image>();
            expandAll.Icon.Should().BeOfType<Image>();
            collapseRoots.Icon.Should().BeOfType<Image>();

            ClickMenuItem(expandAll);
            root.IsExpanded.Should().BeTrue();
            ClickMenuItem(collapseAll);
            root.IsExpanded.Should().BeFalse();

            ClickMenuItem(expandAll);
            tree.SelectedItems.Add(root.Items[0]);
            tree.SelectedItems.Cast<object>().Should().HaveCount(2);
            ClickMenuItem(collapseAll);
            root.IsExpanded.Should().BeFalse();
            tree.SelectedItems.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(root.DataContext);

            window.UpdateLayout();
            TextBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!.GetVisualDescendants()
                .OfType<TextBox>().Single(item => item.Name == "PART_EditableTextBox");
            filter.Focus().Should().BeTrue();
            PressMultiply();
            root.IsExpanded.Should().BeFalse("the original shortcut belongs to the file list");

            root.Focus().Should().BeTrue();
            PressMultiply();
            root.IsExpanded.Should().BeTrue();
            root.IsKeyboardFocusWithin.Should().BeTrue();
            root.GetVisualDescendants().OfType<TreeViewItem>()
                .Where(item => item.ItemCount > 0).Should().NotBeEmpty().And.OnlyContain(item => item.IsExpanded);

            ClickMenuItem(expandAll);
            ClickMenuItem(selectAll);
            control.SelectedGitItems.Should().HaveCount(2);

            control.SelectFileOrFolder(RelativePath.From("folder/first.txt")).Should().BeTrue();
            ClickMenuItem(collapseRoots);
            root.IsExpanded.Should().BeFalse();
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        MenuItem FindMenuItem(string header)
            => menu.Items.OfType<MenuItem>().Single(item => item.Header as string == header);

        void PressMultiply()
        {
            window.KeyPress(Key.Multiply, RawInputModifiers.None, PhysicalKey.NumPadMultiply, "*");
            window.KeyRelease(Key.Multiply, RawInputModifiers.None, PhysicalKey.NumPadMultiply, "*");
            Dispatcher.UIThread.RunJobs();
        }

        void OpenMenu()
        {
            if (!menu.IsOpen)
            {
                TreeViewItem selected = tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .First(item => item.IsSelected && item.IsEffectivelyVisible);
                Control header = selected.GetVisualDescendants().OfType<Control>()
                    .First(control => control.Name == "PART_HeaderPresenter");
                Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }

            menu.IsOpen.Should().BeTrue();
        }

        void ClickMenuItem(MenuItem item)
        {
            OpenMenu();
            item.IsEffectivelyVisible.Should().BeTrue();
            TopLevel popup = TopLevel.GetTopLevel(item)
                ?? throw new InvalidOperationException("The context menu item must belong to the open popup.");
            Point point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(point, RawInputModifiers.None);
            popup.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            popup.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            menu.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_group_extensions_by_the_original_case_sensitive_key()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 670, Height = 390, Content = control };
        window.Show();
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FileExtension;
            control.SetDiffs(null, new GitRevision(ObjectId.Random()),
                [
                    new GitItemStatus("lower-a.cs") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("lower-b.cs") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("upper-a.CS") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("upper-b.CS") { IsChanged = true, IsTracked = true },
                ]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
            tree.IsVisible.Should().BeTrue();
            string?[] headings = [.. tree.GetVisualDescendants().OfType<TextBlock>()
                .Select(text => text.Text).Where(text => text is ".cs" or ".CS")];
            string[] expected = [.. new[] { ".cs", ".CS" }.OrderBy(FileStatusList.GroupKey.From)];
            headings.Should().Equal(expected, "the original groups and orders by GroupKey");
            control.GitItemFilteredStatuses.Should().HaveCount(4);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles")]
    [TestCase(DiffListSortType.FilePath, false, "tvDiffFiles")]
    [TestCase(DiffListSortType.FilePath, true, "tvFiles")]
    public void FileStatusList_should_display_file_names_only_in_each_file_presentation(
        DiffListSortType sortType, bool isFileTreeMode, string presentationName)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = sortType;
            window.Show();
            GitItemStatus rename = new("new-folder/new.txt") { OldName = "old-folder/old.txt", IsTracked = true, IsRenamed = true };
            GitItemStatus move = new("new-folder/same.txt") { OldName = "old-folder/same.txt", IsTracked = true, IsRenamed = true };
            FileStatusWithDescription[] groups = [new(null, new GitRevision(ObjectId.Random()), "files", [rename, move])];
            control.SetDiffs(groups, isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();
            window.UpdateLayout();

            ItemsControl presentation = control.FindControl<ItemsControl>(presentationName)!;
            presentation.IsVisible.Should().BeTrue();
            presentation.GetVisualDescendants().OfType<TextBlock>().Select(ReadLabelText)
                .Should().Contain(label => label != null && label.Contains("old-folder/old.txt"));

            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.FileNameOnly;
            control.SetDiffs(groups, isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();
            window.UpdateLayout();

            TextBlock[] rows = [.. presentation.GetVisualDescendants().OfType<TextBlock>()];
            TextBlock renamedRow = rows.Should().ContainSingle(row => ReadLabelText(row) == "new.txt (old.txt)").Which;
            AutomationProperties.GetName(renamedRow).Should().Contain("old-folder/old.txt");
            string?[] labels = [.. rows.Select(ReadLabelText)];
            labels.Should().Contain("same.txt");
            labels.Should().NotContain(label => label != null && label.Contains("old-folder/"));
            control.GitItemFilteredStatuses.Select(item => item.Name).Should().BeEquivalentTo([rename.Name, move.Name]);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles", false)]
    [TestCase(DiffListSortType.FilePath, false, "tvDiffFiles", false)]
    [TestCase(DiffListSortType.FilePath, true, "tvFiles", false)]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles", true)]
    [TestCase(DiffListSortType.FilePath, false, "tvDiffFiles", true)]
    [TestCase(DiffListSortType.FilePath, true, "tvFiles", true)]
    public void FileStatusList_should_refresh_realized_file_names_on_the_settings_event(
        DiffListSortType sortType, bool isFileTreeMode, string presentationName, bool hideWhileUpdating)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        FileStatusList control = new() { GroupByRevision = false, UICommandsSource = source };
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = sortType;
            window.Show();
            GitItemStatus rename = new("new-folder/new.txt") { OldName = "old-folder/old.txt", IsTracked = true, IsRenamed = true };
            control.SetDiffs(
                [new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "files", [rename])],
                isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();
            window.UpdateLayout();
            ItemsControl presentation = control.FindControl<ItemsControl>(presentationName)!;
            TextBlock row = presentation.GetVisualDescendants().OfType<TextBlock>()
                .Single(label => ReadLabelText(label)?.Contains("old-folder/old.txt") == true);
            string? originalText = ReadLabelText(row);

            control.IsVisible = !hideWhileUpdating;
            PublishSetting(TruncatePathMethod.FileNameOnly);
            control.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ReadLabelText(row).Should().Be("new.txt (old.txt)");
            presentation.GetVisualDescendants().Should().Contain(row);
            control.SelectedGitItem.Should().BeSameAs(rename);

            PublishSetting(TruncatePathMethod.None);
            ReadLabelText(row).Should().Be(originalText);
            presentation.GetVisualDescendants().Should().Contain(row);
            control.SelectedGitItem.Should().BeSameAs(rename);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }

        void PublishSetting(TruncatePathMethod method)
        {
            AppSettings.TruncatePathMethod.Value = method;
            commands.PostSettings += Raise.Event<EventHandler<GitUIPostActionEventArgs>>(
                commands, new GitUIPostActionEventArgs(null, commands, actionDone: true));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePath, true)]
    [TestCase(DiffListSortType.FilePath, false)]
    [TestCase(DiffListSortType.FilePathFlat, false)]
    public void FileStatusList_should_include_the_label_margins_and_row_height_in_tree_selection(
        DiffListSortType sortType, bool isFileTreeMode)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = !isFileTreeMode };
        Window window = new() { Width = 500, Height = 320, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = sortType;
            window.Show();
            GitItemStatus first = new("src/first.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus last = new("src/last.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "Files", [first, last])], isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            window.UpdateLayout();

            TreeView tree = control.FindControl<TreeView>(isFileTreeMode ? "tvFiles" : "tvDiffFiles")!;
            TextBlock label = tree.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => AutomationProperties.GetName(text)?.EndsWith("last.txt", StringComparison.Ordinal) == true);
            ContentPresenter header = label.GetVisualAncestors().OfType<ContentPresenter>()
                .First(presenter => presenter.Name == "PART_HeaderPresenter");
            Border row = header.GetVisualAncestors().OfType<Border>().First(border => border.Name == "PART_LayoutRoot");
            Thickness padding = WinFormsTextMeasurer.GetTextRendererPadding(tree);
            label.Padding.Should().Be(padding);
            Rect bounds = header.Bounds;
            Point point = label.TranslatePoint(new Point(label.Bounds.Width - (padding.Right / 2), label.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            try
            {
                window.UpdateLayout();
                tree.IsKeyboardFocusWithin.Should().BeTrue();
                label.FindAncestorOfType<TreeViewItem>()!.IsSelected.Should().BeTrue();
                CheckTreeIcon(header, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
                header.Bounds.Should().Be(bounds);
                header.Bounds.Height.Should().Be(row.Bounds.Height);
                double end = label.TranslatePoint(default, header)!.Value.X + padding.Left + label.TextLayout.WidthIncludingTrailingWhitespace;
                (header.Bounds.Width - end).Should().BeApproximately(padding.Right, 1);
            }
            finally
            {
                window.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_paint_only_the_caret_icon_across_selection_and_focus_changes(bool isFileTreeMode)
    {
        using AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        TextBox editor = new();
        DockPanel.SetDock(editor, Dock.Bottom);
        Window window = new() { Width = 500, Height = 320, Content = new DockPanel { Children = { editor, control } } };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            window.Show();
            editor.Focus().Should().BeTrue();
            GitItemStatus first = new("first.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus last = new("last.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "Files", [first, last])], isFileTreeMode);
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TreeView tree = control.FindControl<TreeView>(isFileTreeMode ? "tvFiles" : "tvDiffFiles")!;
            ContentPresenter firstHeader = Header(first);
            ContentPresenter lastHeader = Header(last);
            TreeViewItem firstRow = firstHeader.FindAncestorOfType<TreeViewItem>()!;
            TreeViewItem lastRow = lastHeader.FindAncestorOfType<TreeViewItem>()!;
            Point origin = firstHeader.TranslatePoint(default, window)!.Value;
            window.MouseMove(new Point(origin.X + 8, origin.Y + 8));
            window.UpdateLayout();
            firstRow.IsPointerOver.Should().BeTrue();
            CheckTreeIcon(firstHeader, "PanelBackground", "PanelBackground");
            CheckTreeIcon(lastHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");

            tree.SelectedItems!.Add(firstRow.DataContext!);
            firstRow.Focus().Should().BeTrue();
            window.UpdateLayout();
            firstRow.IsSelected.Should().BeTrue();
            lastRow.IsSelected.Should().BeTrue();
            CheckTreeIcon(firstHeader, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            CheckTreeIcon(lastHeader, "PanelBackground", "PanelBackground");
            tree.TryFindResource("GitExtensionsHighlightBackgroundBrush", tree.ActualThemeVariant, out object? highlight).Should().BeTrue();
            firstHeader.Background.Should().BeSameAs(highlight);
            lastHeader.Background.Should().BeSameAs(highlight);
            firstHeader.TranslatePoint(default, window).Should().Be(origin);

            editor.Focus().Should().BeTrue();
            CheckTreeIcon(firstHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            CheckTreeIcon(lastHeader, "PanelBackground", "PanelBackground");
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            window.UpdateLayout();
            editor.IsFocused.Should().BeTrue();
            CheckTreeIcon(firstHeader, "PanelBackground", "PanelBackground");
            CheckTreeIcon(lastHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");

            control.ClearSelected();
            window.UpdateLayout();
            firstRow.IsSelected.Should().BeFalse();
            lastRow.IsSelected.Should().BeFalse();
            CheckTreeIcon(firstHeader, "PanelBackground", "PanelBackground");
            CheckTreeIcon(lastHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");

            control.SelectedGitItems = [first, last];
            lastRow.Focus().Should().BeTrue();
            editor.Focus().Should().BeTrue();
            CheckTreeIcon(lastHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            control.SelectedGitItems = [first, last];
            window.UpdateLayout();
            CheckTreeIcon(firstHeader, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            CheckTreeIcon(lastHeader, "PanelBackground", "PanelBackground");

            ContentPresenter Header(GitItemStatus item)
                => tree.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => AutomationProperties.GetName(text) == item.Name)
                    .GetVisualAncestors().OfType<ContentPresenter>().First(header => header.Name == "PART_HeaderPresenter");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_move_selection_and_caret_together_when_a_folder_collapses(bool isFileTreeMode)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        TextBox editor = new();
        DockPanel.SetDock(editor, Dock.Bottom);
        Window window = new() { Width = 500, Height = 320, Content = new DockPanel { Children = { editor, control } } };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            GitItemStatus first = new("src/sub/first.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus last = new("src/sub/last.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus outside = new("src/other.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.IndexId), string.Empty, [first, last, outside])], isFileTreeMode);
            window.Show();
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            Layout();

            TreeView tree = control.FindControl<TreeView>(isFileTreeMode ? "tvFiles" : "tvDiffFiles")!;
            TreeViewItem leaf = (TreeViewItem)tree.TreeContainerFromItem(tree.SelectedItem!)!;
            TreeViewItem folder = leaf.FindAncestorOfType<TreeViewItem>()!;
            NativeTreeExpander arrow = folder.GetVisualDescendants().OfType<NativeTreeExpander>()
                .Single(button => button.TemplatedParent == folder);
            arrow.IsEffectivelyVisible.Should().BeTrue();
            Click(Header(leaf));
            control.SelectedGitItems.Should().Equal(last);
            TextBlock caption = Header(folder).GetVisualDescendants().OfType<TextBlock>().Single();
            Point point = caption.TranslatePoint(new Rect(caption.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            Layout();
            caption.IsPointerOver.Should().BeTrue();
            caption.TextDecorations.Should().BeNullOrEmpty();
            Click(arrow);
            folder.IsExpanded.Should().BeFalse();
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            tree.SelectedItems.Cast<object>().Should().ContainSingle();
            folder.IsSelected.Should().BeTrue();
            folder.IsKeyboardFocusWithin.Should().BeTrue();
            leaf.IsKeyboardFocusWithin.Should().BeFalse();
            control.SelectedGitItems.Should().BeEquivalentTo([first, last]);

            ContentPresenter label = Header(folder);
            CheckTreeIcon(label, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            tree.TryFindResource("GitExtensionsHighlightBackgroundBrush", tree.ActualThemeVariant, out object? highlight).Should().BeTrue();
            label.Background.Should().BeSameAs(highlight, "the collapsed folder's caption is selected along with its icon");

            window.MouseMove(point);
            Layout();
            caption.TextDecorations.Should().BeNullOrEmpty();
            leaf.IsEffectivelyVisible.Should().BeFalse();
            IExpandCollapseProvider provider = (IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(folder)!;
            provider.Expand();
            Layout();
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            leaf.IsEffectivelyVisible.Should().BeTrue();
            leaf.IsSelected.Should().BeFalse();
            CheckTreeIcon(Header(leaf), "PanelBackground", "PanelBackground");

            tree.SelectedItems.Add(leaf.DataContext);
            leaf.Focus().Should().BeTrue();
            editor.Focus().Should().BeTrue();
            tree.SelectedItems.Cast<object>().Should().HaveCount(2);
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            CheckTreeIcon(Header(leaf), "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            provider.Collapse();
            Layout();
            leaf.IsEffectivelyVisible.Should().BeFalse();
            editor.IsFocused.Should().BeTrue();
            tree.SelectedItems.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(folder.DataContext);
            CheckTreeIcon(label, "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            tree.TryFindResource("GitExtensionsInactiveSelectionBackgroundBrush", tree.ActualThemeVariant, out object? inactive).Should().BeTrue();
            label.Background.Should().BeSameAs(inactive);

            provider.Expand();
            Layout();
            CheckTreeIcon(Header(leaf), "PanelBackground", "PanelBackground");
            folder.Focus(NavigationMethod.Directional).Should().BeTrue();
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
            window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
            Layout();
            folder.IsExpanded.Should().BeFalse();
            folder.IsKeyboardFocusWithin.Should().BeTrue();
            leaf.IsEffectivelyVisible.Should().BeFalse();
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            CheckTreeIcon(label, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");

            TreeViewItem root = folder.FindAncestorOfType<TreeViewItem>()!;
            Click(Header(root));
            root.IsSelected.Should().BeTrue();
            CheckTreeIcon(Header(root), "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            provider.Expand();
            Layout();
            folder.IsExpanded.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(root.DataContext);
            CheckTreeIcon(Header(root), "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            CheckTreeIcon(label, "PanelBackground", "PanelBackground");
            editor.Focus().Should().BeTrue();
            provider.Collapse();
            Layout();
            folder.IsExpanded.Should().BeFalse();
            editor.IsFocused.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(root.DataContext);
            CheckTreeIcon(Header(root), "NativeTreeInactiveSelectionBackground", "NativeTreeInactiveSelectionBorder");
            CheckTreeIcon(label, "PanelBackground", "PanelBackground");

            // A plain pointer press on a file expander also selects its folder.
            Click(arrow);
            folder.IsExpanded.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            CheckTreeIcon(Header(root), "PanelBackground", "PanelBackground");
            CheckTreeIcon(label, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            Click(Header(root));
            root.IsSelected.Should().BeTrue();
            editor.Focus().Should().BeTrue();
            Click(arrow);
            folder.IsExpanded.Should().BeFalse();
            tree.SelectedItem.Should().BeSameAs(folder.DataContext);
            CheckTreeIcon(Header(root), "PanelBackground", "PanelBackground");
            CheckTreeIcon(label, "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }

        return;

        void Click(Control target)
        {
            Point point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Layout();
        }

        static ContentPresenter Header(TreeViewItem row) => row.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => presenter.Name == "PART_HeaderPresenter" && presenter.TemplatedParent == row);

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, true)]
    public void FileStatusList_should_move_an_unselected_caret_out_of_a_collapsed_folder(bool isFileTreeMode, bool leaveFilePane)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        TextBox editor = new();
        DockPanel.SetDock(editor, Dock.Bottom);
        Window window = new() { Width = 500, Height = 320, Content = new DockPanel { Children = { editor, control } } };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            GitItemStatus first = new("src/sub/first.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus last = new("src/sub/last.txt") { IsTracked = true, IsChanged = true };
            GitItemStatus outside = new("src/other.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.IndexId), string.Empty, [first, last, outside])], isFileTreeMode);
            window.Show();
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TreeView tree = control.FindControl<TreeView>(isFileTreeMode ? "tvFiles" : "tvDiffFiles")!;
            TreeViewItem leaf = (TreeViewItem)tree.TreeContainerFromItem(tree.SelectedItem!)!;
            TreeViewItem folder = leaf.FindAncestorOfType<TreeViewItem>()!;
            control.SelectFileOrFolder(RelativePath.From(outside.Name)).Should().BeTrue();
            window.UpdateLayout();
            TreeViewItem other = (TreeViewItem)tree.TreeContainerFromItem(tree.SelectedItem!)!;
            NativeTreeExpander arrow = folder.GetVisualDescendants().OfType<NativeTreeExpander>()
                .Single(button => button.TemplatedParent == folder);

            IExpandCollapseProvider provider = (IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(folder)!;
            Click(Header(leaf));
            Click(Header(other), RawInputModifiers.Control);
            control.SelectedGitItems.Should().BeEquivalentTo([last, outside]);
            Click(Header(leaf), RawInputModifiers.Control);
            leaf.IsSelected.Should().BeFalse();
            control.SelectedGitItems.Should().Equal(outside);
            CheckTreeIcon(Header(leaf), "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            CheckTreeIcon(Header(other), "PanelBackground", "PanelBackground");
            CollapseAndReopen();
            (control.SelectNextItem(backwards: false, loop: false)?.Item).Should().BeSameAs(first);
            Dispatcher.UIThread.RunJobs();

            // The caret can also be outside while a selected file is under the folder.
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            Click(Header(other), RawInputModifiers.Control);
            control.SelectedGitItems.Should().BeEquivalentTo([last, outside]);
            CheckTreeIcon(Header(other), "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            CollapseAndReopen();

            // Ctrl-clicking the only selection clears the label but leaves the native caret.
            control.SelectFileOrFolder(RelativePath.From(last.Name)).Should().BeTrue();
            leaf.Focus().Should().BeTrue();
            Click(Header(leaf), RawInputModifiers.Control);
            tree.SelectedItems.Cast<object>().Should().BeEmpty();
            CheckTreeIcon(Header(leaf), "NativeTreeSelectionBackground", "NativeTreeSelectionBorder");
            CollapseAndReopen();

            void CollapseAndReopen()
            {
                if (leaveFilePane)
                {
                    editor.Focus().Should().BeTrue();
                    provider.Collapse();
                }
                else
                {
                    Click(arrow);
                }

                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                folder.IsExpanded.Should().BeFalse();
                leaf.IsEffectivelyVisible.Should().BeFalse();
                editor.IsFocused.Should().Be(leaveFilePane);
                folder.IsKeyboardFocusWithin.Should().Be(!leaveFilePane);
                tree.SelectedItems.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(folder.DataContext);
                control.SelectedGitItems.Should().BeEquivalentTo([first, last]);
                string role = leaveFilePane ? "NativeTreeInactiveSelection" : "NativeTreeSelection";
                CheckTreeIcon(Header(folder), role + "Background", role + "Border");
                CheckTreeIcon(Header(other), "PanelBackground", "PanelBackground");

                provider.Expand();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                folder.IsExpanded.Should().BeTrue();
                tree.SelectedItem.Should().BeSameAs(folder.DataContext);
                leaf.IsSelected.Should().BeFalse();
                CheckTreeIcon(Header(leaf), "PanelBackground", "PanelBackground");
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }

        return;

        void Click(Control target, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Point point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        static ContentPresenter Header(TreeViewItem row) => row.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => presenter.Name == "PART_HeaderPresenter" && presenter.TemplatedParent == row);
    }

    private static void CheckTreeIcon(ContentPresenter header, string background, string border)
    {
        Border field = header.GetVisualDescendants().OfType<Border>().Single(item => item.Classes.Contains("filestatus-icon"));
        Image image = field.Child.Should().BeOfType<Image>().Which;
        image.TranslatePoint(default, header)!.Value.X.Should().Be(1);
        field.Bounds.Width.Should().Be(20);
        field.Bounds.Height.Should().Be(header.Bounds.Height);
        field.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Resolve(background));
        field.BorderBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Resolve(border));

        Color Resolve(string role)
        {
            header.TryFindResource($"GitExtensions{role}Brush", header.ActualThemeVariant, out object? brush).Should().BeTrue();
            return brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles", TruncatePathMethod.TrimStart)]
    [TestCase(DiffListSortType.FilePath, false, "tvDiffFiles", TruncatePathMethod.TrimStart)]
    [TestCase(DiffListSortType.FilePath, true, "tvFiles", TruncatePathMethod.TrimStart)]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles", TruncatePathMethod.Compact)]
    public void FileStatusList_should_trim_long_paths_to_the_native_viewport(
        DiffListSortType sortType, bool isFileTreeMode, string presentationName, TruncatePathMethod pathMethod)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = pathMethod;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 1300, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = sortType;
            window.Show();
            string originalDirectory = new('q', 70);
            string newDirectory = new('x', 70);
            GitItemStatus rename = new($"{newDirectory}/new.txt")
            {
                OldName = $"{originalDirectory}/old.txt",
                IsTracked = true,
                IsRenamed = true,
            };
            control.SetDiffs(
                [new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "files", [rename])],
                isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();
            window.UpdateLayout();

            ItemsControl presentation = control.FindControl<ItemsControl>(presentationName)!;
            TextBlock row = presentation.GetVisualDescendants().OfType<TextBlock>()
                .Single(label => ReadLabelText(label)?.Contains("old.txt") == true);
            string? wideLabel = ReadLabelText(row);
            wideLabel.Should().Contain(originalDirectory);

            Resize(250);
            ReadLabelText(row).Should().Contain("new.txt").And.Contain("...").And.NotContain(originalDirectory);
            if (presentation is TreeView)
            {
                ScrollContentPresenter viewport = row.FindAncestorOfType<ScrollContentPresenter>()!;
                double available = viewport.Bounds.Width - row.TranslatePoint(default, viewport)!.Value.X;
                row.Bounds.Width.Should().BeLessThanOrEqualTo(Math.Ceiling(available),
                    "the shortened label and both glyph margins must fit the visible viewport");
            }

            control.SelectedGitItem.Should().BeSameAs(rename);

            Resize(1300);
            ReadLabelText(row).Should().Be(wideLabel);
            control.SelectedGitItem.Should().BeSameAs(rename);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }

        void Resize(double width)
        {
            window.Width = width;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePathFlat, false, "lstFiles")]
    [TestCase(DiffListSortType.FilePath, false, "tvDiffFiles")]
    [TestCase(DiffListSortType.FilePath, true, "tvFiles")]
    public void FileStatusList_should_color_rename_labels_for_the_current_selection_and_theme(
        DiffListSortType sortType, bool isFileTreeMode, string presentationName)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        ThemeId originalTheme = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = false };
        Button outside = new() { Content = "Outside" };
        DockPanel root = new() { Children = { outside, control } };
        DockPanel.SetDock(outside, Dock.Bottom);
        Window window = new() { Width = 640, Height = 340, Content = root };
        try
        {
            AppSettings.ThemeVariations = [];
            AppSettings.UseSystemVisualStyle.Value = false;
            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
            DiffListSortService.Instance.DiffListSorting = sortType;
            ApplyTheme(ThemeId.DefaultLight);
            window.Show();
            GitItemStatus rename = new("src/new.txt") { OldName = "old/old.txt", IsTracked = true, IsRenamed = true };
            GitItemStatus other = new("src/other.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "Files", [rename, other])], isFileTreeMode);
            Dispatcher.UIThread.RunJobs();
            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();
            window.UpdateLayout();

            ItemsControl presentation = control.FindControl<ItemsControl>(presentationName)!;
            TextBlock label = presentation.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => AutomationProperties.GetName(block)?.Contains("new.txt", StringComparison.Ordinal) == true);
            PixelSize size = new((int)Math.Ceiling(label.Bounds.Width), (int)Math.Ceiling(label.Bounds.Height));
            new GitExtensionsTests.AvaloniaControlTreeReader(label, renderScale: 1).ReadPrimary(label, size).Root.Text
                .Should().EndWith("new.txt (old/old.txt)");
            outside.Focus().Should().BeTrue();
            presentation.IsKeyboardFocusWithin.Should().BeFalse();
            ReadColor("new.txt").Should().Be(Color.Parse("#000000"));
            ReadColor("old.txt").Should().Be(Color.Parse("#6D6D6D"));
            if (sortType == DiffListSortType.FilePathFlat)
            {
                ReadColor("src/").Should().Be(Color.Parse("#6D6D6D"));
            }

            presentation.Focus().Should().BeTrue();
            presentation.IsKeyboardFocusWithin.Should().BeTrue();
            ReadColor("new.txt").Should().Be(Color.Parse("#FFFFFF"));
            ReadColor("old.txt").Should().Be(Color.Parse("#C0C0C0"));
            control.SelectFileOrFolder(RelativePath.From(other.Name)).Should().BeTrue();
            ReadColor("new.txt").Should().Be(Color.Parse("#000000"));
            ReadColor("old.txt").Should().Be(Color.Parse("#6D6D6D"));

            if (presentation is TreeView)
            {
                TreeViewItem fileRow = label.FindAncestorOfType<TreeViewItem>()!;
                TreeViewItem folderRow = fileRow.FindAncestorOfType<TreeViewItem>()!;
                control.SelectFileOrFolder(RelativePath.From("src")).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                folderRow.IsSelected.Should().BeTrue();
                folderRow.IsExpanded.Should().BeTrue();
                fileRow.IsSelected.Should().BeFalse();
                ReadColor("new.txt").Should().Be(Color.Parse("#000000"));
                ReadColor("old.txt").Should().Be(Color.Parse("#6D6D6D"));
            }

            control.SelectFileOrFolder(RelativePath.From(rename.Name)).Should().BeTrue();

            ApplyTheme(ThemeId.DefaultDark);
            ReadColor("new.txt").Should().Be(Color.Parse("#FFFFFF"));
            ReadColor("old.txt").Should().Be(Color.Parse("#969696"));

            outside.Focus().Should().BeTrue();
            ReadColor("new.txt").Should().Be(Color.Parse("#F0F0F0"));
            ReadColor("old.txt").Should().Be(Color.Parse("#969696"));
            control.SelectedGitItem.Should().BeSameAs(rename);

            Color ReadColor(string segment)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                return label.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                    .OfType<global::Avalonia.Media.TextFormatting.ShapedTextRun>()
                    .Single(run => run.Text.ToString().Contains(segment, StringComparison.Ordinal))
                    .Properties.ForegroundBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            ApplyTheme(originalTheme);
        }

        void ApplyTheme(ThemeId theme)
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_apply_the_current_sort_when_the_view_reattaches()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 480, Height = 280, Content = control };
        window.Show();
        try
        {
            control.SetDiffs(null, new GitRevision(ObjectId.Random()),
                [
                    new GitItemStatus("a/first.cs") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("b/second.md") { IsChanged = true, IsTracked = true },
                ]);
            Dispatcher.UIThread.RunJobs();
            TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
            ListBox list = control.FindControl<ListBox>("lstFiles")!;
            tree.IsVisible.Should().BeFalse();
            list.IsVisible.Should().BeTrue();

            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            window.Content = control;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            tree.IsVisible.Should().BeTrue("the original sorting subscription starts with the current sort");
            list.IsVisible.Should().BeFalse();
            control.GitItemFilteredStatuses.Should().HaveCount(2);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_keep_all_selected_files_when_the_diff_list_is_resorted_or_filtered()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
        RevisionDiffControl diff = new();
        FileStatusList files = diff.FindControl<FileStatusList>("DiffFiles")!;
        Window window = new() { Width = 790, Height = 410, Content = diff };
        window.Show();
        try
        {
            files.SetDiffs(null, new GitRevision(ObjectId.Random()),
                [
                    new GitItemStatus("first.cs") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("other.md") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("second.cs") { IsChanged = true, IsTracked = true },
                ]);
            string[] selected = ["first.cs", "second.cs"];
            files.SetSelectionFilter(@"\.cs$").Should().Be(2);
            files.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo(selected);

            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FileExtension;
            files.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo(selected, "the original keeps every selected file when rebuilding the sorted tree");

            files.SetFilter(@"\.cs$");
            files.GitItemFilteredStatuses.Select(item => item.Name).Should().BeEquivalentTo(selected);
            files.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo(selected, "the original keeps every selected file which still matches the filter");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_select_the_exact_status_when_two_revisions_touch_the_same_path()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        FileStatusList control = new() { GroupByRevision = true };
        Window window = new() { Width = 620, Height = 350, Content = control };
        window.Show();
        try
        {
            GitRevision first = new(ObjectId.Random());
            GitRevision second = new(ObjectId.Random());
            GitItemStatus modified = new("same.cs") { IsChanged = true, IsTracked = true };
            GitItemStatus deleted = new("same.cs") { IsDeleted = true, IsTracked = true };
            control.SetDiffs(
                [
                    new FileStatusWithDescription(null, first, "first", [modified]),
                    new FileStatusWithDescription(first, second, "second", [deleted]),
                ],
                isFileTreeMode: false);

            control.SelectedGitItem = deleted;
            control.SelectedGitItem.Should().BeSameAs(deleted);
            control.SelectedItem!.SecondRevision.Should().BeSameAs(second);

            control.SelectedGitItem = new GitItemStatus("same.cs");
            control.SelectedGitItem.Should().BeSameAs(modified);

            control.SelectedGitItem = new GitItemStatus("missing.cs");
            control.HasSelection.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_publish_a_single_selected_item_only_when_exactly_one_file_is_selected()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        RevisionDiffControl diff = new();
        FileStatusList files = diff.FindControl<FileStatusList>("DiffFiles")!;
        Window window = new() { Width = 790, Height = 410, Content = diff };
        window.Show();
        try
        {
            GitItemStatus first = new("first.cs") { IsChanged = true, IsTracked = true };
            GitItemStatus second = new("second.cs") { IsChanged = true, IsTracked = true };
            files.SetDiffs(null, new GitRevision(ObjectId.Random()), [first, second]);

            files.SetSelectionFilter(@"\.cs$").Should().Be(2);
            files.SelectedGitItems.Should().BeEquivalentTo(new[] { first, second });
            files.SelectedGitItem.Should().BeNull();
            files.SelectedItem.Should().BeNull();

            files.SetSelectionFilter(@"^first\.cs$").Should().Be(1);
            files.SelectedGitItem.Should().BeSameAs(first);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_sort_submenu_should_render_the_original_captions_and_mnemonics()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
        FileStatusList control = new() { GroupByRevision = false };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId),
            [new GitItemStatus("tracked.cs") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree }]);
        ListBox list = control.FindControl<ListBox>("lstFiles")!;
        ContextMenu menu = list.ContextMenu!;
        Window window = new() { Width = 640, Height = 400, Content = control };
        window.Show();
        try
        {
            window.UpdateLayout();
            ListBoxItem row = (ListBoxItem)list.ContainerFromIndex(0)!;
            Point point = row.TranslatePoint(
                new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)
                ?? throw new InvalidOperationException("The actual file row must belong to the test window.");
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            SortDiffListContextMenuItem sort = menu.Items.OfType<SortDiffListContextMenuItem>().Single();
            sort.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            (string Caption, string Key)[] expected =
            [
                ("File path - tree", "P"),
                ("File path - flat", "F"),
                ("File extension - tree", "E"),
                ("File extension - flat", "X"),
                ("File status - tree", "S"),
                ("File status - flat", "T"),
            ];
            MenuItem[] items = [.. sort.Items.OfType<MenuItem>()];
            items.Should().HaveCount(expected.Length);
            for (int i = 0; i < items.Length; i++)
            {
                TopLevel.GetTopLevel(items[i]).Should().NotBeNull("the sort item belongs to the open submenu");
                AccessText text = items[i].GetVisualDescendants().OfType<AccessText>().Single();
                text.Measure(Size.Infinity);
                string renderedCaption = string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                    .OfType<global::Avalonia.Media.TextFormatting.ShapedTextRun>().Select(run => run.Text.ToString()));
                renderedCaption.Should().Be(expected[i].Caption);
                (text.AccessKey ?? string.Empty).ToUpperInvariant().Should().Be(expected[i].Key);
            }
        }
        finally
        {
            menu.Close();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_dispose_should_release_the_live_sort_subscription()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 620, Height = 350, Content = control };
        window.Show();
        try
        {
            control.SetDiffs(null, new GitRevision(ObjectId.Random()),
                [
                    new GitItemStatus("a/first.cs") { IsChanged = true, IsTracked = true },
                    new GitItemStatus("b/second.md") { IsChanged = true, IsTracked = true },
                ]);
            int rebuilt = 0;
            control.DataSourceChanged += (_, _) => rebuilt++;

            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            rebuilt.Should().Be(1, "the live attached control currently follows the sort service");

            ((IDisposable)control).Dispose();
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            Dispatcher.UIThread.RunJobs();

            rebuilt.Should().Be(1, "the original DisposeCustomResources releases the sort subscription");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_apply_all_sort_and_branch_diff_filters()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = true };
        Window window = new() { Width = 680, Height = 420, Content = control };
        try
        {
            GitRevision first = new(ObjectId.Random());
            GitRevision second = new(ObjectId.Random());
            control.SetDiffs(
            [
                new FileStatusWithDescription(
                    first,
                    second,
                    "branch diff",
                    [
                        new GitItemStatus("only-a.txt") { IsChanged = true, IsTracked = true, DiffStatus = DiffBranchStatus.OnlyAChange },
                        new GitItemStatus("only-b.cs") { IsChanged = true, IsTracked = true, DiffStatus = DiffBranchStatus.OnlyBChange },
                    ],
                    iconName: nameof(Images.DiffA)),
            ],
            isFileTreeMode: false);
            window.Show();

            foreach (DiffListSortType sortType in Enum.GetValues<DiffListSortType>())
            {
                DiffListSortService.Instance.DiffListSorting = sortType;
                Dispatcher.UIThread.RunJobs();
                control.GitItemFilteredStatuses.Should().HaveCount(2);
            }

            window.UpdateLayout();
            ToggleButton onlyA = control.FindControl<ToggleButton>("btnOnlyA")!;
            onlyA.IsEffectivelyVisible.Should().BeTrue();
            Point point = onlyA.TranslatePoint(new Point(onlyA.Bounds.Width / 2, onlyA.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            control.GitItemFilteredStatuses.Should().ContainSingle().Which.Name.Should().Be("only-b.cs");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_switch_renderer_for_all_ungrouped_tree_and_flat_sort_modes()
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            FileStatusList control = new();
            GitRevision revision = new(ObjectId.Random());
            GitItemStatus first = new("src/first.cs") { IsChanged = true, IsTracked = true };
            GitItemStatus second = new("docs/readme.md") { IsChanged = true, IsTracked = true };
            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Diff with parent", [first, second])],
                isFileTreeMode: false);
            Window window = new() { Width = 360, Height = 240, Content = control };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                foreach (DiffListSortType sortType in Enum.GetValues<DiffListSortType>())
                {
                    DiffListSortService.Instance.DiffListSorting = sortType;
                    Dispatcher.UIThread.RunJobs();
                    bool flat = sortType is DiffListSortType.FilePathFlat
                        or DiffListSortType.FileExtensionFlat
                        or DiffListSortType.FileStatusFlat;
                    control.FindControl<ListBox>("lstFiles")!.IsVisible.Should().Be(flat, $"{sortType} is a flat renderer");
                    control.FindControl<TreeView>("tvDiffFiles")!.IsVisible.Should().Be(!flat, $"{sortType} preserves hierarchy");
                    control.AllItems.Should().HaveCount(2);
                    control.SelectFileOrFolder(RelativePath.From(first.Name)).Should().BeTrue();
                    control.SelectedGitItem.Should().BeSameAs(first);
                }
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_persist_each_toolbar_item_visibility()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        const string settingsKey = "FileStatusList.Toolbar.Visibility.btnByPath";
        AppSettings.SetBool(settingsKey, false);
        using FileStatusList control = new();
        control.Bind(() => { });
        ToggleButton byPath = control.FindControl<ToggleButton>("btnByPath")!;
        int buttonIndex = control.FindControl<StackPanel>("Toolbar")!.Children.IndexOf(byPath);
        MenuItem toolbar = control.FindControl<MenuItem>("tsmiToolbar")!;
        MenuItem visibilityItem = (MenuItem)toolbar.Items[buttonIndex]!;
        IconDropDownButton settingsButton = control.FindControl<IconDropDownButton>("btnSettings")!;
        MenuFlyout menu = (MenuFlyout)settingsButton.Flyout!;

        Window window = new() { Width = 680, Height = 420, Content = control };
        try
        {
            window.Show();
            visibilityItem.IsChecked.Should().BeFalse();
            byPath.IsVisible.Should().BeFalse();

            Click(settingsButton);
            menu.IsOpen.Should().BeTrue();
            Click(toolbar);
            toolbar.IsSubMenuOpen.Should().BeTrue();
            Click(visibilityItem);

            AppSettings.GetBool(settingsKey, defaultValue: true).Should().BeTrue();
            byPath.IsVisible.Should().BeTrue();
        }
        finally
        {
            menu.Hide();
            window.Close();
        }

        static void Click(Control target)
        {
            TopLevel owner = TopLevel.GetTopLevel(target)
                ?? throw new InvalidOperationException("The toolbar item must be attached to its actual window or popup.");
            Point point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), owner)!.Value;
            owner.MouseMove(point, RawInputModifiers.None);
            owner.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            owner.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_place_commit_search_above_the_filename_filter(bool showSearch)
    {
        bool originalShowSearch = AppSettings.ShowFindInCommitFilesGitGrep.Value;
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = showSearch;
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, GroupByRevision = false };
        Window window = new() { Width = 560, Height = 300, Content = control };
        try
        {
            window.Show();
            GitItemStatus item = new("sample.txt") { IsTracked = true, IsChanged = true };
            control.Bind(static () => { }, isFileTreeMode: true);
            control.SetDiffs(firstRev: null, new GitRevision(ObjectId.Random()), [item]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Control splitter = control.FindControl<Control>("lblSplitter")!;
            Control search = control.FindControl<Control>("cboFindInCommitFilesGitGrep")!;
            Control filter = control.FindControl<Control>("cboFilterComboBox")!;
            Control files = control.FindControl<Control>("tvFiles")!;
            search.IsEffectivelyVisible.Should().Be(showSearch);
            filter.IsEffectivelyVisible.Should().BeTrue();
            files.IsEffectivelyVisible.Should().BeTrue();
            Position(files).Should().BeGreaterThanOrEqualTo(Position(filter) + filter.Bounds.Height);

            if (showSearch)
            {
                Position(search).Should().BeApproximately(Position(splitter) + splitter.Bounds.Height, 1);
                Position(filter).Should().BeGreaterThanOrEqualTo(Position(search) + search.Bounds.Height);
            }
            else
            {
                Position(filter).Should().BeApproximately(Position(splitter) + splitter.Bounds.Height, 1);
            }
        }
        finally
        {
            AppSettings.ShowFindInCommitFilesGitGrep.Value = originalShowSearch;
            window.Close();
        }

        double Position(Control child) => child.TranslatePoint(default, control)!.Value.Y;
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FileStatusList_should_focus_commit_search_only_when_a_list_child_is_active(bool visitList, bool leaveList)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = false;
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, GroupByRevision = false };
        TextBox other = new();
        Grid host = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(control, 1);
        host.Children.Add(other);
        host.Children.Add(control);
        Window window = new() { Width = 560, Height = 300, Content = host };
        try
        {
            window.Show();
            other.Focus().Should().BeTrue();
            control.Bind(static () => { }, isFileTreeMode: true);
            control.SetDiffs(firstRev: null, new GitRevision(ObjectId.Random()), [new GitItemStatus("sample.txt") { IsTracked = true, IsChanged = true }]);
            window.UpdateLayout();

            if (visitList)
            {
                control.Focus();
                control.IsKeyboardFocusWithin.Should().BeTrue();
            }

            if (leaveList)
            {
                other.Focus().Should().BeTrue();
            }

            AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
            control.Bind(static () => { }, isFileTreeMode: true);
            window.UpdateLayout();

            control.FindInCommitFilesGitGrepVisible.Should().BeTrue();
            control.FindInCommitFilesGitGrepFocused.Should().Be(visitList && !leaveList);
            other.IsKeyboardFocusWithin.Should().Be(!visitList || leaveList);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_focus_commit_search_enabled_from_its_file_context_menu()
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = false;
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, GroupByRevision = false };
        Window window = new() { Width = 650, Height = 400, Content = control };
        TreeView files = control.FindControl<TreeView>("tvFiles")!;
        ContextMenu menu = files.ContextMenu!;
        try
        {
            window.Show();
            control.Bind(static () => { }, isFileTreeMode: true);
            GitItemStatus item = new("sample.txt") { IsTracked = true, IsChanged = true };
            control.SetDiffs(firstRev: null, new GitRevision(ObjectId.Random()), [item]);
            control.SelectFileOrFolder(RelativePath.From(item.Name)).Should().BeTrue();
            control.Focus();
            window.UpdateLayout();
            control.IsKeyboardFocusWithin.Should().BeTrue();

            ClickSearchToggle();
            control.FindInCommitFilesGitGrepVisible.Should().BeTrue();
            control.FindInCommitFilesGitGrepFocused.Should().BeTrue();
            AppSettings.ShowFindInCommitFilesGitGrep.Value.Should().BeTrue();

            ClickSearchToggle();
            control.FindInCommitFilesGitGrepVisible.Should().BeFalse();
            AppSettings.ShowFindInCommitFilesGitGrep.Value.Should().BeFalse();
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        return;

        void ClickSearchToggle()
        {
            TreeViewItem row = files.GetVisualDescendants().OfType<TreeViewItem>().Single();
            Control header = row.GetVisualDescendants().OfType<Control>().First(child => child.Name == "PART_HeaderPresenter");
            RightClick(window, header);
            menu.IsOpen.Should().BeTrue();
            MenuItem toggle = control.FindControl<MenuItem>("tsmiShowFindInCommitFilesGitGrep")!;
            toggle.IsEffectivelyVisible.Should().BeTrue();
            TopLevel popup = TopLevel.GetTopLevel(toggle)!;
            Point point = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(point, RawInputModifiers.None);
            popup.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            popup.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            menu.IsOpen.Should().BeFalse();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_should_restore_the_filename_filter_while_loading_an_empty_file_tree(bool showSearch)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        using GitExtensionsTests.JoinableTaskContextTestScope context = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = showSearch;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus item = new("sample.txt") { IsTracked = true };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using ManualResetEventSlim releaseFiles = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.GetTreeFiles(revision.ObjectId, full: true, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            started.TrySetResult();
            releaseFiles.Wait(deadline.Token);
            return [item];
        });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, UICommandsSource = source };
        Window window = new() { Width = 560, Height = 300, Content = control };
        try
        {
            window.Show();
            control.Bind(static () => { }, isFileTreeMode: true);
            window.UpdateLayout();

            Control filenameFilter = control.FindControl<Control>("cboFilterComboBox")!;
            Control search = control.FindControl<Control>("cboFindInCommitFilesGitGrep")!;
            Control noFiles = control.FindControl<Control>("NoFiles")!;
            Control loading = control.FindControl<Control>("LoadingFiles")!;
            filenameFilter.IsEffectivelyVisible.Should().BeFalse();
            noFiles.IsEffectivelyVisible.Should().BeTrue();

            Task load = control.SetDiffsAsync([revision], revision.ObjectId, deadline.Token);
            try
            {
                await started.Task.WaitAsync(deadline.Token);
                window.UpdateLayout();
                loading.IsEffectivelyVisible.Should().BeTrue();
                search.IsEffectivelyVisible.Should().Be(showSearch);
                noFiles.IsEffectivelyVisible.Should().BeFalse();
                filenameFilter.IsEffectivelyVisible.Should().BeTrue();
                double loadingTop = loading.TranslatePoint(default, control)!.Value.Y;
                double filterBottom = filenameFilter.TranslatePoint(default, control)!.Value.Y + filenameFilter.Bounds.Height;
                loadingTop.Should().BeGreaterThanOrEqualTo(filterBottom);
            }
            finally
            {
                releaseFiles.Set();
                await load;
            }

            loading.IsEffectivelyVisible.Should().BeFalse();
            filenameFilter.IsEffectivelyVisible.Should().BeTrue();
            control.AllItems.Should().ContainSingle().Which.Item.Should().BeSameAs(item);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("new query")]
    [TestCase("clear")]
    [TestCase("dispose")]
    public async Task FileStatusList_should_keep_the_current_grep_view_when_the_revision_search_finishes_late(string change)
    {
        using GitExtensionsTests.AppSettingsTestScope settings = new();
        using GitExtensionsTests.JoinableTaskContextTestScope context = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus oldItem = new("old.txt") { IsTracked = true };
        GitItemStatus latestItem = new("latest.txt") { IsTracked = true };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using ManualResetEventSlim releaseOld = new();
        TaskCompletionSource startedOld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.GetGrepFilesStatus(revision.ObjectId, Arg.Is<string>(args => args.Contains("older", StringComparison.Ordinal)),
            applyAppSettings: true, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            startedOld.TrySetResult();
            releaseOld.Wait(deadline.Token);
            return [oldItem];
        });
        module.GetGrepFilesStatus(revision.ObjectId, Arg.Is<string>(args => args.Contains("latest", StringComparison.Ordinal)),
            applyAppSettings: true, Arg.Any<CancellationToken>()).Returns([latestItem]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, UICommandsSource = source };
        Window window = new() { Width = 560, Height = 300, Content = control };
        window.Show();
        try
        {
            control.Bind(static () => { }, isFileTreeMode: true);
            ComboBox search = control.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            search.Text = "older";
            Task loadingRevision = control.SetDiffsAsync([revision], revision.ObjectId, deadline.Token);
            try
            {
                await startedOld.Task.WaitAsync(deadline.Token);
                if (change == "new query")
                {
                    search.Text = "latest";
                    while (!control.AllItems.Any(item => item.Item == latestItem))
                    {
                        await Task.Delay(10, deadline.Token);
                    }
                }
                else if (change == "clear")
                {
                    control.ClearDiffs();
                }
                else
                {
                    ((IDisposable)control).Dispose();
                }
            }
            finally
            {
                releaseOld.Set();
                await loadingRevision;
            }

            if (change == "new query")
            {
                control.AllItems.Should().ContainSingle().Which.Item.Should().BeSameAs(latestItem);
            }
            else
            {
                control.AllItems.Should().BeEmpty();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileStatusList_should_use_a_query_entered_while_the_new_diff_is_loading()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
        GitRevision olderRevision = new(ObjectId.Random());
        GitRevision currentRevision = new(ObjectId.Random());
        GitItemStatus olderFile = new("older.txt") { IsTracked = true };
        GitItemStatus currentFile = new("current.txt") { IsTracked = true };
        GitItemStatus searchMatch = new("match.txt") { IsTracked = true };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using ManualResetEventSlim releaseDiff = new();
        TaskCompletionSource currentDiffStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        module.GetDiffFilesWithSubmodulesStatus(default, olderRevision.ObjectId, default,
            cancellationToken: Arg.Any<CancellationToken>()).Returns([olderFile]);
        module.GetDiffFilesWithSubmodulesStatus(default, currentRevision.ObjectId, default,
            cancellationToken: Arg.Any<CancellationToken>()).Returns(_ =>
        {
            currentDiffStarted.TrySetResult();
            releaseDiff.Wait(deadline.Token);
            return [currentFile];
        });
        module.GetGrepFilesStatus(currentRevision.ObjectId, Arg.Is<string>(arguments => arguments.Contains("latest", StringComparison.Ordinal)),
            applyAppSettings: true, Arg.Any<CancellationToken>()).Returns([searchMatch]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true, UICommandsSource = source };
        Window window = new() { Width = 560, Height = 300, Content = control };
        window.Show();
        try
        {
            control.Bind(static () => { });
            await control.SetDiffsAsync([olderRevision], olderRevision.ObjectId, deadline.Token);
            control.AllItems.Should().ContainSingle(item => item.Item == olderFile);

            ComboBox search = control.FindControl<ComboBox>("cboFindInCommitFilesGitGrep")!;
            Control loading = control.FindControl<Control>("LoadingFiles")!;
            Task currentDiff = control.SetDiffsAsync([currentRevision], currentRevision.ObjectId, deadline.Token);
            try
            {
                await currentDiffStarted.Task.WaitAsync(deadline.Token);
                search.Text = "latest";
                while (!search.Items.Contains("latest"))
                {
                    await Task.Delay(10, deadline.Token);
                }

                loading.IsVisible.Should().BeTrue();
                module.DidNotReceive().GetGrepFilesStatus(currentRevision.ObjectId, Arg.Any<string>(),
                    applyAppSettings: true, Arg.Any<CancellationToken>());
            }
            finally
            {
                releaseDiff.Set();
                await currentDiff;
            }

            control.AllItems.Select(item => item.Item).Should().BeEquivalentTo(new[] { currentFile, searchMatch });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_restore_refresh_settings_and_file_tree_toolbar_boundaries()
    {
        using FileStatusList control = new();
        control.Bind(() => { }, canAutoRefresh: false);

        control.FindControl<Button>("btnRefresh")!.IsVisible.Should().BeTrue();
        control.FindControl<MenuItem>("tsmiRefreshOnFormFocus")!.IsVisible.Should().BeFalse();
        control.FindControl<Separator>("sepToolbar")!.IsVisible.Should().BeFalse();

        control.Bind(() => { }, isFileTreeMode: true);

        control.FindControl<StackPanel>("Toolbar")!.IsVisible.Should().BeFalse();
        control.FindControl<TextBlock>("lblSplitter")!.Height.Should().Be(1);

        using FileStatusList autoRefreshControl = new();
        autoRefreshControl.Bind(() => { }, canAutoRefresh: true);
        autoRefreshControl.FindControl<MenuItem>("tsmiRefreshOnFormFocus")!.IsVisible.Should().BeTrue();
        autoRefreshControl.FindControl<Separator>("sepToolbar")!.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FileStatusList_should_show_the_collapse_button_when_revision_groups_are_rendered()
    {
        FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());

        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "First", [new GitItemStatus("first.cs") { IsChanged = true }]),
            new FileStatusWithDescription(null, revision, "Second", [new GitItemStatus("second.cs") { IsChanged = true }]),
        ],
        isFileTreeMode: false);

        control.FindControl<Button>("btnCollapseGroups")!.IsVisible.Should().BeTrue();
    }

    private static string? ReadLabelText(TextBlock label) => label.Text ?? label.Inlines?.Text;
}
