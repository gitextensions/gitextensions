using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUIPluginInterfaces;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FileStatusSelectAllTests
{
    [AvaloniaTest]
    [TestCase(false, RawInputModifiers.Control)]
    [TestCase(true, RawInputModifiers.Control)]
    [TestCase(false, RawInputModifiers.Meta)]
    [TestCase(true, RawInputModifiers.Meta)]
    public void SelectAll_should_select_tree_folders_and_focus_the_first_row(bool fileTree, RawInputModifiers modifiers)
    {
        using AppSettingsTestScope settings = new();
        using FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        AppSettings.FileStatusMergeSingleItemWithFolder.Value = false;
        GitRevision revision = new(ObjectId.Random());
        GitItemStatus firstFile = new("first/one.cs") { IsTracked = true, IsChanged = true };
        GitItemStatus secondFile = new("second/two.cs") { IsTracked = true, IsChanged = true };
        control.SetDiffs(
            [
                new FileStatusWithDescription(null, revision, "First", [firstFile]),
                new FileStatusWithDescription(null, revision, "Second", [secondFile]),
            ],
            isFileTreeMode: fileTree);
        Window window = new() { Content = control, Width = 660, Height = 380 };
        TreeView tree = control.FindControl<TreeView>(fileTree ? "tvFiles" : "tvDiffFiles")!;

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TreeViewItem first = tree.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            TreeViewItem second = tree.ContainerFromIndex(1).Should().BeOfType<TreeViewItem>().Which;
            second.Focus().Should().BeTrue();
            tree.IsKeyboardFocusWithin.Should().BeTrue();

            window.KeyPress(Key.A, modifiers, PhysicalKey.A, keySymbol: "a");
            window.KeyRelease(Key.A, modifiers, PhysicalKey.A, keySymbol: "a");
            Dispatcher.UIThread.RunJobs();

            control.SelectedGitItems.Should().BeEquivalentTo([firstFile, secondFile]);
            first.IsSelected.Should().BeTrue();
            second.IsSelected.Should().BeTrue();
            first.IsFocused.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void SelectAll_should_expand_nested_folders_and_keep_the_viewport(bool fileTree)
    {
        using AppSettingsTestScope settings = new();
        FileStatusList control = new() { SelectionMode = SelectionMode.Multiple };
        GitItemStatus[] files =
        [
            new("folder/first.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree },
            new("folder/nested/second.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree },
            new("other/third.txt") { IsChanged = true, IsTracked = true, Staged = StagedStatus.WorkTree },
        ];
        control.SetDiffs(
        [
            new FileStatusWithDescription(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), "working tree", files),
        ], isFileTreeMode: fileTree);
        Window window = new() { Content = control, Width = 800, Height = 500 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            using var before = window.CaptureRenderedFrame();
            TreeView tree = control.FindControl<TreeView>(fileTree ? "tvFiles" : "tvDiffFiles")!;
            tree.IsVisible.Should().BeTrue();
            TreeViewItem[] roots = [.. tree.GetVisualDescendants().OfType<TreeViewItem>().Where(item => item.Level == 0)];
            roots.Should().NotBeEmpty();
            ContextMenu menu = tree.ContextMenu!;
            foreach (TreeViewItem root in roots.Where(root => root.Items.Count > 0))
            {
                tree.SelectedItem = root.DataContext;
                Control header = root.GetVisualDescendants().OfType<Control>()
                    .First(control => control.Name == "PART_HeaderPresenter");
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
            }

            tree.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            ScrollViewer scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            var offset = scroll.Offset;
            bool autoScroll = tree.AutoScrollToSelectedItem;
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, keySymbol: "a");
            Dispatcher.UIThread.RunJobs();
            using var after = window.CaptureRenderedFrame();

            tree.GetVisualDescendants().OfType<TreeViewItem>().Where(item => item.Items.Count > 0)
                .Should().OnlyContain(item => item.IsExpanded);
            control.SelectedGitItems.Should().BeEquivalentTo(files);
            tree.GetVisualDescendants().OfType<TreeViewItem>().Where(item => item.Items.Count == 0 && item.IsEffectivelyVisible)
                .Should().HaveCount(3);
            scroll.Offset.Should().Be(offset);
            tree.AutoScrollToSelectedItem.Should().Be(autoScroll);
        }
        finally
        {
            window.Close();
            (control as IDisposable)?.Dispose();
        }
    }
}
