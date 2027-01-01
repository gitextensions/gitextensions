using System.ComponentModel.Design;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.LeftPanel;
using GitUI.Properties;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FileStatusListTests
{
    [Test]
    public void Saving_revision_files_should_recreate_only_directories_below_the_common_parent()
    {
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        string root = repository.Module.WorkingDir;
        string target = Path.Join(root, "export");
        IGitModule module = Substitute.For<IGitModule>();
        RevisionDiffController controller = new(() => module, new FullPathResolver(() => root));
        FileStatusItem first = new(default, new(ObjectId.Random()), new("src/first.txt"));
        FileStatusItem second = new(default, new(ObjectId.Random()), new("src/sub/second.txt"));

        controller.SaveFiles([first, second], directory =>
        {
            Path.TrimEndingDirectorySeparator(directory).Should().Be(Path.Join(root, "src"));
            return target;
        });

        Directory.Exists(Path.Join(target, "sub")).Should().BeTrue();
        module.Received(1).SaveBlobAs(Path.Join(target, "first.txt"), $"{first.SecondRevision.Guid}:\"src/first.txt\"");
        module.Received(1).SaveBlobAs(Path.Join(target, "sub", "second.txt"), $"{second.SecondRevision.Guid}:\"src/sub/second.txt\"");
    }

    [AvaloniaTest]
    public void File_status_context_menu_should_use_the_original_icons_and_staging_emphasis()
    {
        using FileStatusList control = new();
        ContextMenu menu = control.FindControl<ListBox>("lstFiles")!.ContextMenu!;
        MenuItem[] entries = [.. menu.Items.OfType<MenuItem>()];
        (string Name, IImage Source)[] commands =
        [
            ("tsmiResetFileTo", Images.ResetWorkingDirChanges),
            ("tsmiOpenWithDifftool", Images.Diff),
            ("tsmiOpenWorkingDirectoryFile", Images.EditFile),
            ("tsmiFileHistory", Images.FileHistory),
            ("tsmiBlame", Images.Blame),
            ("tsmiAddFileToGitIgnore", Images.AddToGitIgnore),
        ];

        foreach ((string name, IImage source) in commands)
        {
            MenuItem item = entries.Single(entry => entry.Name == name);
            Image icon = item.Icon.Should().BeOfType<Image>().Subject;
            icon.Source.Should().BeSameAs(source);
        }

        MenuItem rename = entries.Single(entry => entry.Name == "tsmiMove");
        rename.Icon.Should().BeOfType<Image>().Subject.Source.Should().NotBeNull();

        control.BindContextMenu(() => { }, canAutoRefresh: true, stage: null, unstage: null);
        entries.Single(entry => entry.Name == "tsmiStageFile").FontWeight.Should().Be(FontWeight.Bold);
        entries.Single(entry => entry.Name == "tsmiUnstageFile").FontWeight.Should().Be(FontWeight.Bold);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(false, false, false)]
    public void File_history_should_follow_the_context_menu_default_action(bool canOpenInFileTree, bool isSubmodule, bool bold)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.OpenSubmoduleDiffInSeparateWindow.Value = true;
        using FileStatusList control = new();
        control.BindContextMenu(blame: null, () => { }, () => { }, () => { },
            canOpenInFileTree ? _ => { } : null, getCurrentRevision: null, () => 0, getSelectedText: null, () => false);
        GitItemStatus file = new("selected.txt") { IsTracked = true, IsChanged = true, IsSubmodule = isSubmodule };
        GitRevision revision = new(ObjectId.IndexId);
        control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, [file])], isFileTreeMode: false);
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            window.Show();
            control.SelectedGitItem = file;
            control.SelectedGitItem.Should().BeSameAs(file);
            control.UpdateStatusOfMenuItems();

            control.FindControl<MenuItem>("tsmiFileHistory")!.FontWeight.Should().Be(bold ? FontWeight.Bold : FontWeight.Normal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void File_status_toolbar_should_measure_each_visible_item_at_the_native_device_pixel_size()
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList files = new() { CanUseFindInCommitFilesGitGrep = true };
        files.Bind(static () => { }, canAutoRefresh: true);
        StackPanel toolbar = files.FindControl<StackPanel>("Toolbar")!;
        Control refresh = files.FindControl<Button>("btnRefresh")!;
        Window window = new() { Width = 800, Height = 450, Content = files };
        try
        {
            window.Show();
            foreach ((double scale, int ordinaryWidth, int splitWidth, int dropdownWidth, int height) in new[]
            {
                (1.0, 23, 32, 29, 22), (1.25, 29, 39, 34, 24), (1.5, 34, 45, 42, 28), (1.0, 23, 32, 29, 22),
            })
            {
                refresh.IsVisible = false;
                window.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                VerifyItems();
                refresh.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                VerifyItems();

                void VerifyItems()
                {
                    double expectedX = 0;
                    foreach (Control item in toolbar.Children.Where(item => item.IsVisible))
                    {
                        (item.TranslatePoint(default, toolbar)!.Value.X * scale).Should().BeApproximately(expectedX, 0.01);
                        int expectedWidth = item switch
                        {
                            Separator => 6,
                            IconSplitButton => splitWidth,
                            IconDropDownButton => dropdownWidth,
                            _ => ordinaryWidth,
                        };
                        (item.Bounds.Width * scale).Should().BeApproximately(expectedWidth, 0.01);
                        (item.Bounds.Height * scale).Should().BeApproximately(item is Separator ? height + Math.Round(scale) + Math.Round(2 * scale) : height, 0.01);
                        if (item is IconSplitButton split)
                        {
                            (split.DropDownButtonBounds.Width * scale).Should().BeApproximately(Math.Round(11 * scale), 0.01);
                            (split.SplitterBounds.Width * scale).Should().BeApproximately(1, 0.01);
                            (split.DropDownButtonBounds.X * scale).Should().BeApproximately(splitWidth - Math.Round(11 * scale), 0.01);
                            Image icon = split.GetVisualDescendants().OfType<Image>().Single();
                            (icon.Bounds.Width * scale).Should().BeApproximately(Math.Round(16 * scale), 0.01);
                        }

                        expectedX += expectedWidth;
                    }
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("btnAsTree", "tsmiGroupByFilePathTree", true)]
    [TestCase("btnFindInFilesGitGrep", "tsmiFindUsingInputBox", false)]
    public void File_status_toolbar_popup_should_draw_the_original_checked_item(string ownerName, string itemName, bool hasIcon)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.FileStatusFindInFilesGitGrepTypeIndex.Value = 1;
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true };
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        SplitButton owner = control.FindControl<SplitButton>(ownerName)!;
        MenuFlyout flyout = (MenuFlyout)owner.Flyout!;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            window.Show();
            flyout.ShowAt(owner);
            Dispatcher.UIThread.RunJobs();

            MenuItem item = flyout.Items.OfType<MenuItem>().Single(entry => entry.Name == itemName);
            item.IsChecked.Should().BeTrue();
            item.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
            item.IsSelected.Should().BeFalse();
            NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(item).Should().BeFalse();
            Border frame = item.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeCheckBackground");
            frame.IsVisible.Should().BeTrue();
            (item.Icon is Image).Should().Be(hasIcon);
            if (hasIcon)
            {
                item.Icon.Should().BeOfType<Image>().Subject.Source.Should().BeSameAs(Images.FolderClosed);
            }
        }
        finally
        {
            flyout.Hide();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("btnSettings", "tsmiToolbar")]
    [TestCase("btnFindInFilesGitGrep", "tsmiFindUsingOptions")]
    public void File_status_submenus_should_keep_the_professional_renderer_and_size_their_own_rows(string buttonName, string parentName)
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { CanUseFindInCommitFilesGitGrep = true };
        control.Bind(() => { }, canAutoRefresh: true);
        Window window = new() { Width = 900, Height = 600, Content = control };
        window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = true;
        Control button = control.FindControl<Control>(buttonName)!;
        MenuFlyout menu = (MenuFlyout)(button is SplitButton split ? split.Flyout : ((DropDownButton)button).Flyout)!;
        try
        {
            window.Show();
            menu.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            MenuItem parent = menu.Items.OfType<MenuItem>().Single(item => item.Name == parentName);
            NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(parent).Should().BeFalse();
            parent.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            MenuItem[] rows = parent.Items.OfType<MenuItem>().ToArray();
            rows.Should().NotBeEmpty();
            rows[0].Bounds.Width.Should().BePositive();
            rows[0].Bounds.Height.Should().BePositive();
            NativeToolStripDropDownLayout.Group group = rows[0].GetValue(NativeFilterToolStripDropDownPanel.GroupProperty)!;
            group.Should().NotBeNull().And.NotBeSameAs(parent.GetValue(NativeFilterToolStripDropDownPanel.GroupProperty));
            rows.Should().OnlyContain(row => row.GetValue(NativeFilterToolStripDropDownPanel.GroupProperty) == group);
            rows.Should().OnlyContain(row => row.Bounds.Width == rows[0].Bounds.Width && row.Bounds.Height == rows[0].Bounds.Height);
            rows.Should().OnlyContain(row => !NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(row));

            if (button is DropDownButton)
            {
                foreach (string name in new[] { "tsmiEditGitIgnore", "tmsiEditLocallyIgnoredFiles" })
                {
                    MenuItem edit = menu.Items.OfType<MenuItem>().Single(item => item.Name == name);
                    edit.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(Images.EditGitIgnore);
                }

                MenuItem icon = rows.First(row => row.Icon is Image && row.IsChecked);
                MenuItem tick = rows.First(row => row.Icon is null && row.IsChecked);
                Part<Border>(icon, "PART_NativeCheckBackground").IsVisible.Should().BeTrue();
                Part<Border>(tick, "PART_NativeCheckBackground").IsVisible.Should().BeTrue();
                Part<ContentControl>(icon, "PART_ToggleIconPresenter").IsVisible.Should().BeFalse();
                Part<ContentControl>(icon, "PART_IconPresenter").IsVisible.Should().BeTrue();
                Part<ContentControl>(tick, "PART_ToggleIconPresenter").IsVisible.Should().BeTrue();
                Part<ContentPresenter>(tick, "PART_HeaderPresenter").TranslatePoint(default, tick)!.Value.X.Should()
                    .Be(Part<ContentPresenter>(icon, "PART_HeaderPresenter").TranslatePoint(default, icon)!.Value.X);
            }
        }
        finally
        {
            menu.Hide();
            window.Close();
        }

        static T Part<T>(MenuItem item, string name) where T : Control
            => item.GetVisualDescendants().OfType<T>().Single(part => part.Name == name && ReferenceEquals(part.TemplatedParent, item));
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("tvDiffFiles")]
    [TestCase("tvFiles")]
    public void File_tree_keyboard_range_should_extend_and_retract_from_the_original_anchor(string viewName)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus[] files = Enumerable.Range(0, 5)
            .Select(index => new GitItemStatus($"{index}.txt") { IsChanged = true, IsTracked = true }).ToArray();
        GitRevision revision = new(ObjectId.IndexId);
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode: viewName == "tvFiles");
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ItemsControl view = control.FindControl<ItemsControl>(viewName)!;
            view.IsEffectivelyVisible.Should().BeTrue();
            Point anchor = GetFileRowPoint(window, view, 1);
            window.MouseDown(anchor, MouseButton.Left);
            window.MouseUp(anchor, MouseButton.Left);
            control.SelectedGitItems.Should().Equal(files[1]);

            Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..3]);
            view.ContainerFromIndex(2)!.IsKeyboardFocusWithin.Should().BeTrue();
            Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..4]);
            Press(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..3]);
            Press(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().Equal(files[1]);
            Press(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);
            view.ContainerFromIndex(0)!.IsKeyboardFocusWithin.Should().BeTrue();

            Press(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
            control.SelectedGitItems.Should().Equal(files[1]);
            view.ContainerFromIndex(1)!.IsKeyboardFocusWithin.Should().BeTrue();

            Press(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..]);
            view.ContainerFromIndex(files.Length - 1)!.IsKeyboardFocusWithin.Should().BeTrue();
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);
            view.ContainerFromIndex(0)!.IsKeyboardFocusWithin.Should().BeTrue();
            Press(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..]);
            Press(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }

        void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physicalKey, keySymbol: null);
            window.KeyRelease(key, modifiers, physicalKey, keySymbol: null);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("tvDiffFiles")]
    [TestCase("tvFiles")]
    public void File_tree_keyboard_pages_should_move_one_viewport_with_one_row_of_overlap(string viewName)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus[] files = Enumerable.Range(0, 40)
            .Select(index => new GitItemStatus($"{index:00}.txt") { IsChanged = true, IsTracked = true }).ToArray();
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 230, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            GitRevision revision = new(ObjectId.IndexId);
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode: viewName == "tvFiles");
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TreeView view = control.FindControl<TreeView>(viewName)!;
            ScrollContentPresenter viewport = view.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            TreeViewItem first = (TreeViewItem)view.ContainerFromIndex(0)!;
            TreeViewItem second = (TreeViewItem)view.ContainerFromIndex(1)!;
            double rowHeight = second.TranslatePoint(default, first)!.Value.Y;
            int step = (int)(viewport.Bounds.Height / rowHeight) - 1;
            step.Should().BeInRange(2, files.Length / 2);

            Point start = GetFileRowPoint(window, view, 0);
            window.MouseDown(start, MouseButton.Left);
            window.MouseUp(start, MouseButton.Left);
            PressPage(Key.PageDown, PhysicalKey.PageDown, step);
            PressPage(Key.PageDown, PhysicalKey.PageDown, step * 2);
            PressPage(Key.PageUp, PhysicalKey.PageUp, step);
            PressPage(Key.PageUp, PhysicalKey.PageUp, 0);

            void PressPage(Key key, PhysicalKey physicalKey, int target)
            {
                window.KeyPress(key, RawInputModifiers.Shift, physicalKey, keySymbol: null);
                window.KeyRelease(key, RawInputModifiers.Shift, physicalKey, keySymbol: null);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                view.ContainerFromIndex(target)!.IsKeyboardFocusWithin.Should().BeTrue();
                control.SelectedGitItems.Should().BeEquivalentTo(files[..(target + 1)]);
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("lstFiles", false)]
    [TestCase("lstFiles", true)]
    [TestCase("tvDiffFiles", false)]
    [TestCase("tvDiffFiles", true)]
    [TestCase("tvFiles", false)]
    [TestCase("tvFiles", true)]
    public void File_range_drag_should_backtrack_to_the_pressed_row_and_stop_on_release(string viewName, bool reverse)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus[] files = Enumerable.Range(0, 6)
            .Select(index => new GitItemStatus($"{index}.txt") { IsChanged = true, IsTracked = true }).ToArray();
        GitRevision revision = new(ObjectId.IndexId);
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = viewName == "tvDiffFiles" ? DiffListSortType.FilePath : DiffListSortType.FilePathFlat;
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode: viewName == "tvFiles");
            window.Show();
            control.SelectedGitItems = [files[0]];
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ItemsControl view = control.FindControl<ItemsControl>(viewName)!;
            view.IsEffectivelyVisible.Should().BeTrue();
            int start = reverse ? 4 : 1;
            int end = reverse ? 1 : 4;
            Point origin = GetFileRowPoint(window, view, start);
            Point target = GetFileRowPoint(window, view, end);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            control.SelectedGitItems.Should().BeEquivalentTo(files[1..5]);
            Control targetRow = view.ContainerFromIndex(end)!;
            targetRow.IsKeyboardFocusWithin.Should().BeTrue();

            window.MouseMove(origin, RawInputModifiers.LeftMouseButton);
            control.SelectedGitItems.Should().Equal(files[start]);
            window.MouseUp(origin, MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.None);
            control.SelectedGitItems.Should().Equal(files[start]);

            window.MouseDown(target, MouseButton.Left, RawInputModifiers.Control);
            window.MouseMove(new Point(target.X, view.TranslatePoint(default, window)!.Value.Y + view.Bounds.Height - 5),
                RawInputModifiers.LeftMouseButton | RawInputModifiers.Control);
            window.MouseUp(target, MouseButton.Left, RawInputModifiers.Control);
            control.SelectedGitItems.Should().BeEquivalentTo(files[end..].Append(files[start]).Distinct());

            Point anchor = GetFileRowPoint(window, view, 0);
            Point shiftStart = GetFileRowPoint(window, view, 2);
            Point shiftEnd = GetFileRowPoint(window, view, 4);
            window.MouseDown(anchor, MouseButton.Left);
            window.MouseUp(anchor, MouseButton.Left);
            window.MouseDown(shiftStart, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(shiftEnd, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..5]);
            window.MouseMove(shiftStart, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            window.MouseUp(shiftStart, MouseButton.Left, RawInputModifiers.Shift);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..3]);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void File_tree_range_drag_should_skip_collapsed_children_and_end_at_the_last_shown_row(bool isFileTreeMode)
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        string[] paths = ["a.txt", "folder/b.txt", "folder/c.txt", "z.txt"];
        GitItemStatus[] files = paths.Select(path => new GitItemStatus(path) { IsChanged = true, IsTracked = true }).ToArray();
        GitRevision revision = new(ObjectId.IndexId);
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode);
            window.Show();
            control.SelectedGitItems = [files[3]];
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TreeView view = control.FindControl<TreeView>(isFileTreeMode ? "tvFiles" : "tvDiffFiles")!;
            view.IsEffectivelyVisible.Should().BeTrue();
            TreeViewItem[] rows = Enumerable.Range(0, view.Items.Count).Select(index => (TreeViewItem)view.ContainerFromIndex(index)!).ToArray();
            TreeViewItem folder = rows.Single(row => row.Items.Count == 2);
            ToggleButton chevron = folder.GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => button.TemplatedParent == folder && button.Name == "PART_ExpandCollapseChevron");
            chevron.IsVisible.Should().Be(isFileTreeMode, "the native diff tree has no root expander");
            if (folder.IsExpanded)
            {
                Control clickTarget = isFileTreeMode ? chevron : folder.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(presenter => presenter.TemplatedParent == folder && presenter.Name == "PART_HeaderPresenter");
                Point center = clickTarget.TranslatePoint(new Rect(clickTarget.Bounds.Size).Center, window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                if (!isFileTreeMode)
                {
                    window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
                    window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
                }

                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            folder.IsExpanded.Should().BeFalse();
            if (!isFileTreeMode)
            {
                window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
                window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
                folder.IsExpanded.Should().BeTrue();
                window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
                window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, keySymbol: null);
                folder.IsExpanded.Should().BeFalse();
                ((DiffTreeNode)folder.DataContext!).IsExpanded.Should().BeFalse();
                window.UpdateLayout();

                Point lastShown = GetFileRowPoint(window, view, rows.Length - 1);
                window.MouseMove(lastShown);
                window.MouseDown(lastShown, MouseButton.Left);
                window.MouseUp(lastShown, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                control.SelectedGitItems.Should().Equal(files[3]);
            }

            Point origin = GetFileRowPoint(window, view, 0);
            Point below = new(origin.X, window.ClientSize.Height + 10);
            window.MouseMove(origin);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseMove(below, RawInputModifiers.LeftMouseButton);
            window.MouseUp(below, MouseButton.Left);
            TreeViewItem[] selected = rows.Where(row => row.IsSelected).ToArray();
            selected.Should().Contain(folder);
            control.SelectedGitItems.Should().BeEquivalentTo(new[] { files[0], files[3] });
            selected.Last().IsKeyboardFocusWithin.Should().BeTrue();
            folder.IsExpanded.Should().BeFalse();
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Dragging_a_selected_file_row_should_offer_the_existing_group_for_file_drop()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, repository.Module));
        GitItemStatus[] files = [new("a.txt"), new("b.txt"), new("c.txt")];
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        List<string> dragPaths = [];
        storage.TryGetFileFromPathAsync(Arg.Any<Uri>()).Returns(call =>
        {
            dragPaths.Add(call.Arg<Uri>().LocalPath);
            return Task.FromResult<IStorageFile?>(null);
        });
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        using FileStatusList control = new() { UICommandsSource = source, SelectionMode = SelectionMode.Multiple };
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            GitRevision revision = new(ObjectId.IndexId);
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode: false);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBox view = control.FindControl<ListBox>("lstFiles")!;
            Point first = GetFileRowPoint(window, view, 0);
            Point second = GetFileRowPoint(window, view, 1);
            Point third = GetFileRowPoint(window, view, 2);
            window.MouseDown(first, MouseButton.Left);
            window.MouseUp(first, MouseButton.Left);
            window.MouseDown(second, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(second, MouseButton.Left, RawInputModifiers.Control);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);

            window.MouseDown(second, MouseButton.Left);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);
            window.MouseMove(third, RawInputModifiers.LeftMouseButton);
            window.MouseUp(third, MouseButton.Left);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            dragPaths.Should().BeEquivalentTo(files[..2].Select(file => Path.Combine(repository.Module.WorkingDir, file.Name)));
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);

            window.MouseDown(second, MouseButton.Left);
            control.SelectedGitItems.Should().BeEquivalentTo(files[..2]);
            window.MouseUp(second, MouseButton.Left);
            control.SelectedGitItems.Should().Equal(files[1]);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    private static Point GetFileRowPoint(Window window, ItemsControl view, int index)
    {
        Control row = view.ContainerFromIndex(index)!;
        Control hit = row is TreeViewItem
            ? row.GetVisualDescendants().OfType<ContentPresenter>()
                .First(presenter => presenter.Name == "PART_HeaderPresenter")
            : row;
        return hit.TranslatePoint(new Point(hit.Bounds.Width / 2, hit.Bounds.Height / 2), window)!.Value;
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("lstFiles", true)]
    [TestCase("lstFiles", false)]
    [TestCase("tvDiffFiles", true)]
    [TestCase("tvDiffFiles", false)]
    [TestCase("tvFiles", true)]
    [TestCase("tvFiles", false)]
    public void File_status_pointer_actions_should_keep_selected_rows_and_require_a_row_for_activation(string viewName, bool rightClick)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus first = new("a.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("b.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus third = new("c.txt") { IsChanged = true, IsTracked = true };
        using Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
        GitRevision revision = new(ObjectId.IndexId);
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        Window window = new() { Width = 600, Height = 360, Content = control };
        int actions = 0;
        control.DoubleClick += (_, _) => actions++;
        try
        {
            DiffListSortService.Instance.DiffListSorting = viewName == "tvDiffFiles" ? DiffListSortType.FilePath : DiffListSortType.FilePathFlat;
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, [first, second, third])], isFileTreeMode: viewName == "tvFiles");
            window.Show();
            control.SelectedGitItems = [first, second];
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ItemsControl view = control.FindControl<ItemsControl>(viewName)!;
            view.IsEffectivelyVisible.Should().BeTrue();
            Control thirdRow = GetRow(view, 2);
            if (rightClick)
            {
                Control selectedRow = GetRow(view, 1);
                RaiseRightPress(selectedRow);
                control.SelectedGitItems.Should().Equal(first, second);
                selectedRow.IsKeyboardFocusWithin.Should().BeTrue();

                RaiseRightPress(thirdRow);
                control.SelectedGitItems.Should().Equal(third);
                return;
            }

            control.SelectedGitItems = [third];
            RaiseDoubleTap(view, new Point(20, view.Bounds.Height - 10));
            actions.Should().Be(0);
            control.SelectedGitItems.Should().Equal(third);

            RaiseDoubleTap(thirdRow, new Point(20, 10));
            actions.Should().Be(1);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }

        static Control GetRow(ItemsControl view, int index) => view switch
        {
            ListBox list => list.ContainerFromItem(list.Items[index]!)!,
            TreeView tree => tree.TreeContainerFromItem(tree.Items[index]!)!,
            _ => throw new InvalidOperationException("Unexpected File Status viewport."),
        };

        void RaiseRightPress(Control source)
        {
            Point inWindow = source.TranslatePoint(new Point(20, 10), window)!.Value;
            PointerPointProperties properties = new(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
            source.RaiseEvent(new PointerPressedEventArgs(source, pointer, window, inWindow, 1, properties, KeyModifiers.None));
        }

        void RaiseDoubleTap(Control source, Point position)
        {
            Point inWindow = source.TranslatePoint(position, window)!.Value;
            PointerPointProperties properties = new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
            PointerReleasedEventArgs released = new(source, pointer, window, inWindow, 1, properties, KeyModifiers.None, MouseButton.Left);
            source.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, released));
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_should_report_throttled_notification_errors_and_keep_processing(bool useFilter)
    {
        using FileStatusList control = new();
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [first, second]);
        Window window = new() { Width = 720, Height = 360, Content = control };
        InvalidOperationException expected = new("A file status subscriber failed.");
        List<Exception> reported = [];
        List<Exception> unhandled = [];
        TaskCompletionSource firstNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource nextNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        int notifications = 0;

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (!useFilter)
            {
                control.SelectFileOrFolder(RelativePath.From(first.Name)).Should().BeTrue();
            }

            WinFormsShims.Application.ThreadException += Report;
            Dispatcher.UIThread.UnhandledException += ReportUnhandled;
            if (useFilter)
            {
                control.FilterChanged += OnChanged;
            }
            else
            {
                control.SelectedIndexChanged += OnChanged;
            }

            ChangeSelectionOrFilter(firstRequest: true);
            await firstNotification.Task.WaitAsync(deadline.Token);
            reported.Should().ContainSingle().Which.Should().BeSameAs(expected);
            unhandled.Should().BeEmpty();

            ChangeSelectionOrFilter(firstRequest: false);
            await nextNotification.Task.WaitAsync(deadline.Token);
            reported.Should().ContainSingle();
            if (useFilter)
            {
                control.GitItemFilteredStatuses.Should().Equal(first);
            }
            else
            {
                control.SelectedGitItem.Should().BeSameAs(first);
            }
        }
        finally
        {
            control.FilterChanged -= OnChanged;
            control.SelectedIndexChanged -= OnChanged;
            WinFormsShims.Application.ThreadException -= Report;
            Dispatcher.UIThread.UnhandledException -= ReportUnhandled;
            window.Close();
        }

        return;

        void ChangeSelectionOrFilter(bool firstRequest)
        {
            if (useFilter)
            {
                TextBox editor = control.FindControl<ComboBox>("cboFilterComboBox")!
                    .GetVisualDescendants().OfType<TextBox>().Single(textBox => textBox.Name == "PART_EditableTextBox");
                editor.Focus().Should().BeTrue();
                editor.SelectAll();
                window.KeyTextInput(firstRequest ? "second" : "first");
                return;
            }

            GitItemStatus item = firstRequest ? second : first;
            TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
            Control row = tree.IsEffectivelyVisible
                ? tree.GetVisualDescendants().OfType<TreeViewItem>()
                    .Single(row => row.DataContext is DiffTreeNode node && node.Item?.Item == item)
                : control.FindControl<ListBox>("lstFiles")!.GetVisualDescendants().OfType<ListBoxItem>()
                    .Single(row => row.DataContext is FileStatusItem status && status.Item == item);
            Point point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            control.SelectedGitItem.Should().BeSameAs(item);
        }

        void OnChanged(object? sender, EventArgs e)
        {
            if (++notifications == 1)
            {
                firstNotification.TrySetResult();
                throw expected;
            }

            nextNotification.TrySetResult();
        }

        void Report(object? sender, ThreadExceptionEventArgs e)
        {
            reported.Add(e.Exception);
        }

        void ReportUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (ReferenceEquals(e.Exception, expected))
            {
                unhandled.Add(e.Exception);
                e.Handled = true;
            }
        }
    }

    [AvaloniaTest]
    public async Task FileStatusList_should_remember_a_typed_empty_filter_without_recording_programmatic_changes()
    {
        using FileStatusList control = new();
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [first, second]);
        Window window = new() { Width = 720, Height = 360, Content = control };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
            string[] initialHistory = [.. filter.Items.OfType<string>()];
            control.SetFilter("second");
            control.SetFilter(string.Empty);
            filter.Items.OfType<string>().Should().Equal(initialHistory);

            TextBox editor = filter.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            control.FilterChanged += (_, _) => applied.TrySetResult();
            window.KeyTextInput("first");
            await applied.Task.WaitAsync(deadline.Token);
            filter.Items.OfType<string>().First().Should().Be("first");
            control.GitItemFilteredStatuses.Should().Equal(first);

            applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.SelectAll();
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
            window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
            await applied.Task.WaitAsync(deadline.Token);
            filter.Items.OfType<string>().Take(2).Should().Equal(string.Empty, "first");
            control.GitItemFilteredStatuses.Should().Equal(first, second);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_publish_data_and_filter_changes_from_the_original_operations()
    {
        using FileStatusList control = new();
        List<string> notifications = [];
        control.DataSourceChanged += (_, _) => notifications.Add(nameof(control.DataSourceChanged));
        control.FilterChanged += (_, _) => notifications.Add(nameof(control.FilterChanged));
        GitItemStatus item = new("tracked.txt") { IsChanged = true, IsTracked = true };

        control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);

        control.GitItemStatuses.Should().Equal(item);
        notifications.Should().Equal(nameof(control.DataSourceChanged));
        notifications.Clear();

        control.SetFilter("nomatch");

        control.GitItemFilteredStatuses.Should().BeEmpty();
        notifications.Should().Equal(nameof(control.DataSourceChanged), nameof(control.FilterChanged));
        notifications.Clear();

        control.ClearDiffs();

        control.GitItemStatuses.Should().BeEmpty();
        control.SelectedGitItems.Should().BeEmpty();
        notifications.Should().Equal(nameof(control.DataSourceChanged));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_publish_each_entry_when_focus_leaves_and_returns(bool byMouse)
    {
        using FileStatusList control = new();
        GitItemStatus item = new("tracked.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);
        Button outside = new() { Content = "Outside the file list" };
        Grid content = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        content.Children.Add(outside);
        content.Children.Add(control);
        Grid.SetRow(control, 1);
        Window window = new() { Width = 720, Height = 360, Content = content };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            outside.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            List<bool> enterOrigins = [];
            control.Enter += (_, e) => enterOrigins.Add(e.ByMouse);

            control.Focus();
            control.IsKeyboardFocusWithin.Should().BeTrue();
            enterOrigins.Should().Equal(false);

            control.FindControl<Control>("btnSettings")!.Focus().Should().BeTrue();
            enterOrigins.Should().Equal(false);

            outside.Focus().Should().BeTrue();
            control.IsKeyboardFocusWithin.Should().BeFalse();
            if (byMouse)
            {
                TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
                Control row = tree.IsEffectivelyVisible
                    ? tree.GetVisualDescendants().OfType<TreeViewItem>()
                        .Single(row => row.DataContext is DiffTreeNode node && node.Item?.Item.Name == item.Name)
                    : control.FindControl<ListBox>("lstFiles")!.GetVisualDescendants().OfType<ListBoxItem>()
                        .Single(row => row.DataContext is FileStatusItem status && status.Item.Name == item.Name);
                Point point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            }
            else
            {
                control.Focus();
            }

            control.IsKeyboardFocusWithin.Should().BeTrue();
            enterOrigins.Should().Equal(false, byMouse);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_preserve_a_programmatically_supplied_filename_expression()
    {
        const string workingDir = "/repository/";
        const string expression = workingDir + "tracked.txt";
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(workingDir);
        module.IsValidGitWorkingDir().Returns(true);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus item = new("tracked.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);

        ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
        control.SetFilter(expression);

        filter.Text.Should().Be(expression);
        control.GitItemFilteredStatuses.Should().BeEmpty();

        control.SetFilter("tracked");

        filter.Text.Should().Be("tracked");
        control.GitItemFilteredStatuses.Should().Equal(item);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_typed_path_should_only_remove_the_current_working_directory_prefix(bool useOtherCase)
    {
        using GitModuleTestHelper repository = new("case-sensitive-filter");
        const string fileName = "tracked.txt";
        string directory = Path.TrimEndingDirectorySeparator(repository.Module.WorkingDir);
        string otherDirectory = Path.Combine(repository.TemporaryPath, Path.GetFileName(directory).ToUpperInvariant());
        if (useOtherCase && !OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(otherDirectory);
            File.WriteAllText(Path.Combine(otherDirectory, fileName), "another directory");
        }

        File.WriteAllText(Path.Combine(directory, fileName), "the working directory");
        string expression = Path.Combine(useOtherCase ? otherDirectory : directory, fileName);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        commands.GetService(typeof(ResourceManager.IHotkeySettingsLoader)).Returns(Substitute.For<ResourceManager.IHotkeySettingsLoader>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus item = new(fileName) { IsChanged = true, IsTracked = true };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [item]);
        Window window = new() { Width = 720, Height = 360, Content = control };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
            TextBox editor = filter.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            control.FilterChanged += (_, _) => applied.TrySetResult();

            window.KeyTextInput(expression);
            await applied.Task.WaitAsync(deadline.Token);

            bool belongsToRepository = !useOtherCase || OperatingSystem.IsWindows();
            filter.Text.Should().Be(belongsToRepository ? fileName : expression);
            control.GitItemFilteredStatuses.Should().Equal(belongsToRepository ? [item] : []);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void SetDiffs_should_cancel_the_previous_synchronous_revision_load()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { UICommandsSource = source };
        ObjectId parent = ObjectId.Random();
        GitRevision revision = new(ObjectId.Random()) { ParentIds = [parent] };
        GitItemStatus item = new("tracked.txt") { IsChanged = true, IsTracked = true };
        CancellationToken previousLoad = default;
        module.GetDiffFilesWithSubmodulesStatus(parent, revision.ObjectId, parent, true, Arg.Any<UntrackedFilesMode>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                previousLoad = call.Arg<CancellationToken>();
                return [item];
            });

        control.SetDiffs([revision]);

        control.GitItemStatuses.Should().Equal(item);
        previousLoad.CanBeCanceled.Should().BeTrue();
        previousLoad.IsCancellationRequested.Should().BeFalse();

        control.SetDiffs([]);

        previousLoad.IsCancellationRequested.Should().BeTrue();
        control.GitItemStatuses.Should().BeEmpty();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, "#C8FFC8", "#FFC8C8")]
    [TestCase(true, "#009500", "#950000")]
    public async Task FileStatusList_should_filter_names_and_old_names_and_retain_results_for_invalid_regex(
        bool dark, string activeColor, string invalidColor)
    {
        using AppSettingsTestScope settings = new();
        Application application = Application.Current!;
        ThemeVariant? originalVariant = application.RequestedThemeVariant;
        using FileStatusList control = new();
        GitItemStatus renamed = new("src/new-name.cs")
        {
            IsRenamed = true,
            IsTracked = true,
            OldName = "legacy/old-name.cs",
            RenameCopyPercentage = "100",
        };
        GitItemStatus documentation = new("docs/readme.md") { IsChanged = true, IsTracked = true };
        GitItemStatus rangeDiff = new("range-diff") { IsRangeDiff = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [renamed, documentation, rangeDiff]);
        ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
        Window window = new()
        {
            Width = 720,
            Height = 360,
            Content = control,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
            AppSettings.ThemeVariations = ThemeVariations.None;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            control.SetFilter("old-name");
            control.GitItemFilteredStatuses.Count.Should().Be(2, "the renamed file matches its old name and range-diff markers stay visible");
            control.GitItemFilteredStatuses.Should().Equal(renamed, rangeDiff);
            filter.Classes.Should().Contain("file-filter-active");
            TextBox editor = filter.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(activeColor));

            window.MouseMove(new Point(300, 220), RawInputModifiers.None);
            await TypeInvalidFilterAsync(window, filter);

            control.GitItemFilteredStatuses.Count.Should().Be(2, "an invalid expression keeps the last valid result");
            control.GitItemFilteredStatuses.Should().Equal(renamed, rangeDiff);
            filter.Classes.Should().Contain("file-filter-invalid");
            editor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(invalidColor));
            ToolTip.GetTip(filter).Should().BeNull();
            TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
            filter.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToolTip.IsOpenProperty && ToolTip.GetIsOpen(filter))
                {
                    opened.TrySetResult();
                }
            };

            Point filterPoint = filter.TranslatePoint(new Point(12, filter.Bounds.Height / 2), window)!.Value;
            window.MouseMove(filterPoint, RawInputModifiers.None);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
            ToolTip tooltip = ToolTip.GetTip(filter).Should().BeOfType<ToolTip>().Which;
            Dispatcher.UIThread.RunJobs();
            tooltip.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)
                .Should().Contain("RegEx").And.Contain(text => !string.IsNullOrEmpty(text) && text != "RegEx");
            tooltip.GetVisualDescendants().OfType<Image>().Should().Contain(icon => icon.Source == Images.StatusBadgeError);
            ToolTip.GetShowDelay(filter).Should().Be(100);

            control.SetFilter(string.Empty);
            control.GitItemFilteredStatuses.Count.Should().Be(3);
            control.GitItemFilteredStatuses.Should().Equal(documentation, renamed, rangeDiff);
            filter.Classes.Should().NotContain("file-filter-active");
            filter.Classes.Should().NotContain("file-filter-invalid");
            ToolTip.GetIsOpen(filter).Should().BeFalse();
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant = originalVariant;
        }
    }

    [AvaloniaTest]
    public async Task FileStatusList_should_expire_the_regex_error_tooltip_while_hover_remains()
    {
        using FileStatusList control = new();
        GitItemStatus file = new("tracked.txt") { IsTracked = true, IsChanged = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [file]);
        ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
        Window window = new() { Width = 720, Height = 360, Content = control };
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<TimeSpan> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Stopwatch visibleTime = new();
        filter.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToolTip.IsOpenProperty)
            {
                if (ToolTip.GetIsOpen(filter))
                {
                    visibleTime.Restart();
                    opened.TrySetResult();
                }
                else
                {
                    closed.TrySetResult(visibleTime.Elapsed);
                }
            }
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.MouseMove(new Point(300, 220), RawInputModifiers.None);
            await TypeInvalidFilterAsync(window, filter);
            Point filterPoint = filter.TranslatePoint(new Point(12, filter.Bounds.Height / 2), window)!.Value;
            window.MouseMove(filterPoint, RawInputModifiers.None);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));

            TimeSpan duration = await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            duration.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900));
            ToolTip.GetIsOpen(filter).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task TypeInvalidFilterAsync(Window window, ComboBox filter)
    {
        TextBox editor = filter.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
        editor.Focus().Should().BeTrue();
        editor.SelectAll();
        window.KeyTextInput("[");
        using CancellationTokenSource filterTimeout = new(TimeSpan.FromSeconds(5));
        while (!filter.Classes.Contains("file-filter-invalid"))
        {
            await Task.Delay(10, filterTimeout.Token);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_use_the_active_culture_for_filter_case_matching()
    {
        using FileStatusList control = new();
        GitItemStatus lowercase = new("index.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus uppercase = new("INDEX.md") { IsChanged = true, IsTracked = true };
        GitItemStatus dotted = new("İNDEX.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus dotless = new("ındex.log") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [lowercase, uppercase, dotted, dotless]);
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            control.SetFilter(@"^index\.");

            control.GitItemFilteredStatuses.Should().BeEquivalentTo([lowercase, dotted]);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_use_the_process_timeout_for_file_filtering()
    {
        const string pattern = @"\.cs$";
        using FileStatusList control = new();
        GitItemStatus matching = new("tracked.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus remaining = new("readme.md") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [matching, remaining]);

        control.SetFilter(pattern);

        control.GitItemFilteredStatuses.Should().Equal(matching);
        Regex sourceFilter = new(pattern, RegexOptions.IgnoreCase);
        control.GetTestAccessor().Filter!.MatchTimeout.Should().Be(sourceFilter.MatchTimeout);
    }

    [AvaloniaTest]
    public void FileStatusList_should_report_an_invalid_programmatic_filter_to_its_caller()
    {
        using FileStatusList control = new();
        GitItemStatus matching = new("tracked.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus remaining = new("readme.md") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [matching, remaining]);
        control.SetFilter(@"\.cs$");
        Action applyInvalid = () => control.SetFilter("[");

        applyInvalid.Should().Throw<ArgumentException>();
        control.GitItemFilteredStatuses.Should().Equal(matching);
        ComboBox filter = control.FindControl<ComboBox>("cboFilterComboBox")!;
        filter.Classes.Should().Contain("file-filter-invalid");
        ToolTip.GetTip(filter).Should().BeNull();
    }

    [AvaloniaTest]
    public void FileStatusList_should_clear_the_filter_without_taking_focus()
    {
        using FileStatusList control = new();
        GitItemStatus matching = new("tracked.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus remaining = new("readme.md") { IsChanged = true, IsTracked = true };
        control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [matching, remaining]);
        control.SetFilter(@"\.cs$");
        Button outside = new() { Content = "Outside the file list" };
        Grid content = new() { RowDefinitions = new RowDefinitions("Auto,*") };
        content.Children.Add(outside);
        content.Children.Add(control);
        Grid.SetRow(control, 1);
        Window window = new() { Width = 720, Height = 360, Content = content };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            outside.Focus().Should().BeTrue();
            Button clearFilter = control.FindControl<Button>("DeleteFilterButton")!;
            clearFilter.IsEffectivelyVisible.Should().BeTrue();
            Point point = clearFilter.TranslatePoint(new Point(clearFilter.Bounds.Width / 2, clearFilter.Bounds.Height / 2), window)!.Value;

            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            outside.IsFocused.Should().BeTrue();
            clearFilter.IsVisible.Should().BeFalse();
            control.GitItemFilteredStatuses.Should().BeEquivalentTo([matching, remaining]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_filter_should_restore_only_previous_matches_or_select_the_single_remaining_file()
    {
        using AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
        try
        {
            FileStatusList control = new();
            GitItemStatus previous = new("old.cs") { IsTracked = true };
            GitItemStatus first = new("match-first.cs") { IsTracked = true };
            GitItemStatus second = new("match-second.cs") { IsTracked = true };
            control.SetDiffs(null, new GitRevision(ObjectId.Random()), [previous, first, second]);
            control.SelectFileOrFolder(RelativePath.From(previous.Name)).Should().BeTrue();

            control.SetFilter("^match");
            control.GitItemFilteredStatuses.Should().Equal(first, second);
            control.HasSelection.Should().BeFalse();

            control.SetFilter("^match-first");
            control.GitItemFilteredStatuses.Should().ContainSingle().Which.Should().BeSameAs(first);
            control.SelectedGitItem.Should().BeSameAs(first);

            control.SetFilter("^match");
            control.SelectedGitItem.Should().BeSameAs(first);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_apply_filename_only_filtering_like_the_original()
    {
        TruncatePathMethod original = AppSettings.TruncatePathMethod;
        try
        {
            FileStatusList control = new();
            GitItemStatus item = new("directory/match.cs") { IsChanged = true, IsTracked = true };
            control.SetDiffs(null, new GitRevision(ObjectId.IndexId), [item]);

            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.FileNameOnly;
            control.SetFilter("directory");
            control.GitItemFilteredStatuses.Count.Should().Be(0);
            control.SetFilter("match");
            control.GitItemFilteredStatuses.Count.Should().Be(1);

            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.TrimStart;
            control.SetFilter("directory");
            control.GitItemFilteredStatuses.Count.Should().Be(1);
        }
        finally
        {
            AppSettings.TruncatePathMethod.Value = original;
        }
    }

    [AvaloniaTest]
    public async Task FileStatusList_should_throttle_selection_changes_and_restore_focus_enter_contract()
    {
        FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [first, second]);
        ListBox fileList = control.FindControl<ListBox>("lstFiles")!;
        TextBox before = new();
        Window window = new()
        {
            Width = 320,
            Height = 200,
            Content = new StackPanel { Children = { before, control } },
        };
        int selectionChanges = 0;
        List<bool> enterRoutes = [];
        control.SelectedIndexChanged += (_, _) => selectionChanges++;
        control.Enter += (_, e) => enterRoutes.Add(e.ByMouse);

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(TimeSpan.FromMilliseconds(FileStatusList.SelectedIndexChangeThrottleDuration.TotalMilliseconds * 2));
            Dispatcher.UIThread.RunJobs();
            selectionChanges = 0;

            fileList.SelectedIndex = 1;
            fileList.SelectedIndex = 0;
            selectionChanges.Should().Be(0);

            await Task.Delay(TimeSpan.FromMilliseconds(FileStatusList.SelectedIndexChangeThrottleDuration.TotalMilliseconds * 2));
            Dispatcher.UIThread.RunJobs();
            selectionChanges.Should().Be(1);

            before.Focus();
            Dispatcher.UIThread.RunJobs();
            control.Focus();
            Dispatcher.UIThread.RunJobs();

            enterRoutes.Should().Equal(false);
            control.Focused.Should().BeTrue();
            control.FocusedItem.Should().Be(control.SelectedItem);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_restore_original_selection_contract_and_first_group_scope()
    {
        FileStatusList control = new() { GroupByRevision = true, SelectionMode = SelectionMode.Multiple };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "First", [first]),
            new FileStatusWithDescription(null, revision, "Second", [second]),
        ],
        isFileTreeMode: false);

        control.SelectFileOrFolder(RelativePath.From(second.Name), firstGroupOnly: true).Should().BeFalse();
        control.SelectFileOrFolder(RelativePath.From(second.Name)).Should().BeTrue();
        control.SelectedItem.Should().NotBeNull();
        control.SelectedItem!.Item.Should().BeSameAs(second);

        control.SelectedGitItems = [first];
        control.SelectedGitItems.Should().Equal(first);
        control.SelectedItem!.Item.Should().BeSameAs(first);

        control.SetSelectionFilter("second").Should().Be(1);
        control.SelectedGitItems.Should().Equal(second);
        control.SetSelectionFilter("missing").Should().Be(0);
        control.SelectedGitItems.Should().BeEmpty();
    }

    [AvaloniaTest]
    [TestCase(new[] { 0, 1 }, 2, false)]
    [TestCase(new[] { 0, 1 }, 2, true)]
    [TestCase(new[] { 3 }, 0, false)]
    [TestCase(new int[] { }, 0, false)]
    public void FileStatusList_should_restore_the_first_unselected_file_after_the_selection_or_wrap(int[] selected, int next, bool isFileTreeMode)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus[] files =
        [
            new("a.txt") { IsChanged = true, IsTracked = true },
            new("b.txt") { IsChanged = true, IsTracked = true },
            new("c.txt") { IsChanged = true, IsTracked = true },
            new("d.txt") { IsChanged = true, IsTracked = true },
        ];
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            GitRevision revision = new(ObjectId.IndexId);
            control.SetDiffs([new FileStatusWithDescription(null, revision, string.Empty, files)], isFileTreeMode);
            control.AllItems.Select(item => item.Item).Should().Equal(files);
            control.SelectedGitItems = [.. selected.Select(index => files[index])];
            control.SelectedGitItems.Should().Equal(selected.Select(index => files[index]));

            control.StoreNextItemToSelect();
            control.SelectedGitItems = [];
            control.SelectStoredNextItem();

            control.SelectedGitItems.Should().Equal(files[next]);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_restore_the_first_file_after_a_selected_non_file_group()
    {
        using FileStatusList control = new() { GroupByRevision = true, SelectionMode = SelectionMode.Multiple };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true };
        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "First", [first]),
            new FileStatusWithDescription(null, revision, "Second", [second]),
        ],
        isFileTreeMode: false);
        TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
        DiffTreeNode group = tree.Items[1].Should().BeOfType<DiffTreeNode>().Which;
        group.IsGroupHeader.Should().BeTrue();
        group.Item.Should().BeNull();
        tree.SelectedItem = group;
        tree.SelectedItem.Should().BeSameAs(group);

        control.StoreNextItemToSelect();
        control.SelectedGitItems = [];
        control.SelectStoredNextItem();

        control.SelectedGitItems.Should().Equal(second);
    }

    [AvaloniaTest]
    public void FileStatusList_should_preserve_children_while_delaying_visual_expansion()
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { GroupByRevision = true };
        Window window = new() { Content = control, Width = 650, Height = 400 };
        TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
        ContextMenu menu = tree.ContextMenu!;
        GitItemStatus file = new("one/two/three.txt") { IsChanged = true, IsTracked = true };
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;

        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
            window.Show();
            control.SetDiffs(null, new GitRevision(ObjectId.Random()), [file]);
            window.UpdateLayout();
            TreeViewItem group = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            DiffTreeNode node = group.DataContext.Should().BeOfType<DiffTreeNode>().Which;
            DiffTreeNode[] children = Flatten(node).ToArray();
            children.Length.Should().BeGreaterThan(2);
            children.Where(child => child.Children.Count > 0).Should().OnlyContain(child => child.IsExpanded);

            Control header = group.GetVisualDescendants().OfType<Control>()
                .Single(item => item.Name == "PART_HeaderPresenter" && item.FindAncestorOfType<TreeViewItem>() == group);
            Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            MenuItem collapse = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "C_ollapse all");
            collapse.IsVisible.Should().BeTrue();
            collapse.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            node.IsExpanded.Should().BeFalse();

            group.Focus().Should().BeTrue();
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            group.IsExpanded.Should().BeTrue();
            group.IsKeyboardFocusWithin.Should().BeTrue();
            group.GetVisualDescendants().OfType<TreeViewItem>().Where(item => item.IsEffectivelyVisible)
                .Should().ContainSingle().Which.IsExpanded.Should().BeFalse();
            Flatten(node).Should().Equal(children);
            control.GitItemStatuses.Should().Equal(file);
        }
        finally
        {
            menu.Close();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_focus_the_last_expanded_group_after_a_tree_menu_action(bool selectFiles)
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        Window window = new() { Width = 660, Height = 380, Content = control };
        TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
        ContextMenu menu = tree.ContextMenu!;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus firstFile = new("first/one.cs") { IsTracked = true, IsChanged = true };
        GitItemStatus secondFile = new("second/two.cs") { IsTracked = true, IsChanged = true };

        try
        {
            window.Show();
            control.SetDiffs(
                [
                    new FileStatusWithDescription(null, revision, "First", [firstFile]),
                    new FileStatusWithDescription(null, revision, "Second", [secondFile]),
                ],
                isFileTreeMode: false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TreeViewItem first = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            TreeViewItem second = tree.ContainerFromIndex(1).Should().BeOfType<TreeViewItem>().Which;
            tree.SelectedItems!.Clear();
            tree.SelectedItems.Add(first.DataContext!);
            tree.SelectedItems.Add(second.DataContext!);
            first.Focus().Should().BeTrue();

            Control header = first.GetVisualDescendants().OfType<Control>()
                .Single(item => item.Name == "PART_HeaderPresenter" && item.FindAncestorOfType<TreeViewItem>() == first);
            Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            menu.IsOpen.Should().BeTrue();
            tree.SelectedItems!.Cast<object>().Should().Equal(first.DataContext!, second.DataContext!);
            string caption = selectFiles ? "S_elect all" : "E_xpand all";
            MenuItem action = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == caption);
            action.IsVisible.Should().BeTrue();
            action.Focus().Should().BeTrue();
            TopLevel menuWindow = TopLevel.GetTopLevel(action).Should().BeAssignableTo<TopLevel>().Which;
            menuWindow.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeFalse();

            first.IsExpanded.Should().BeTrue();
            second.IsExpanded.Should().BeTrue();
            if (selectFiles)
            {
                control.SelectedGitItems.Should().BeEquivalentTo([firstFile, secondFile]);
            }
            else
            {
                tree.SelectedItems!.Cast<object>().Should().Equal(first.DataContext!, second.DataContext!);
            }

            second.IsFocused.Should().BeTrue("the original tree moves its caret to the last expanded group");
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_collapse_root_folders_from_the_keyboard_caret()
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        Window window = new() { Width = 660, Height = 380, Content = control };
        TreeView tree = control.FindControl<TreeView>("tvFiles")!;
        ContextMenu menu = tree.ContextMenu!;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus firstFile = new("first/one.cs") { IsTracked = true, IsChanged = true };
        GitItemStatus secondFile = new("second/two.cs") { IsTracked = true, IsChanged = true };
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;

        try
        {
            window.Show();
            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Files", [firstFile, secondFile])],
                isFileTreeMode: true);
            FileTreeNode first = tree.Items.Cast<FileTreeNode>().Single(node => node.Name == "first");
            FileTreeNode second = tree.Items.Cast<FileTreeNode>().Single(node => node.Name == "second");
            first.IsExpanded = second.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            FileTreeNode firstLeaf = first.Children.Should().ContainSingle().Which;
            FileTreeNode secondLeaf = second.Children.Should().ContainSingle().Which;
            tree.SelectedItem = firstLeaf;
            TreeViewItem caret = tree.TreeContainerFromItem(secondLeaf).Should().BeOfType<TreeViewItem>().Which;
            caret.Focus().Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(firstLeaf);

            window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();
            MenuItem action = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "Collap_se root folders");
            action.IsVisible.Should().BeTrue();
            action.Focus().Should().BeTrue();
            TopLevel menuWindow = TopLevel.GetTopLevel(action).Should().BeAssignableTo<TopLevel>().Which;
            menuWindow.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeFalse();

            first.IsExpanded.Should().BeFalse();
            second.IsExpanded.Should().BeFalse();
            tree.SelectedItem.Should().BeSameAs(second);
            tree.TreeContainerFromItem(second).Should().BeOfType<TreeViewItem>().Which.IsFocused.Should().BeTrue();
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FileStatusList_should_reuse_the_associated_and_missing_icons_on_the_correct_rows_after_refresh()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        string known = $".known-{Guid.NewGuid():N}";
        string missing = $".missing-{Guid.NewGuid():N}";
        GitRevision revision = new(ObjectId.Random());
        using FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        TreeView tree = control.FindControl<TreeView>("tvFiles")!;
        WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
        WinFormsShims.IIconExtractor extractor = Substitute.For<WinFormsShims.IIconExtractor>();
        TaskCompletionSource requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IImage icon = Images.StatusBadgeSuccess;
        extractor.Extract(Arg.Any<string>()).Returns(call =>
        {
            string path = call.Arg<string>();
            string extension = Path.GetExtension(path);
            if (extension == missing)
            {
                requested.TrySetResult();
                return null;
            }

            return extension == known ? new WinFormsShims.Icon { PlatformIcon = icon } : previous?.Extract(path);
        });
        WinFormsShims.ShimHost.IconExtractor = extractor;
        try
        {
            window.Show();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            await RefreshAsync("a", "z");
            await RefreshAsync("z", "a");
            extractor.Received(1).Extract(Arg.Is<string>(path => Path.GetExtension(path) == known));
            extractor.Received(1).Extract(Arg.Is<string>(path => Path.GetExtension(path) == missing));

            async Task RefreshAsync(string first, string second)
            {
                GitItemStatus[] files =
                [
                    new(first + known) { IsTracked = true },
                    new(second + missing) { IsTracked = true },
                    new("second" + missing) { IsTracked = true },
                ];
                control.SetDiffs([new FileStatusWithDescription(null, revision, "Files", files)], isFileTreeMode: true);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                await requested.Task.WaitAsync(timeout.Token);
                FileTreeNode[] nodes = [.. tree.Items.Cast<FileTreeNode>()];
                nodes.Should().HaveCount(3);
                foreach (FileTreeNode node in nodes)
                {
                    Image image = tree.TreeContainerFromItem(node).Should().BeOfType<TreeViewItem>().Which.GetVisualDescendants().OfType<Image>().Single();
                    IImage expected = Path.GetExtension(node.Name) == known ? icon : Images.File;
                    while (!ReferenceEquals(image.Source, expected))
                    {
                        await Task.Delay(10, timeout.Token);
                    }

                    image.Source.Should().BeSameAs(expected);
                }
            }
        }
        finally
        {
            window.Close();
            WinFormsShims.ShimHost.IconExtractor = previous;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task File_tree_should_request_associated_icons_when_a_folder_is_expanded()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        string extension = $".parity-{Guid.NewGuid():N}";
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus[] files = [.. Enumerable.Range(0, 12).Select(index => new GitItemStatus($"folder/file-{index:D2}{extension}") { IsTracked = true })];
        using FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        TreeView tree = control.FindControl<TreeView>("tvFiles")!;
        WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
        WinFormsShims.IIconExtractor extractor = Substitute.For<WinFormsShims.IIconExtractor>();
        TaskCompletionSource<string> requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IImage icon = Images.StatusBadgeSuccess;
        extractor.Extract(Arg.Any<string>()).Returns(call =>
        {
            string path = call.Arg<string>();
            if (Path.GetExtension(path) != extension)
            {
                return previous?.Extract(path);
            }

            requested.TrySetResult(path);
            return new WinFormsShims.Icon { PlatformIcon = icon };
        });
        WinFormsShims.ShimHost.IconExtractor = extractor;
        try
        {
            control.SetDiffs([new FileStatusWithDescription(null, revision, "Files", files)], isFileTreeMode: true);
            FileTreeNode folder = tree.Items.Cast<FileTreeNode>().Should().ContainSingle().Which;
            folder.IsExpanded = false;
            FileTreeNode file = folder.Children[0];
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            tree.TreeContainerFromItem(file).Should().BeNull();
            requested.Task.IsCompleted.Should().BeFalse();
            TreeViewItem owner = tree.TreeContainerFromItem(folder).Should().BeOfType<TreeViewItem>().Which;
            owner.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            string requestedPath = await requested.Task.WaitAsync(timeout.Token);
            requestedPath.Should().EndWith(extension);
            Image[] images = [.. folder.Children.Take(2).Select(child => tree.TreeContainerFromItem(child)
                .Should().BeOfType<TreeViewItem>().Which.GetVisualDescendants().OfType<Image>().Single())];
            while (images.Any(image => !ReferenceEquals(image.Source, icon)))
            {
                await Task.Delay(10, timeout.Token);
            }

            images.Should().OnlyContain(image => ReferenceEquals(image.Source, icon));
            extractor.Received(1).Extract(Arg.Is<string>(path => Path.GetExtension(path) == extension));
        }
        finally
        {
            window.Close();
            WinFormsShims.ShimHost.IconExtractor = previous;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_leave_the_single_file_unchanged_when_there_is_no_caret()
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus file = new("only.cs") { IsTracked = true, IsChanged = true };
        control.SetDiffs(null, new GitRevision(ObjectId.Random()), [file]);
        control.ClearSelected();

        control.AllItems.Should().ContainSingle();
        control.SelectedItem.Should().BeNull();
        control.SelectNextItem(backwards: true, loop: true).Should().BeNull();
        control.SelectedGitItems.Should().BeEmpty();
    }

    [AvaloniaTest]
    [TestCase(false, false, false, "second/two.cs")]
    [TestCase(true, true, false, null)]
    [TestCase(true, true, true, "second/two.cs")]
    [TestCase(true, false, false, "first/one.cs")]
    public void FileStatusList_should_navigate_from_the_selected_revision_group(bool backwards, bool firstGroup, bool wrap, string? expected)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitRevision revision = new(ObjectId.Random());
        control.SetDiffs(
            [
                new FileStatusWithDescription(null, revision, "First", [new GitItemStatus("first/one.cs") { IsTracked = true }]),
                new FileStatusWithDescription(null, revision, "Second", [new GitItemStatus("second/two.cs") { IsTracked = true }]),
            ],
            isFileTreeMode: false);
        TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
        object? group = tree.Items[firstGroup ? 0 : 1];
        tree.SelectedItem = group;

        FileStatusItem? selected = control.SelectNextItem(backwards, wrap);

        (selected?.Item.Name).Should().Be(expected);
        if (expected is null)
        {
            tree.SelectedItem.Should().BeSameAs(group);
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FileStatusList_should_move_from_the_real_caret_even_when_the_selected_file_is_elsewhere(bool flat, bool leaveFilePane)
    {
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        TextBox editor = new();
        DockPanel.SetDock(editor, Dock.Bottom);
        DockPanel panel = new() { Children = { editor, control } };
        Window window = new() { Width = 660, Height = 380, Content = panel };
        TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
        ListBox list = control.FindControl<ListBox>("lstFiles")!;
        ItemsControl view = flat ? list : tree;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus firstFile = new("first.cs") { IsTracked = true };
        GitItemStatus secondFile = new("second.cs") { IsTracked = true };
        GitItemStatus thirdFile = new("third.cs") { IsTracked = true };
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;

        try
        {
            DiffListSortService.Instance.DiffListSorting = flat ? DiffListSortType.FilePathFlat : DiffListSortType.FilePath;
            window.Show();
            if (flat)
            {
                control.SetDiffs(null, revision, [firstFile, secondFile, thirdFile]);
            }
            else
            {
                control.SetDiffs(
                    [
                        new FileStatusWithDescription(null, revision, "First", [firstFile]),
                        new FileStatusWithDescription(null, revision, "Second", [secondFile]),
                        new FileStatusWithDescription(null, revision, "Third", [thirdFile]),
                    ],
                    isFileTreeMode: false);
            }

            control.SelectFileOrFolder(RelativePath.From(firstFile.Name)).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Control third = view.ContainerFromIndex(2).Should().BeAssignableTo<Control>().Which;
            third.Focus().Should().BeTrue();
            (control.SelectedItem?.Item.Name).Should().Be(firstFile.Name);
            if (leaveFilePane)
            {
                editor.Focus().Should().BeTrue();
                view.IsKeyboardFocusWithin.Should().BeFalse();
            }

            (control.SelectNextItem(backwards: true, loop: false)?.Item.Name).Should().Be(secondFile.Name);
            Dispatcher.UIThread.RunJobs();
            if (leaveFilePane)
            {
                editor.IsFocused.Should().BeTrue();
            }
            else
            {
                Control? current = flat ? list.ContainerFromItem(list.SelectedItem!) : tree.TreeContainerFromItem(tree.SelectedItem!);
                current.Should().BeAssignableTo<Control>().Which.IsFocused.Should().BeTrue();
            }

            (control.SelectNextItem(backwards: false, loop: false)?.Item.Name).Should().Be(thirdFile.Name);
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_expose_multi_selection_and_invoke_only_bound_context_actions()
    {
        FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus first = new("first.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree };
        GitItemStatus second = new("second.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [first, second]);
        MenuItem stage = control.FindControl<MenuItem>("tsmiStageFile")!;
        Window window = new() { Width = 320, Height = 180, Content = control };
        int stageCalls = 0;
        control.BindContextMenu(() => { }, canAutoRefresh: true, () => stageCalls++, unstage: null);

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            diffTree.SelectedItems!.Clear();
            diffTree.SelectedItems.Add(diffTree.Items[0]!);
            diffTree.SelectedItems.Add(diffTree.Items[1]!);

            control.SelectedGitItems.Should().Equal(first, second);
            TreeViewItem row = diffTree.ContainerFromIndex(1).Should().BeOfType<TreeViewItem>().Which;
            Control header = row.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_HeaderPresenter");
            Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            diffTree.ContextMenu!.IsOpen.Should().BeTrue();
            control.SelectedGitItems.Should().Equal(first, second);
            stage.IsVisible.Should().BeTrue();
            stage.IsEnabled.Should().BeTrue();
            control.FindControl<MenuItem>("tsmiUnstageFile")!.IsVisible.Should().BeFalse();
            control.FindControl<MenuItem>("tsmiCherryPickChanges")!.IsVisible.Should().BeFalse();

            stage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            stageCalls.Should().Be(1);
        }
        finally
        {
            control.FindControl<ContextMenu>("ItemContextMenu")!.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_reset_the_paths_displayed_in_the_confirmation(bool changesSelection)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-reset-selection");
        GitModule module = repository.Module;
        const string selectedName = "file[1].txt";
        const string otherName = "file1.txt";
        string selectedPath = repository.CreateRepoFile("", selectedName, "selected baseline");
        string otherPath = repository.CreateRepoFile("", otherName, "other baseline");
        module.GitExecutable.RunCommand("--literal-pathspecs add -- file[1].txt file1.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
        File.WriteAllText(selectedPath, "selected change");
        File.WriteAllText(otherPath, "other change");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        int confirmations = 0;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((candidate, _) =>
        {
            if (candidate is FormResetChanges reset)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    confirmations++;
                    if (changesSelection)
                    {
                        control.SelectedGitItem = changes.Single(change => change.Name == otherName);
                    }

                    reset.FindControl<Button>("btnReset")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.Background);
            }
        });

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = changes.Single(change => change.Name == selectedName);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>("tsmiResetFileToParent")!;
            action.IsEnabled.Should().BeTrue();
            action.IsVisible.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            confirmations.Should().Be(1);
            File.ReadAllText(selectedPath).Should().Be("selected baseline");
            File.ReadAllText(otherPath).Should().Be("other change");
            module.GitExecutable.GetOutput("diff --cached --name-only -z").Should().BeEmpty();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FileStatusList_should_reset_each_selected_group_to_its_own_parent()
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-reset-group");
        GitModule module = repository.Module;
        string first = repository.CreateRepoFile("first.txt", "first version one");
        string second = repository.CreateRepoFile("second.txt", "second version one");
        module.GitExecutable.RunCommand("add -- first.txt second.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m version-one").Should().BeTrue();
        GitRevision versionOne = new(module.GetCurrentCheckout());
        File.WriteAllText(first, "first version two");
        File.WriteAllText(second, "second version two");
        module.GitExecutable.RunCommand("commit --quiet -am version-two").Should().BeTrue();
        GitRevision versionTwo = new(module.GetCurrentCheckout());
        File.WriteAllText(first, "first draft");
        File.WriteAllText(second, "second draft");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source, GroupByRevision = true };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        GitRevision modified = new(ObjectId.WorkTreeId);
        control.SetDiffs(
            [
                new FileStatusWithDescription(versionOne, modified, "First version", [changes.Single(change => change.Name == "first.txt")]),
                new FileStatusWithDescription(versionTwo, modified, "Second version", [changes.Single(change => change.Name == "second.txt")]),
            ],
            isFileTreeMode: false);
        Window window = new() { Width = 360, Height = 240, Content = control };
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((candidate, _) =>
        {
            if (candidate is FormResetChanges reset)
            {
                Dispatcher.UIThread.Post(() => reset.FindControl<Button>("btnReset")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }
        });

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectAll();
            control.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo("first.txt", "second.txt");
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>("tsmiResetFileToParent")!;
            action.IsEnabled.Should().BeTrue();
            action.IsVisible.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            File.ReadAllText(first).Should().Be("first version one");
            File.ReadAllText(second).Should().Be("second version two");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_ignore_only_the_selected_literal_path(bool localExclude)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-ignore-literal-path");
        GitModule module = repository.Module;
        const string selectedName = "file[1].txt";
        const string otherName = "file1.txt";
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        repository.CreateRepoFile("", selectedName, "selected file");
        repository.CreateRepoFile("", otherName, "other file");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        control.SetDiffs(new GitRevision(module.GetCurrentCheckout()), new GitRevision(ObjectId.WorkTreeId), changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        string? openedPattern = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((candidate, _) =>
        {
            if (candidate is FormAddToGitIgnore ignoreDialog)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    openedPattern = ignoreDialog.FindControl<TextBox>("FilePattern")!.Text;
                    ignoreDialog.FindControl<Button>("AddToIgnore")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.Background);
            }
        });

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = changes.Single(change => change.Name == selectedName);
            control.UpdateStatusOfMenuItems();
            MenuItem menu = control.FindControl<MenuItem>(localExclude ? "tsmiAddFileToGitInfoExclude" : "tsmiAddFileToGitIgnore")!;
            menu.IsEnabled.Should().BeTrue();
            menu.IsVisible.Should().BeTrue();

            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            openedPattern.Should().NotBeNull();
            module.GitExecutable.GetOutput("check-ignore -- file[1].txt file1.txt").Trim().Should().Be(selectedName);
            openedPattern.Should().Be(@"/file\[1\].txt");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FileStatusList_should_stop_tracking_only_the_selected_literal_path()
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-stop-tracking-literal");
        GitModule module = repository.Module;
        const string selectedName = "file[1].txt";
        const string otherName = "file1.txt";
        repository.CreateRepoFile("", selectedName, "selected");
        repository.CreateRepoFile("", otherName, "other");
        module.GitExecutable.RunCommand("--literal-pathspecs add -- file[1].txt file1.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
        File.AppendAllText(Path.Combine(module.WorkingDir, selectedName), " change");
        File.AppendAllText(Path.Combine(module.WorkingDir, otherName), " change");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        control.SetDiffs(new GitRevision(module.GetCurrentCheckout()), new GitRevision(ObjectId.WorkTreeId), changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = changes.Single(change => change.Name == selectedName);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>("tsmiStopTracking")!;
            action.IsEnabled.Should().BeTrue();
            action.IsVisible.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            module.GitExecutable.GetOutput("ls-files -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(otherName);
            File.ReadAllText(Path.Combine(module.WorkingDir, selectedName)).Should().Be("selected change");
            File.ReadAllText(Path.Combine(module.WorkingDir, otherName)).Should().Be("other change");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Platform("Linux")]
    public void FileStatusList_should_reject_an_ignore_path_containing_a_line_break()
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-ignore-line-break");
        GitModule module = repository.Module;
        const string selectedName = "file\nother.txt";
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        repository.CreateRepoFile("", selectedName, "selected file");
        repository.CreateRepoFile("", "other.txt", "other file");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        control.SetDiffs(new GitRevision(module.GetCurrentCheckout()), new GitRevision(ObjectId.WorkTreeId), changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        bool ignoreEditorOpened = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((candidate, _) =>
        {
            if (candidate is FormAddToGitIgnore ignoreDialog)
            {
                ignoreEditorOpened = true;
                Dispatcher.UIThread.Post(ignoreDialog.Close, DispatcherPriority.Background);
            }
        });
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = changes.Single(change => change.Name == selectedName);
            control.UpdateStatusOfMenuItems();
            MenuItem menu = control.FindControl<MenuItem>("tsmiAddFileToGitIgnore")!;
            menu.IsEnabled.Should().BeTrue();
            menu.IsVisible.Should().BeTrue();

            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            ignoreEditorOpened.Should().BeFalse();
            File.Exists(Path.Combine(module.WorkingDir, ".gitignore")).Should().BeFalse();
            messages.Received(1).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Is<string>(text => text.Contains("line breaks", StringComparison.Ordinal)),
                Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Platform("Linux")]
    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void FileStatusList_should_change_only_the_literal_path_selected_in_the_index_menu(bool stage, bool deleted)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-stage-literal-path");
        GitModule module = repository.Module;
        const string selected = @"path\file.txt";
        const string other = "path/file.txt";
        string selectedPath = repository.CreateRepoFile(selected, "selected baseline");
        string otherPath = repository.CreateRepoFile("path", "file.txt", "other baseline");
        module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tracked-paths").Should().BeTrue();
        File.WriteAllText(otherPath, "other change");
        if (deleted)
        {
            File.Delete(selectedPath);
        }
        else
        {
            File.WriteAllText(selectedPath, "selected change");
        }

        if (!stage)
        {
            module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        }

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        GitRevision first = new(stage ? ObjectId.IndexId : module.GetCurrentCheckout());
        GitRevision second = new(stage ? ObjectId.WorkTreeId : ObjectId.IndexId);
        control.SetDiffs(first, second, changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            GitItemStatus selectedStatus = changes.Single(change => change.Name == selected);
            selectedStatus.IsDeleted.Should().Be(deleted);
            control.SelectedGitItem = selectedStatus;
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>(stage ? "tsmiStageFile" : "tsmiUnstageFile")!;
            action.IsEnabled.Should().BeTrue();
            action.IsVisible.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            module.GitExecutable.GetOutput("diff --cached --name-only -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(stage ? selected : other);
            module.GitExecutable.GetOutput("diff --name-only -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(stage ? other : selected);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_should_clear_skip_worktree_after_the_preview_finishes(bool cancelPreview)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-skip-preview-action");
        GitModule module = repository.Module;
        const string fileName = "tracked.txt";
        string file = repository.CreateRepoFile(fileName, "baseline");
        module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tracked-file").Should().BeTrue();
        module.GitExecutable.RunCommand("update-index --skip-worktree -- tracked.txt").Should().BeTrue();
        File.WriteAllText(file, "draft");
        GitItemStatus flagged = GitIndexPaths.ReadIndexFlags(
            module, excludeAssumeUnchangedFiles: true, excludeSkipWorktreeFiles: false, CancellationToken.None).Single();

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [flagged]);
        Window window = new() { Width = 360, Height = 240, Content = control };
        using CancellationTokenSource previewCancellation = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource previewStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string?>? previewResult = null;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = flagged;
            control.UpdateStatusOfMenuItems();
            MenuItem clear = control.FindControl<MenuItem>("tsmiSkipWorktree")!;
            clear.IsChecked.Should().BeTrue();

            Task<string?> preview = GitIndexPaths.ReadSkippedWorktreeFileAsync(module, flagged, () =>
            {
                TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
                previewResult = result;
                previewStarted.SetResult();
                return result.Task;
            }, previewCancellation.Token);
            await previewStarted.Task.WaitAsync(deadline.Token);
            TaskCompletionSource<string?> resultReady = previewResult
                ?? throw new AssertionException("The preview did not open its result channel.");
            module.GitExecutable.GetOutput("ls-files -v").Trim().Should().Be("H tracked.txt");

            clear.IsChecked = false;
            clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (cancelPreview)
            {
                await previewCancellation.CancelAsync();
                resultReady.SetCanceled(previewCancellation.Token);
                try
                {
                    await preview;
                }
                catch (OperationCanceledException)
                {
                }

                preview.IsCanceled.Should().BeTrue();
            }
            else
            {
                resultReady.SetResult("patch text");
                (await preview).Should().Be("patch text");
            }

            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            module.GitExecutable.GetOutput("ls-files -v").Trim().Should().Be("H tracked.txt");
            File.ReadAllText(file).Should().Be("draft");
        }
        finally
        {
            previewResult?.TrySetResult(null);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FileStatusList_should_show_the_literal_name_of_a_skip_worktree_entry()
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-skip-worktree-name");
        GitModule module = repository.Module;
        const string fileName = "entrée.txt";
        repository.CreateRepoFile(fileName, "tracked file");
        module.SetSetting("core.quotepath", "true");
        module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tracked-path").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-index --skip-worktree -- {fileName.Quote()}").Should().BeTrue();

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        Window window = new() { Width = 360, Height = 240, Content = control };
        try
        {
            window.Show();
            control.FindControl<MenuItem>("tsmiShowSkipWorktreeFiles")!.IsChecked = true;
            GitRevision worktree = new(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] };

            await control.SetDiffsAsync([worktree], module.GetCurrentCheckout(), CancellationToken.None);

            control.GitItemStatuses.Should().ContainSingle(item => item.IsSkipWorktree).Which.Name.Should().Be(fileName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Platform("Linux")]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_should_update_index_flags_only_for_the_selected_literal_path(bool skipWorktree)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new("file-status-index-flags-literal-path");
        GitModule module = repository.Module;
        const string selected = @"path\file.txt";
        const string other = "path/file.txt";
        string selectedPath = repository.CreateRepoFile(selected, "selected baseline");
        string otherPath = repository.CreateRepoFile("path", "file.txt", "other baseline");
        module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tracked-paths").Should().BeTrue();
        File.WriteAllText(selectedPath, "selected draft");
        File.WriteAllText(otherPath, "other draft");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus[] changes = [.. module.GetAllChangedFiles()];
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), changes);
        Window window = new() { Width = 360, Height = 240, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = changes.Single(change => change.Name == selected);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>(skipWorktree ? "tsmiSkipWorktree" : "tsmiAssumeUnchanged")!;
            action.IsVisible.Should().BeTrue();
            action.IsEnabled.Should().BeTrue();

            action.IsChecked = true;
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            string flag = skipWorktree ? "S" : "h";
            module.GitExecutable.GetOutput("ls-files -v -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().BeEquivalentTo($"{flag} {selected}", $"H {other}");

            GitItemStatus flagged = GitIndexPaths.ReadIndexFlags(
                module, excludeAssumeUnchangedFiles: skipWorktree, excludeSkipWorktreeFiles: !skipWorktree, CancellationToken.None).Single();
            flagged.Name.Should().Be(selected);
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [flagged]);
            control.SelectedGitItem = flagged;
            control.UpdateStatusOfMenuItems();
            action.IsChecked.Should().BeTrue();
            action.IsChecked = false;
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            module.GitExecutable.GetOutput("ls-files -v -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().BeEquivalentTo($"H {selected}", $"H {other}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FileStatusList_should_open_only_existing_worktree_files_and_report_a_missing_submodule()
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        const string name = "worktree file.txt";
        repository.CreateRepoFile("", name, "worktree text");
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, repository.Module));
        using FileStatusList control = new() { UICommandsSource = source };
        Window window = new() { Width = 360, Height = 240, Content = control };
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo messageField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        object? previousMessages = messageField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>()).Returns(true);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItems.Should().BeEmpty();
            control.FindControl<MenuItem>("tsmiOpenInVisualStudio")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            shell.ReceivedCalls().Should().BeEmpty();

            GitItemStatus file = new(name) { IsTracked = true };
            GitItemStatus missing = new("absent-submodule") { IsSubmodule = true, IsTracked = true };
            control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [file, missing]);
            control.SelectedGitItem = file;
            MenuItem open = control.FindControl<MenuItem>("tsmiOpenWorkingDirectoryFile")!;
            open.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            shell.Received(1).TryLaunch(Path.Join(repository.Module.WorkingDir, name), WinFormsShims.OsShellLaunchKind.Open);

            control.SelectedGitItem = missing;
            open.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            shell.ReceivedCalls().Should().ContainSingle();
            await control.OpenSubmoduleAsync();
            messages.Received(1).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Is<string?>(text => text != null && text.Contains(missing.Name, StringComparison.Ordinal)),
                Arg.Any<string?>(), Arg.Any<WinFormsShims.MessageBoxButtons>(), Arg.Any<WinFormsShims.MessageBoxIcon>(),
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
        }
        finally
        {
            shellField.SetValue(null, previousShell);
            messageField.SetValue(null, previousMessages);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FileStatusList_should_keep_the_neighbor_staged_when_unstaging_or_deleting_a_literal_path(bool delete, bool directory)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        const string selectedName = "file[1].txt";
        const string otherName = "file1.txt";
        repository.Module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        if (directory)
        {
            Directory.CreateDirectory(Path.Join(repository.Module.WorkingDir, selectedName));
            repository.CreateRepoFile(selectedName, "child.txt", "inside selected directory");
        }
        else
        {
            repository.CreateRepoFile("", selectedName, "selected file");
        }

        repository.CreateRepoFile("", otherName, "other file");
        repository.Module.GitExecutable.RunCommand("--literal-pathspecs add -- file[1].txt file1.txt").Should().BeTrue();

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, repository.Module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus selected = new(selectedName) { IsNew = true, Staged = StagedStatus.Index };
        GitItemStatus other = new(otherName) { IsNew = true, Staged = StagedStatus.Index };
        control.SetDiffs(new GitRevision(repository.Module.GetCurrentCheckout()), new GitRevision(ObjectId.IndexId), [selected, other]);
        Window window = new() { Width = 360, Height = 240, Content = control };
        FieldInfo messageHostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = messageHostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                WinFormsShims.MessageBoxButtons.YesNo, Arg.Any<WinFormsShims.MessageBoxIcon>(), Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(WinFormsShims.DialogResult.Yes);

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = selected;
            control.SelectedGitItems.Should().Equal(selected);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>(delete ? "tsmiDeleteFile" : "tsmiUnstageFile")!;
            action.IsVisible.Should().BeTrue();
            action.IsEnabled.Should().BeTrue();

            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            repository.Module.GitExecutable.GetOutput("diff --cached --name-only -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(otherName);
            File.Exists(Path.Combine(repository.Module.WorkingDir, selectedName)).Should().Be(!delete);
            Directory.Exists(Path.Combine(repository.Module.WorkingDir, selectedName)).Should().BeFalse();
            File.ReadAllText(Path.Combine(repository.Module.WorkingDir, otherName)).Should().Be("other file");
        }
        finally
        {
            messageHostField.SetValue(null, previousHost);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void FileStatusList_should_keep_a_directory_that_replaces_a_confirmed_file(bool staged)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        const string name = "reviewed.txt";
        IGitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        repository.CreateRepoFile("", name, "reviewed file");
        if (staged)
        {
            module.GitExecutable.RunCommand("add -- reviewed.txt").Should().BeTrue();
        }

        string repositoryDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(module.WorkingDir));
        string selectedPath = Path.GetFullPath(Path.Combine(repositoryDir, name));
        Path.GetDirectoryName(selectedPath).Should().Be(repositoryDir);
        string unreviewed = Path.Combine(selectedPath, "new-content.txt");
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus item = new(name) { IsNew = true, Staged = staged ? StagedStatus.Index : StagedStatus.WorkTree };
        GitRevision head = new(module.GetCurrentCheckout());
        GitRevision index = new(ObjectId.IndexId);
        control.SetDiffs(staged ? head : index, staged ? index : new GitRevision(ObjectId.WorkTreeId), [item]);
        Window window = new() { Width = 360, Height = 240, Content = control };
        FieldInfo messageHostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = messageHostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Warning, Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(_ =>
            {
                File.Delete(selectedPath);
                Directory.CreateDirectory(selectedPath);
                File.WriteAllText(unreviewed, "unreviewed contents");
                return WinFormsShims.DialogResult.Yes;
            });
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = item;
            control.SelectedGitItems.Should().Equal(item);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>("tsmiDeleteFile")!;
            action.IsVisible.Should().BeTrue();
            action.IsEnabled.Should().BeTrue();
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            File.Exists(unreviewed).Should().BeTrue();
            File.ReadAllText(unreviewed).Should().Be("unreviewed contents");
            module.GitExecutable.GetOutput("diff --cached --name-only -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(staged ? [name] : Array.Empty<string>());
            messages.Received(1).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Is<string?>(text => text != null && text.Contains(selectedPath, StringComparison.Ordinal)),
                Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
        }
        finally
        {
            messageHostField.SetValue(null, previousHost);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("dash")]
    [TestCase("selection")]
    [TestCase("retry")]
    public void FileStatusList_should_move_the_reviewed_file_through_the_native_prompt(string scenario)
    {
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        IGitModule module = repository.Module;
        string oldName = scenario == "dash" ? "-old.txt" : "old.txt";
        string newName = scenario == "dash" ? "-new.txt" : "renamed.txt";
        const string existing = "already-there.txt";
        module.SetSetting("core.hooksPath", Path.Combine(module.WorkingDir, "unused-hooks"));
        repository.CreateRepoFile("", oldName, "approved file");
        repository.CreateRepoFile("", existing, "existing destination");
        module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
        string sourcePath = Path.Combine(module.WorkingDir, oldName);
        File.AppendAllText(sourcePath, " updated");

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, module));
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus item = new(oldName) { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [item]);
        using InitializedTestForm window = new() { Width = 360, Height = 240, Content = control };
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = host.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        List<string?> prompts = [];
        List<string?> titles = [];
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<GitUI.ScriptsEngine.SimplePrompt>((prompt, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                TextBox text = prompt.FindControl<TextBox>("txtUserInput")!;
                titles.Add(prompt.Title);
                prompts.Add(text.Text);
                if (scenario == "selection")
                {
                    control.SelectedGitItem = null;
                }

                if (prompts.Count > (scenario == "retry" ? 2 : 1))
                {
                    prompt.Close();
                    return;
                }

                text.Text = scenario == "retry" && prompts.Count == 1 ? existing : newName;
                prompt.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = item;
            control.SelectedGitItems.Should().Equal(item);
            control.UpdateStatusOfMenuItems();
            MenuItem action = control.FindControl<MenuItem>("tsmiMove")!;
            action.IsVisible.Should().BeTrue();
            action.IsEnabled.Should().BeTrue();
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            string[] expectedPrompts = scenario == "retry" ? [oldName, existing] : [oldName];
            prompts.Should().Equal(expectedPrompts);
            titles.Should().Equal(Enumerable.Repeat("Rename / move", expectedPrompts.Length));
            messages.Received(scenario == "retry" ? 1 : 0).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
            File.Exists(sourcePath).Should().BeFalse();
            File.ReadAllText(Path.Combine(module.WorkingDir, newName)).Should().Be("approved file updated");
            File.ReadAllText(Path.Combine(module.WorkingDir, existing)).Should().Be("existing destination");
            module.GitExecutable.GetOutput("ls-files -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().BeEquivalentTo(existing, newName);
        }
        finally
        {
            host.SetValue(null, previousHost);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("revision")]
    [TestCase("index")]
    [TestCase("worktree")]
    public async Task FileStatusList_should_scope_the_save_shortcut_to_exportable_files(string revision)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(Task.FromResult<IStorageFile?>(null));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, repository.Module));
        using FileStatusList control = new() { UICommandsSource = source };
        ObjectId selectedId = revision switch
        {
            "index" => ObjectId.IndexId,
            "worktree" => ObjectId.WorkTreeId,
            _ => ObjectId.Random(),
        };
        GitItemStatus file = new("selected.txt") { IsTracked = true, IsChanged = true };
        control.SetDiffs(null, new GitRevision(selectedId), [file]);
        Window window = new() { Width = 640, Height = 360, Content = control };
        bool reachedParent = false;
        window.KeyDown += (_, e) => reachedParent |= e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem = file;
            control.Focus();
            Dispatcher.UIThread.RunJobs();
            control.IsKeyboardFocusWithin.Should().BeTrue();

            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
            window.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            reachedParent.Should().Be(selectedId.IsArtificial, "FormCommit owns Ctrl+S for Stage All");
            await storage.Received(selectedId.IsArtificial ? 0 : 1).SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>());
            control.FindControl<ContextMenu>("ItemContextMenu")!.IsOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false, null)]
    [TestCase(false, true, null)]
    [TestCase(true, true, null)]
    [TestCase(false, true, "detached")]
    [TestCase(true, true, "detached")]
    [TestCase(false, true, "repository")]
    [TestCase(true, true, "repository")]
    public async Task FileStatusList_should_preserve_exports_when_a_selected_revision_has_no_blob(bool multiple, bool existing, string? pickerChange)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        using GitModuleTestHelper? replacement = pickerChange == "repository" ? new(nameof(FileStatusListTests)) : null;
        const string deletedName = "deleted.txt";
        const string keptName = "nested space/empty [1].txt";
        repository.CreateRepoFile("", deletedName, "before deletion");
        repository.CreateRepoFile("nested space", "empty [1].txt", "");
        repository.Module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        repository.Module.GitExecutable.RunCommand("commit --quiet -m original").Should().BeTrue();
        GitRevision first = new(repository.Module.GetCurrentCheckout());
        repository.Module.GitExecutable.RunCommand("rm -- deleted.txt").Should().BeTrue();
        repository.Module.GitExecutable.RunCommand("commit --quiet -m delete-file").Should().BeTrue();
        GitRevision second = new(repository.Module.GetCurrentCheckout());

        string destination = Path.Combine(repository.Module.WorkingDir, "export");
        Directory.CreateDirectory(destination);
        string deletedOutput = Path.Combine(destination, deletedName);
        if (existing)
        {
            File.WriteAllText(deletedOutput, "prior export");
        }

        string keptOutput = Path.Combine(destination, keptName);
        if (multiple && pickerChange is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keptOutput)!);
            File.WriteAllText(keptOutput, "prior retained export");
        }

        Window? pickerOwner = null;
        IGitUICommands? replacementCommands = null;
        IGitUICommands? currentCommands = null;
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFolder outputFolder = Substitute.For<IStorageFolder>();
        outputFolder.Path.Returns(new Uri(destination));
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(uri =>
            Path.TrimEndingDirectorySeparator(uri.LocalPath) == destination)).Returns(outputFolder);
        storage.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(_ =>
        {
            ApplyPickerChange();
            return Task.FromResult<IReadOnlyList<IStorageFolder>>([outputFolder]);
        });
        IStorageFile outputFile = Substitute.For<IStorageFile>();
        outputFile.Path.Returns(new Uri(deletedOutput));
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(_ =>
        {
            ApplyPickerChange();
            return outputFile;
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        currentCommands = new GitUICommands(services, repository.Module);
        replacementCommands = replacement is null ? null : new GitUICommands(services, replacement.Module);
        source.UICommands.Returns(_ => currentCommands!);
        using FileStatusList control = new() { UICommandsSource = source, SelectionMode = SelectionMode.Multiple };
        GitItemStatus deleted = new(deletedName) { IsTracked = true, IsDeleted = true };
        GitItemStatus kept = new(keptName) { IsTracked = true, IsChanged = true };
        control.SetDiffs(first, second, multiple ? [deleted, kept] : [pickerChange is null ? deleted : kept]);
        Window window = new() { Width = 640, Height = 360, Content = control };
        pickerOwner = window;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            if (multiple)
            {
                control.SetSelectionFilter(@"\.txt$").Should().Be(2);
            }
            else
            {
                control.SelectedGitItem = pickerChange is null ? deleted : kept;
            }

            ContextMenu menu = control.FindControl<ContextMenu>("ItemContextMenu")!;
            control.FindControl<TreeView>("tvDiffFiles")!.RaiseEvent(new ContextRequestedEventArgs());
            menu.IsOpen.Should().BeTrue();
            MenuItem save = control.FindControl<MenuItem>("tsmiSaveAs")!;
            save.IsVisible.Should().BeTrue();
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            using CancellationTokenSource deadline = new(TestTimeouts.Operation);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            if (multiple)
            {
                await storage.Received(1).OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>());
            }
            else
            {
                await storage.Received(1).SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>());
            }

            if (existing)
            {
                File.ReadAllText(deletedOutput).Should().Be("prior export");
            }
            else
            {
                File.Exists(deletedOutput).Should().BeFalse();
            }

            if (multiple && pickerChange is null)
            {
                File.ReadAllBytes(keptOutput).Should().BeEmpty();
            }
            else if (multiple)
            {
                File.ReadAllText(keptOutput).Should().Be("prior retained export");
            }
        }
        finally
        {
            control.FindControl<ContextMenu>("ItemContextMenu")!.Close();
            window.Close();
        }

        void ApplyPickerChange()
        {
            if (pickerChange == "detached")
            {
                pickerOwner!.Content = null;
            }
            else if (pickerChange == "repository")
            {
                currentCommands = replacementCommands;
            }
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public async Task FileStatusList_should_export_relative_to_the_selected_source_directory(bool multiple, bool sharedDirectory)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        const string firstName = "shared/first.txt";
        string secondDirectory = sharedDirectory ? "shared/nested space" : "other/nested space";
        string secondName = $"{secondDirectory}/second.txt";
        repository.CreateRepoFile("shared", "first.txt", "first");
        repository.CreateRepoFile(secondDirectory, "second.txt", "second");
        repository.Module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        repository.Module.GitExecutable.RunCommand("commit --quiet -m source-files").Should().BeTrue();
        GitRevision revision = new(repository.Module.GetCurrentCheckout());
        string sourceDirectory = sharedDirectory
            ? Path.Combine(repository.Module.WorkingDir, "shared")
            : repository.Module.WorkingDir;
        string destination = Path.Combine(repository.Module.WorkingDir, "export");
        Directory.CreateDirectory(destination);

        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFolder sourceFolder = Substitute.For<IStorageFolder>();
        sourceFolder.Path.Returns(new Uri(sourceDirectory));
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(uri =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(uri.LocalPath))
                == Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory)))).Returns(sourceFolder);
        IStorageFolder outputFolder = Substitute.For<IStorageFolder>();
        outputFolder.Path.Returns(new Uri(destination));
        FolderPickerOpenOptions? folderRequest = null;
        storage.OpenFolderPickerAsync(Arg.Do<FolderPickerOpenOptions>(options => folderRequest = options))
            .Returns(Task.FromResult<IReadOnlyList<IStorageFolder>>([outputFolder]));
        IStorageFile outputFile = Substitute.For<IStorageFile>();
        string firstOutput = Path.Combine(destination, multiple && !sharedDirectory ? firstName : "first.txt");
        outputFile.Path.Returns(new Uri(firstOutput));
        FilePickerSaveOptions? fileRequest = null;
        storage.SaveFilePickerAsync(Arg.Do<FilePickerSaveOptions>(options => fileRequest = options)).Returns(outputFile);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(services, repository.Module));
        using FileStatusList control = new() { UICommandsSource = source, SelectionMode = SelectionMode.Multiple };
        GitItemStatus first = new(firstName) { IsTracked = true, IsChanged = true };
        GitItemStatus second = new(secondName) { IsTracked = true, IsChanged = true };
        control.SetDiffs(null, revision, [first, second]);
        Window window = new() { Width = 640, Height = 360, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            if (multiple)
            {
                control.SetSelectionFilter(@"\.txt$").Should().Be(2);
            }
            else
            {
                control.SelectedGitItem = first;
            }

            MenuItem save = control.FindControl<MenuItem>("tsmiSaveAs")!;
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            if (multiple)
            {
                string secondOutput = Path.Combine(destination, sharedDirectory ? "nested space/second.txt" : secondName);
                File.Exists(secondOutput).Should().BeTrue("export should omit the shared source prefix and preserve subdirectory names");
                File.ReadAllText(secondOutput).Should().Be("second");
                if (sharedDirectory)
                {
                    Directory.Exists(Path.Combine(destination, "shared")).Should().BeFalse();
                }

                folderRequest.Should().NotBeNull();
                folderRequest!.SuggestedStartLocation.Should().BeSameAs(sourceFolder);
            }
            else
            {
                fileRequest.Should().NotBeNull();
                fileRequest!.SuggestedStartLocation.Should().BeSameAs(sourceFolder);
                fileRequest.SuggestedFileName.Should().Be("first.txt");
                fileRequest.DefaultExtension.Should().Be("txt");
            }

            File.ReadAllText(firstOutput).Should().Be("first");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileStatusList_should_copy_an_ai_prompt_for_the_selected_file(bool fileExists)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(FileStatusListTests));
        const string selectedName = "selected.txt";
        const string otherName = "unselected.txt";
        const string prefix = "Review this";
        const string suffix = "Summarize findings";
        const string previousText = "Existing clipboard contents";
        const string selectedText = "a selected change";
        const string otherText = "an unselected change";
        DetailedSettings.AiDiffPromptPrefix[repository.Module.LocalSettings] = prefix;
        DetailedSettings.AiDiffPromptSuffix[repository.Module.LocalSettings] = suffix;
        repository.CreateRepoFile("", otherName, otherText);
        if (fileExists)
        {
            repository.CreateRepoFile("", selectedName, selectedText);
        }

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, repository.Module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileStatusList control = new() { UICommandsSource = source };
        GitItemStatus selected = new(selectedName) { Staged = StagedStatus.WorkTree, IsNew = true };
        GitItemStatus other = new(otherName) { Staged = StagedStatus.WorkTree, IsNew = true };
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), [selected, other]);
        Window window = new() { Width = 640, Height = 360, Content = control };
        FieldInfo messageBoxHostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        WinFormsShims.IMessageBoxHost? previousHost = (WinFormsShims.IMessageBoxHost?)messageBoxHostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messageHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
        TaskCompletionSource<(string? Caption, string? Text)> notice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        messageHost.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                WinFormsShims.MessageBoxButtons.OK, Arg.Any<WinFormsShims.MessageBoxIcon>(), Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(call =>
            {
                notice.TrySetResult((call.ArgAt<string?>(2), call.ArgAt<string?>(1)));
                return WinFormsShims.DialogResult.OK;
            });

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messageHost;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await window.Clipboard!.SetTextAsync(previousText);

            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            control.SelectFileOrFolder(RelativePath.From(selectedName)).Should().BeTrue();
            TreeViewItem row = diffTree.ContainerFromItem(diffTree.SelectedItem!).Should().BeOfType<TreeViewItem>().Which;
            Control header = row.GetVisualDescendants().OfType<Control>().Single(item => item.Name == "PART_HeaderPresenter");
            Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            diffTree.ContextMenu!.IsOpen.Should().BeTrue();
            control.SelectedGitItems.Should().Equal(selected);

            MenuItem copyPrompt = control.FindControl<MenuItem>("tsmiCopyAiPromptToClipboard").Should().BeOfType<MenuItem>().Subject;
            copyPrompt.IsEnabled.Should().BeTrue();
            copyPrompt.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            (string? caption, string? text) = await notice.Task.WaitAsync(TimeSpan.FromSeconds(10));
            caption.Should().Be("AI prompt");
            string? copied = await window.Clipboard!.TryGetTextAsync();
            if (fileExists)
            {
                string expected = string.Join(Environment.NewLine, prefix, "--- /dev/null", $"+++ b/{selectedName}", "@@ -0,0 +1,1 @@", $"+{selectedText}", suffix);
                copied.Should().Be(expected);
                text.Should().Be($"AI prompt with {expected.Length} chars copied to clipboard.");
            }
            else
            {
                copied.Should().Be(previousText);
                text.Should().Be("No changes found for the selected files.");
            }
        }
        finally
        {
            control.FindControl<ContextMenu>("ItemContextMenu")!.Close();
            window.Close();
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_render_revision_summary_as_a_separate_non_file_parent()
    {
        FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus first = new("src/first.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("readme.md") { IsChanged = true, IsTracked = true };

        Window host = new() { Width = 320, Height = 220, Content = control };
        host.Show();
        try
        {
            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Diff with parent", [first, second])],
                isFileTreeMode: false);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();

            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            DiffTreeNode header = diffTree.Items.Cast<DiffTreeNode>().Single();
            header.Text.Should().Be("(2) Diff with parent");
            header.IsGroupHeader.Should().BeTrue();
            header.Item.Should().BeNull();
            header.IsExpanded.Should().BeTrue();
            header.Children.SelectMany(Flatten).Count(node => node.Item is not null).Should().Be(2);
            diffTree.IsVisible.Should().BeTrue();
            control.FindControl<ListBox>("lstFiles")!.IsVisible.Should().BeFalse();
            control.SelectedGitItem.Should().Be(first);

            TreeViewItem headerRow = diffTree.TreeContainerFromItem(header).Should().BeOfType<TreeViewItem>().Which;
            Control headerPresenter = GetHeaderPresenter(headerRow);
            TreeViewItem file = diffTree.GetVisualDescendants().OfType<TreeViewItem>()
                .Single(row => row.DataContext is DiffTreeNode node && node.Item?.Item == second);
            Control filePresenter = GetHeaderPresenter(file);

            headerPresenter.TranslatePoint(default, diffTree)!.Value.X.Should().Be(6,
                "the original diff tree omits the root-level expander slot");
            filePresenter.TranslatePoint(default, diffTree)!.Value.X.Should().Be(20,
                "child rows keep the source File Status indent");
            Point click = headerPresenter.TranslatePoint(new Rect(headerPresenter.Bounds.Size).Center, host)!.Value;
            host.MouseDown(click, MouseButton.Left);
            host.MouseUp(click, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            control.SelectedGitItem.Should().BeNull("a revision summary is not a file selection");
        }
        finally
        {
            host.Close();
        }

        static Control GetHeaderPresenter(Control row)
            => row.GetVisualDescendants().OfType<Control>()
                .Single(control => control.Name == "PART_HeaderPresenter" && control.FindAncestorOfType<TreeViewItem>() == row);
    }

    [AvaloniaTest]
    public void FileStatusList_should_render_a_single_ordinary_group_as_the_configured_path_tree_without_a_summary_row()
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            FileStatusList control = new();
            GitRevision revision = new(ObjectId.Random());
            GitItemStatus item = new("src/only.cs") { IsChanged = true, IsTracked = true };

            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Diff with parent", [item])],
                isFileTreeMode: false);

            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            diffTree.IsVisible.Should().BeTrue();
            control.FindControl<ListBox>("lstFiles")!.IsVisible.Should().BeFalse();
            DiffTreeNode root = diffTree.Items.Cast<DiffTreeNode>().Single();
            root.Text.Should().Be("src");
            root.IsGroupHeader.Should().BeFalse();
            root.Children.Should().ContainSingle().Which.Text.Should().Be("only.cs");
            root.Children.Single().Item?.Item.Should().BeSameAs(item);
            control.SelectedGitItem.Should().Be(item);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FileStatusList_diff_tree_should_compact_common_paths_like_the_source_sorter()
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        bool originalMerge = AppSettings.FileStatusMergeSingleItemWithFolder.Value;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
            FileStatusList control = new();
            GitRevision revision = new(ObjectId.Random());
            GitItemStatus first = new("src/app/GitUI.Avalonia/LeftPanel/first.cs") { IsChanged = true, IsTracked = true };
            GitItemStatus second = new("src/app/GitUI.Avalonia/LeftPanel/second.cs") { IsChanged = true, IsTracked = true };
            GitItemStatus separate = new("eng/avalonia/framework-adaptations.json") { IsChanged = true, IsTracked = true };

            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Diff with parent", [first, second, separate])],
                isFileTreeMode: false);

            DiffTreeNode[] roots =
            [
                .. control.FindControl<TreeView>("tvDiffFiles")!.Items.Cast<DiffTreeNode>(),
            ];
            roots.Select(node => node.Text).Should().Equal("eng/avalonia", "src/app/GitUI.Avalonia/LeftPanel");
            roots[0].Children.Should().ContainSingle().Which.Text.Should().Be("framework-adaptations.json");
            roots[1].Children.Select(node => node.Text).Should().Equal("first.cs", "second.cs");
            roots.SelectMany(Flatten).Count(node => node.Item is not null).Should().Be(3);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = originalMerge;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FileStatusList_diff_tree_should_honor_the_source_single_file_folder_merge_setting()
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        bool originalMerge = AppSettings.FileStatusMergeSingleItemWithFolder.Value;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = true;
            FileStatusList control = new();
            GitRevision revision = new(ObjectId.Random());
            GitItemStatus item = new("src/only.cs") { IsChanged = true, IsTracked = true };

            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Diff with parent", [item])],
                isFileTreeMode: false);

            DiffTreeNode root = control.FindControl<TreeView>("tvDiffFiles")!.Items
                .Cast<DiffTreeNode>()
                .Single();
            root.Text.Should().Be("src/only.cs");
            root.Item?.Item.Should().BeSameAs(item);
            root.Children.Should().BeEmpty();
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = originalMerge;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FileStatusList_selected_folder_should_return_descendant_items_in_source_tree_order()
    {
        bool originalMerge = AppSettings.FileStatusMergeSingleItemWithFolder.Value;
        try
        {
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
            FileStatusList control = new();
            GitItemStatus rootFile = new(".github/FUNDING.yml") { IsChanged = true, IsTracked = true };
            GitItemStatus agentFile = new(".github/agents/README.md") { IsChanged = true, IsTracked = true };
            GitItemStatus workflowFile = new(".github/workflows/build.yml") { IsChanged = true, IsTracked = true };

            GitRevision revision = new(ObjectId.Random());
            control.SetDiffs(
                [new FileStatusWithDescription(null, revision, "Files", [rootFile, agentFile, workflowFile])],
                isFileTreeMode: true);
            control.SelectFirstVisibleItem();

            control.SelectedFolder.Should().Be(RelativePath.From(".github"));
            control.SelectedItems.Select(item => item.Item).Should().Equal([agentFile, workflowFile, rootFile],
                "the source tree enumerates descendant folders before files directly in the selected folder");
            control.SelectedGitItems.Should().Equal(agentFile, workflowFile, rootFile);
        }
        finally
        {
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = originalMerge;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_revision_overload_should_preserve_source_summary_and_path_grouping_pipeline()
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
            FileStatusList control = new();
            GitRevision first = new(ObjectId.Random());
            GitRevision second = new(ObjectId.Random());
            GitItemStatus item = new("src/App.cs") { IsChanged = true, IsTracked = true };

            control.SetDiffs(first, second, [item]);

            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            diffTree.IsVisible.Should().BeTrue();
            control.FindControl<ListBox>("lstFiles")!.IsVisible.Should().BeFalse();
            DiffTreeNode root = diffTree.Items.Cast<DiffTreeNode>().Single();
            root.Text.Should().Be("src");
            root.Children.Should().ContainSingle().Which.Text.Should().Be("App.cs");
            root.Children.Single().Item?.FirstRevision.Should().BeSameAs(first);
            root.Children.Single().Item?.SecondRevision.Should().BeSameAs(second);
            root.Children.Single().IsGroupHeader.Should().BeFalse();
            control.SelectFileOrFolder(RelativePath.From("src")).Should().BeTrue();
            control.SelectedFolder.Should().Be(RelativePath.From("src"));
            control.SelectFileOrFolder(RelativePath.From("src/App.cs")).Should().BeTrue();
            control.SelectedGitItem.Should().BeSameAs(item);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_file_tree_should_initially_select_the_first_root_folder()
    {
        FileStatusList control = new();
        GitRevision revision = new(ObjectId.Random());
        control.SetDiffs(
            [
                new FileStatusWithDescription(
                    null,
                    revision,
                    "File tree",
                    [
                        new GitItemStatus(".github/workflows/build.yml") { IsTracked = true },
                        new GitItemStatus("src/App.cs") { IsTracked = true },
                    ]),
            ],
            isFileTreeMode: true);

        control.SelectFirstVisibleItem();
        control.SelectedFolder.Should().Be(RelativePath.From(".github/workflows"));
        control.SelectedGitItem.Should().BeNull();

        control.ClearSelected();
        control.SelectStoredNextItem(orSelectFirst: true);

        control.SelectedFolder.Should().Be(RelativePath.From(".github/workflows"));
        control.SelectedGitItem.Should().BeNull();
    }

    [AvaloniaTest]
    public void FileStatusList_should_collapse_all_revision_groups_then_expand_only_the_selected_group()
    {
        using AppSettingsTestScope settings = new();
        FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        try
        {
            window.Show();
            GitRevision revision = new(ObjectId.Random());
            control.SetDiffs(
                [
                    new FileStatusWithDescription(null, revision, "First", [new GitItemStatus("first.cs") { IsTracked = true }]),
                    new FileStatusWithDescription(null, revision, "Second", [new GitItemStatus("second.cs") { IsTracked = true }]),
                ],
                isFileTreeMode: false);
            control.SelectFileOrFolder(RelativePath.From("second.cs")).Should().BeTrue();

            Button collapse = control.FindControl<Button>("btnCollapseGroups")!;
            TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
            collapse.IsEffectivelyVisible.Should().BeTrue();
            window.UpdateLayout();
            TreeViewItem first = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            TreeViewItem second = tree.ContainerFromIndex(1).Should().BeOfType<TreeViewItem>().Which;
            first.IsExpanded.Should().BeTrue();
            second.IsExpanded.Should().BeTrue();

            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            first.IsExpanded.Should().BeFalse();
            second.IsExpanded.Should().BeFalse();
            tree.SelectedItem.Should().BeSameAs(second.DataContext);
            control.SelectedItems.Select(item => item.Item.Name).Should().Equal("second.cs");

            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            first.IsExpanded.Should().BeFalse();
            second.IsExpanded.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(second.DataContext);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_select_the_first_revision_summary_when_all_groups_are_collapsed()
    {
        using AppSettingsTestScope settings = new();
        FileStatusList control = new();
        Window window = new() { Width = 660, Height = 380, Content = control };
        try
        {
            window.Show();
            GitRevision revision = new(ObjectId.Random());
            control.SetDiffs(
                [
                    new FileStatusWithDescription(null, revision, "First", [new GitItemStatus("first.cs") { IsTracked = true }]),
                    new FileStatusWithDescription(null, revision, "Second", [new GitItemStatus("second.cs") { IsTracked = true }]),
                ],
                isFileTreeMode: false);
            Button collapse = control.FindControl<Button>("btnCollapseGroups")!;
            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            control.ClearSelected();
            control.HasSelection.Should().BeFalse();

            control.Focus();

            control.SelectedFolder.Should().Be(RelativePath.From(string.Empty));
            control.SelectedItem.Should().BeNull();
            control.SelectedItems.Select(item => item.Item.Name).Should().Equal("first.cs");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_preserve_empty_and_range_groups_and_filtered_counts()
    {
        FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus source = new("src/source.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus documentation = new("docs/readme.md") { IsChanged = true, IsTracked = true };
        GitItemStatus range = new("range-diff") { IsRangeDiff = true };
        FileStatusWithDescription[] groups =
        [
            new(null, revision, "Changes", [source, documentation]),
            new(null, revision, "No changes", []),
            new(null, revision, "Range", [range], iconName: nameof(Images.DiffR)),
        ];

        control.SetDiffs(groups, isFileTreeMode: false);
        TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
        DiffTreeNode[] roots = [.. diffTree.Items.Cast<DiffTreeNode>()];
        roots.Should().HaveCount(3);
        roots[0].Text.Should().Be("(2) Changes");
        roots[1].Text.Should().Be("(0) No changes");
        roots[1].IsExpanded.Should().BeFalse();
        GitItemStatus noChanges = roots[1].Children.Should().ContainSingle().Which.Item!.Item;
        noChanges.IsStatusOnly.Should().BeTrue();
        noChanges.Name.Should().Be("- No changes -");
        roots[2].Item?.Item.Should().Be(range, "a range-diff marker remains a selectable root like WinForms");
        roots[2].IsGroupHeader.Should().BeFalse();
        control.FindControl<TextBlock>("NoFiles")!.IsVisible.Should().BeFalse();

        control.SetFilter("source");
        control.GitItemFilteredStatuses.Count.Should().Be(3, "the empty-group status and range-diff marker remain present through file filters");

        roots = [.. diffTree.Items.Cast<DiffTreeNode>()];
        roots[0].Text.Should().Be("(1/2) Changes");
        roots[1].Text.Should().Be("(0) No changes");
        roots[2].Item?.Item.Should().Be(range);
        control.GitItemFilteredStatuses.Should().Equal(source, noChanges, range);
    }

    [AvaloniaTest]
    public void Branch_status_filter_should_keep_range_diff_markers_and_hide_ordinary_excluded_rows()
    {
        using FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus keep = new("keep-only-b.txt") { IsChanged = true, IsTracked = true, DiffStatus = DiffBranchStatus.OnlyBChange };
        GitItemStatus hideByStatus = new("keep-only-a.txt") { IsChanged = true, IsTracked = true, DiffStatus = DiffBranchStatus.OnlyAChange };
        GitItemStatus hideByName = new("omit-only-b.txt") { IsChanged = true, IsTracked = true, DiffStatus = DiffBranchStatus.OnlyBChange };
        GitItemStatus range = new("range-diff") { IsRangeDiff = true, DiffStatus = DiffBranchStatus.OnlyAChange };
        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "Changes", [keep, hideByStatus, hideByName], iconName: nameof(Images.DiffA)),
            new FileStatusWithDescription(null, revision, "Range", [range], iconName: nameof(Images.DiffR)),
        ], isFileTreeMode: false);
        Window window = new() { Width = 720, Height = 360, Content = control };
        try
        {
            window.Show();
            control.SetFilter("^keep");
            control.GitItemFilteredStatuses.Should().BeEquivalentTo(new[] { keep, hideByStatus, range });

            ToggleButton onlyA = control.FindControl<ToggleButton>("btnOnlyA")!;
            onlyA.IsEffectivelyVisible.Should().BeTrue();
            onlyA.IsChecked.Should().BeTrue();
            Point point = onlyA.TranslatePoint(new Point(onlyA.Bounds.Width / 2, onlyA.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            onlyA.IsChecked.Should().BeFalse();
            control.GitItemFilteredStatuses.Should().Equal(keep, range);
            TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
            DiffTreeNode rangeRoot = diffTree.Items.Cast<DiffTreeNode>().Last();
            rangeRoot.Item?.Item.Should().BeSameAs(range);
            rangeRoot.IsGroupHeader.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(99, false)]
    [TestCase(100, false)]
    [TestCase(101, false)]
    [TestCase(99, true)]
    [TestCase(100, true)]
    [TestCase(101, true)]
    public void Grep_groups_should_remain_open_at_the_partial_expansion_boundary(int count, bool flat)
    {
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        bool originalMerge = AppSettings.FileStatusMergeSingleItemWithFolder.Value;
        try
        {
            DiffListSortService.Instance.DiffListSorting = flat ? DiffListSortType.FilePathFlat : DiffListSortType.FilePath;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
            FileStatusList control = new() { GroupByRevision = true };
            GitRevision revision = new(ObjectId.Random());
            GitItemStatus[] matches = [.. Enumerable.Range(0, count).Select(index => new GitItemStatus($"src/folder-{index % 2}/match-{index}.cs")
            {
                IsTracked = true,
                IsChanged = true,
                GrepString = "needle",
            })];
            control.SetDiffs(
            [
                new FileStatusWithDescription(null, revision, "Ordinary", [new GitItemStatus("ordinary.cs") { IsTracked = true }]),
                new FileStatusWithDescription(null, revision, "grep: needle", matches, iconName: nameof(FileStatusDiffCalculator.GitGrepIconName)),
                new FileStatusWithDescription(null, revision, "Empty grep", [], iconName: nameof(FileStatusDiffCalculator.GitGrepIconName)),
            ],
            isFileTreeMode: false);

            DiffTreeNode[] roots = [.. control.FindControl<TreeView>("tvDiffFiles")!.Items.Cast<DiffTreeNode>()];
            roots.Should().HaveCount(3);
            roots[0].IsExpanded.Should().BeFalse();
            roots[1].IsExpanded.Should().BeTrue();
            roots[2].IsExpanded.Should().BeFalse();
            roots[1].Children.SelectMany(Flatten).Count(node => node.Item is not null).Should().Be(count);
            if (!flat)
            {
                DiffTreeNode[] folders = [.. roots[1].Children.SelectMany(Flatten).Where(node => node.Item is null)];
                folders.Should().NotBeEmpty();
                folders.Select(node => node.IsExpanded).Should().AllBeEquivalentTo(count < 100);
            }
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
            AppSettings.FileStatusMergeSingleItemWithFolder.Value = originalMerge;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_expand_grep_results_and_collapse_the_other_revision_groups()
    {
        FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus ordinary = new("src/source.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus match = new("src/match.cs") { IsChanged = true, IsTracked = true, GrepString = "needle" };

        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "Diff with parent", [ordinary]),
            new FileStatusWithDescription(null, revision, "grep: needle", [match], iconName: nameof(FileStatusDiffCalculator.GitGrepIconName)),
        ],
        isFileTreeMode: false);

        DiffTreeNode[] roots =
        [
            .. control.FindControl<TreeView>("tvDiffFiles")!.Items.Cast<DiffTreeNode>(),
        ];
        roots[0].IsExpanded.Should().BeFalse();
        roots[1].IsExpanded.Should().BeTrue();
        roots[1].Image.Should().BeSameAs(Images.ViewFile);
    }

    [AvaloniaTest]
    public void FileStatusList_should_restore_the_same_multi_parent_file_when_paths_are_equal()
    {
        FileStatusList control = new() { GroupByRevision = true };
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus firstParent = new("src/shared.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus secondParent = new("src/shared.cs") { IsChanged = true, IsTracked = true };
        control.SetDiffs(
        [
            new FileStatusWithDescription(null, revision, "Parent 1", [firstParent]),
            new FileStatusWithDescription(null, revision, "Parent 2", [secondParent]),
        ],
        isFileTreeMode: false);

        TreeView diffTree = control.FindControl<TreeView>("tvDiffFiles")!;
        DiffTreeNode secondNode = diffTree.Items
            .Cast<DiffTreeNode>()
            .ElementAt(1)
            .Children.SelectMany(Flatten)
            .Single(node => node.Item is not null);
        diffTree.SelectedItem = secondNode;

        control.SetFilter("shared");
        control.GitItemFilteredStatuses.Count.Should().Be(2);

        control.SelectedGitItem.Should().BeSameAs(secondParent);
    }

    [AvaloniaTest]
    public void FileStatusList_should_show_flat_group_nodes_only_for_an_original_grouped_sort()
    {
        using AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
        AppSettings.FileStatusShowGroupNodesInFlatList.Value = true;
        FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 660, Height = 380, Content = control };
        MenuFlyout? flyout = null;
        try
        {
            window.Show();
            control.SetDiffs(null, new GitRevision(ObjectId.Random()),
                [
                    new GitItemStatus("first.cs") { IsTracked = true },
                    new GitItemStatus("second.cs") { IsTracked = true },
                    new GitItemStatus("readme.md") { IsTracked = true },
                ]);

            SplitButton sort = control.FindControl<SplitButton>("btnAsTree")!;
            window.UpdateLayout();
            flyout = sort.Flyout.Should().BeAssignableTo<MenuFlyout>().Which;
            flyout.ShowAt(sort);
            Dispatcher.UIThread.RunJobs();
            flyout.IsOpen.Should().BeTrue();
            MenuItem group = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiShowGroupNodesInFlatList");
            group.IsEnabled.Should().BeFalse();

            MenuItem extension = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiGroupByFileExtensionFlat");
            extension.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            flyout.Hide();
            window.UpdateLayout();
            DiffListSortService.Instance.DiffListSorting.Should().Be(DiffListSortType.FileExtensionFlat);
            group.IsEnabled.Should().BeTrue();
            TreeView tree = control.FindControl<TreeView>("tvDiffFiles")!;
            tree.IsEffectivelyVisible.Should().BeTrue();
            tree.GetVisualDescendants().OfType<TextBlock>().Should().Contain(block => block.Text == ".cs");
            control.GitItemFilteredStatuses.Select(item => item.Name).Should().Equal("first.cs", "second.cs", "readme.md");
        }
        finally
        {
            flyout?.Hide();
            window.Close();
            DiffListSortService.Instance.DiffListSorting = originalSort;
        }
    }

    [AvaloniaTest]
    public void Status_sort_should_use_the_original_icon_order_after_the_branch_status([Values] bool flat)
    {
        using AppSettingsTestScope settings = new();
        DiffListSortType originalSort = DiffListSortService.Instance.DiffListSorting;
        bool showGroups = AppSettings.FileStatusShowGroupNodesInFlatList;
        try
        {
            AppSettings.FileStatusShowGroupNodesInFlatList.Value = false;
            List<GitItemStatus> expected = [];
            foreach (DiffBranchStatus branchStatus in Enum.GetValues<DiffBranchStatus>().OrderByDescending(status => status))
            {
                GitItemStatus[] statuses =
                [
                    new($"{branchStatus}-00-unknown") { IsTracked = true },
                    new($"{branchStatus}-01-unmerged") { IsTracked = true, IsUnmerged = true },
                    new($"{branchStatus}-02-modified") { IsTracked = true, IsChanged = true },
                    new($"{branchStatus}-03-copied") { IsTracked = true, IsCopied = true },
                    new($"{branchStatus}-04-renamed") { IsTracked = true, IsRenamed = true, RenameCopyPercentage = "100" },
                    new($"{branchStatus}-05-added") { IsNew = true },
                    new($"{branchStatus}-06-removed") { IsDeleted = true },
                    new($"{branchStatus}-07-submodule") { IsTracked = true, IsSubmodule = true },
                    new($"{branchStatus}-08-dirty-submodule") { IsTracked = true, IsSubmodule = true, IsDirty = true },
                    new($"{branchStatus}-09-range") { IsRangeDiff = true },
                ];
                foreach (GitItemStatus status in statuses)
                {
                    status.DiffStatus = branchStatus;
                    expected.Add(status);
                }
            }

            DiffListSortService.Instance.DiffListSorting = flat ? DiffListSortType.FileStatusFlat : DiffListSortType.FileStatus;
            FileStatusList control = new();
            control.SetDiffs(
                [new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "Diff with parent", [.. expected.AsEnumerable().Reverse()])],
                isFileTreeMode: false);

            control.GitItemFilteredStatuses.Should().Equal(expected);
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = originalSort;
            AppSettings.FileStatusShowGroupNodesInFlatList.Value = showGroups;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_use_the_complete_primary_status_icon_matrix()
    {
        GitItemStatus branchDiff = new("branch-diff")
        {
            IsChanged = true,
            IsTracked = true,
            DiffStatus = DiffBranchStatus.UnequalChange,
        };
        AssertRenderedIcons(
        [
            (new GitItemStatus("added") { IsNew = true }, Images.FileStatusAdded),
            (new GitItemStatus("removed") { IsDeleted = true }, Images.FileStatusRemoved),
            (new GitItemStatus("modified") { IsChanged = true, IsTracked = true }, Images.FileStatusModified),
            (new GitItemStatus("renamed") { IsRenamed = true, IsTracked = true, RenameCopyPercentage = "100" }, Images.FileStatusRenamed),
            (new GitItemStatus("copied") { IsCopied = true, IsTracked = true }, Images.FileStatusCopied),
            (new GitItemStatus("unmerged") { IsUnmerged = true, IsTracked = true }, Images.Unmerged),
            (new GitItemStatus("range") { IsRangeDiff = true }, Images.DiffR),
            (branchDiff, Images.FileStatusModifiedUnequal),
        ]);
    }

    [AvaloniaTest]
    public void FileStatusList_should_use_the_complete_resolved_submodule_icon_matrix()
    {
        using JoinableTaskContext context = new();
        (SubmoduleStatus Status, bool Dirty, IImage Expected)[] cases =
        [
            (SubmoduleStatus.FastForward, false, Images.SubmoduleRevisionUp),
            (SubmoduleStatus.FastForward, true, Images.SubmoduleRevisionUpDirty),
            (SubmoduleStatus.Rewind, false, Images.SubmoduleRevisionDown),
            (SubmoduleStatus.Rewind, true, Images.SubmoduleRevisionDownDirty),
            (SubmoduleStatus.NewerTime, false, Images.SubmoduleRevisionSemiUp),
            (SubmoduleStatus.NewerTime, true, Images.SubmoduleRevisionSemiUpDirty),
            (SubmoduleStatus.OlderTime, false, Images.SubmoduleRevisionSemiDown),
            (SubmoduleStatus.OlderTime, true, Images.SubmoduleRevisionSemiDownDirty),
            (SubmoduleStatus.SameCommit, false, Images.FolderSubmodule),
            (SubmoduleStatus.SameCommit, true, Images.SubmoduleDirty),
        ];

        List<(GitItemStatus Item, IImage Expected)> icons = [];
        foreach ((SubmoduleStatus status, bool dirty, IImage expected) in cases)
        {
            GitItemStatus item = new("submodule") { IsSubmodule = true, IsTracked = true };
            GitSubmoduleStatus resolved = new(
                item.Name,
                oldName: null,
                dirty,
                commit: default,
                oldCommit: default,
                addedCommits: null,
                removedCommits: null,
                getCommitData: null,
                _ => status);
            item.SetSubmoduleStatus(context.Factory.RunAsync(() => Task.FromResult<GitSubmoduleStatus?>(resolved)));
            icons.Add((item, expected));
        }

        JoinableTaskContext? previous = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        ThreadHelper.JoinableTaskContext = context;
        try
        {
            AssertRenderedIcons(icons);
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = previous!;
        }
    }

    [AvaloniaTest]
    [TestCase(TruncatePathMethod.None)]
    [TestCase(TruncatePathMethod.FileNameOnly)]
    [TestCase(TruncatePathMethod.TrimStart)]
    public void FileStatusList_should_place_submodule_counts_before_the_old_name(TruncatePathMethod pathMethod)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContext context = new(Thread.CurrentThread, SynchronizationContext.Current);
        JoinableTaskContext? previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Content = control, Width = 500, Height = 250 };
        try
        {
            ThreadHelper.JoinableTaskContext = context;
            AppSettings.TruncatePathMethod.Value = pathMethod;
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            GitItemStatus item = new("new-submodule")
            {
                OldName = "prior/old-submodule",
                IsSubmodule = true,
                IsTracked = true,
                IsRenamed = true,
            };
            GitSubmoduleStatus status = new(item.Name, item.OldName, isDirty: false, commit: default, oldCommit: default,
                addedCommits: 2, removedCommits: 1, getCommitData: null, _ => SubmoduleStatus.NewerTime);
            item.SetSubmoduleStatus(context.Factory.RunAsync(() => Task.FromResult<GitSubmoduleStatus?>(status)));
            window.Show();
            control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBox list = control.FindControl<ListBox>("lstFiles")!;
            ListBoxItem row = list.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
            string oldName = pathMethod == TruncatePathMethod.FileNameOnly ? "old-submodule" : "prior/old-submodule";
            TextBlock label = row.GetVisualDescendants().OfType<TextBlock>().Single();
            (label.Text ?? label.Inlines?.Text).Should().Be($"new-submodule (+2-1) ({oldName})");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
            ThreadHelper.JoinableTaskContext = previousContext!;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_trim_a_directory_separator_only_from_the_display_label()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.TruncatePathMethod.Value = TruncatePathMethod.None;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Content = control, Width = 500, Height = 250 };
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            GitItemStatus item = new("folder/") { IsTracked = true, IsChanged = true };
            window.Show();
            control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBox list = control.FindControl<ListBox>("lstFiles")!;
            ListBoxItem row = list.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
            row.GetVisualDescendants().OfType<TextBlock>().Single().Text.Should().Be("folder");
            control.GitItemFilteredStatuses.Should().ContainSingle().Which.Name.Should().Be("folder/");
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public void FileStatusList_should_emit_existing_translation_keys_once()
    {
        FileStatusList control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "cboFilterComboBox", "Watermark", "Filter files using a regular expression...");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "NoFiles", "Text", "No changes");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "columnHeader", "Text", "Files");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "tsmiStageFile", "Text", "&Stage selected");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "_collapseAll", "Text", "C&ollapse all");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "_saveFileFilterAllFiles", "Text", "All files");
        translation.Received(1).AddTranslationItem(nameof(FileStatusList), "_saveFileFilterCurrentFormat", "Text", "Current format");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FileStatusList_tree_modes_should_share_the_native_hierarchy_connectors()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        FileStatusList control = new();
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus first = new("src/folder/first.cs") { IsChanged = true, IsTracked = true };
        GitItemStatus second = new("src/folder/second.cs") { IsChanged = true, IsTracked = true };
        control.SetDiffs(
            [new FileStatusWithDescription(null, revision, "Files", [first, second])],
            isFileTreeMode: true);
        TreeView fileTree = control.FindControl<TreeView>("tvFiles")!;
        Window window = new()
        {
            Width = 360,
            Height = 240,
            Content = control,
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            fileTree.Classes.Should().Contain("gitextensions-native-tree");
            TreeViewItem root = fileTree.GetVisualDescendants().OfType<TreeViewItem>().First();
            root.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();

            fileTree.GetVisualDescendants()
                .OfType<TreeConnectorControl>()
                .Should().NotBeEmpty();

            for (int depth = 0; depth < 3; depth++)
            {
                foreach (TreeViewItem item in fileTree.GetVisualDescendants().OfType<TreeViewItem>().ToArray())
                {
                    item.IsExpanded = true;
                }

                Dispatcher.UIThread.RunJobs();
            }

            TreeViewItem file = FindItem("first.cs");
            file.GetVisualDescendants().OfType<Image>().First().Source
                .Should().NotBeSameAs(Images.FileStatusUnknown,
                    "the source file-tree group uses a file-type icon even without grep/status flags");

            TreeViewItem sourceFolder = FindItem("src/folder");
            TreeViewItem secondFile = FindItem("second.cs");
            double sourceHeaderX = HeaderX(sourceFolder);
            HeaderX(file).Should().Be(sourceHeaderX + 14,
                "the source sorter retains a single compact common-path folder and the 14-DIP child indent");
            HeaderX(secondFile).Should().Be(sourceHeaderX + 14);

            Panel leafChevronHost = file.GetVisualDescendants()
                .OfType<Panel>()
                .Single(panel => panel.Name == "PART_ExpandCollapseChevronContainer");
            leafChevronHost.Bounds.Width.Should().Be(12,
                "native leaf rows retain the empty expander slot before their icon");

            TreeConnectorControl firstConnector = file.GetVisualDescendants()
                .OfType<TreeConnectorControl>()
                .Single();
            TreeConnectorControl secondConnector = secondFile.GetVisualDescendants()
                .OfType<TreeConnectorControl>()
                .Single();
            firstConnector.IsLastSibling.Should().BeFalse();
            secondConnector.IsLastSibling.Should().BeTrue(
                "data-bound containers must use their model's sibling index");

            TreeViewItem FindItem(string text)
                => fileTree.GetVisualDescendants().OfType<TreeViewItem>()
                    .Single(item => item.GetVisualDescendants().OfType<ContentPresenter>()
                        .Where(presenter => presenter.Name == "PART_HeaderPresenter"
                            && presenter.FindAncestorOfType<TreeViewItem>() == item)
                        .SelectMany(presenter => presenter.GetVisualDescendants().OfType<TextBlock>())
                        .Any(block => block.Text == text));

            double HeaderX(TreeViewItem item)
                => item.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(presenter => presenter.Name == "PART_HeaderPresenter"
                        && presenter.FindAncestorOfType<TreeViewItem>() == item)
                    .TranslatePoint(default, fileTree)!.Value.X;
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertRenderedIcons(IReadOnlyList<(GitItemStatus Item, IImage Expected)> cases)
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new();
        Window window = new() { Content = control, Width = 400, Height = 250 };
        ListBox files = control.FindControl<ListBox>("lstFiles")!;
        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        try
        {
            DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePathFlat;
            window.Show();
            foreach ((GitItemStatus item, IImage expected) in cases)
            {
                control.SetDiffs(null, new GitRevision(ObjectId.Random()), [item]);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                ListBoxItem row = files.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
                row.GetVisualDescendants().OfType<Image>().Single().Source.Should().BeSameAs(expected);
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    private static IEnumerable<DiffTreeNode> Flatten(DiffTreeNode node)
    {
        yield return node;
        foreach (DiffTreeNode child in node.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }
}
