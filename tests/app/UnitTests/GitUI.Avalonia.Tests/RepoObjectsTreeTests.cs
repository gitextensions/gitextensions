using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.LeftPanel;
using GitUI.LeftPanel.Interfaces;
using GitUI.ScriptsEngine;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class RepoObjectsTreeTests
{
    private JoinableTaskContext? _previousContext;
    private JoinableTaskContext _context = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        _previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        _context = new JoinableTaskContext(Thread.CurrentThread, SynchronizationContext.Current);
        ThreadHelper.JoinableTaskContext = _context;
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = _previousContext!;
            _context.Dispose();
        }
    }

    [AvaloniaTest]
    public void Repository_tree_item_accessible_name_should_follow_header_replacement_and_live_caption_changes()
    {
        NativeTreeViewItem item = new() { Header = RepoObjectsTree.CreateHeader("Branches", icon: null) };
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(item)!;

        peer.GetName().Should().Be("Branches");

        item.SetText("Local branches");

        peer.GetName().Should().Be("Local branches");

        item.Header = RepoObjectsTree.CreateHeader("Tags", icon: null);

        peer.GetName().Should().Be("Tags");
    }

    [AvaloniaTest]
    [TestCase("Escape")]
    [TestCase("Outside focus")]
    [TestCase("Owner closes")]
    [TestCase("Disposed")]
    public async Task Branch_search_dismissal_should_cancel_the_pending_suggestions(string dismiss)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        settings.EnableAllTrees();
        using RepoObjectsTree control = new();
        Button outside = new() { Content = "Outside the branch search" };
        DockPanel.SetDock(outside, Dock.Bottom);
        Window window = new() { Content = new DockPanel { Children = { outside, control } } };
        using ManualResetEventSlim release = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        Task? pending = null;
        try
        {
            window.Show();
            control.SetRefs([CreateRef("refs/heads/held-branch"), CreateRef("refs/heads/fresh-branch")]);
            SearchControl<string> search = control.GetVisualDescendants().OfType<SearchControl<string>>().Single();
            TextBox textBox = search.FindControl<TextBox>("txtSearchBox")!;
            ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
            FieldInfo candidates = typeof(SearchControl<string>).GetField("_getCandidates", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Func<string, IEnumerable<string>> actual = (Func<string, IEnumerable<string>>)candidates.GetValue(search)!;
            candidates.SetValue(search, (Func<string, IEnumerable<string>>)(query =>
            {
                if (query == "held")
                {
                    started.SetResult();
                    if (!release.Wait(timeout))
                    {
                        throw new TimeoutException("The test did not release the real File tree suggestion request.");
                    }
                }

                return actual(query);
            }));

            textBox.Focus().Should().BeTrue();
            textBox.Text = "held";
            pending = search.PendingSearch;
            await started.Task.WaitAsync(timeout);

            switch (dismiss)
            {
                case "Escape":
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    break;
                case "Outside focus":
                    outside.Focus().Should().BeTrue();
                    Dispatcher.UIThread.RunJobs();
                    break;
                case "Owner closes":
                    control.FindControl<Button>("btnSearch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    break;
                case "Disposed":
                    outside.Focus().Should().BeTrue();
                    ((IDisposable)control).Dispose();
                    Dispatcher.UIThread.RunJobs();
                    break;
            }

            release.Set();
            await pending.WaitAsync(timeout);
            results.IsVisible.Should().BeFalse();
            results.ItemCount.Should().Be(0);

            if (dismiss != "Disposed")
            {
                textBox.Focus().Should().BeTrue();
                textBox.Text = "fresh";
                await search.PendingSearch.WaitAsync(timeout);
                results.IsVisible.Should().BeTrue();
                results.Items.Should().Equal("fresh-branch");
            }
        }
        finally
        {
            release.Set();
            try
            {
                if (pending is not null)
                {
                    await pending.WaitAsync(timeout);
                }
            }
            finally
            {
                window.Close();
                settings.Restore();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Branch_search_should_suggest_a_real_paste_after_Enter(bool selectedTextAlreadyMatches)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        settings.EnableAllTrees();
        using RepoObjectsTree control = new();
        Window window = new() { Content = control };
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        IClipboard? clipboard = null;
        string? previousClipboardText = null;
        try
        {
            window.Show();
            control.SetRefs([CreateRef("refs/heads/same"), CreateRef("refs/heads/fresh-branch")]);
            SearchControl<string> search = control.GetVisualDescendants().OfType<SearchControl<string>>().Single();
            TextBox textBox = search.FindControl<TextBox>("txtSearchBox")!;
            ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
            textBox.Focus().Should().BeTrue();
            textBox.Text = selectedTextAlreadyMatches ? "same" : "unmatched";
            await search.PendingSearch.WaitAsync(timeout);
            results.SelectedItem.Should().Be(selectedTextAlreadyMatches ? "same" : null);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);

            TaskCompletionSource pasted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            search.TextChanged += (_, _) =>
            {
                if (search.Text == "fresh")
                {
                    pasted.TrySetResult();
                }
            };
            clipboard = window.Clipboard!;
            previousClipboardText = await clipboard.TryGetTextAsync();
            await clipboard.SetTextAsync("fresh");
            textBox.Focus().Should().BeTrue();
            textBox.SelectAll();
            RawInputModifiers pasteModifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.V, pasteModifier, PhysicalKey.V, keySymbol: "v");
            window.KeyRelease(Key.V, pasteModifier, PhysicalKey.V, keySymbol: "v");
            await pasted.Task.WaitAsync(timeout);
            await search.PendingSearch.WaitAsync(timeout);

            results.IsVisible.Should().BeTrue();
            results.Items.Should().Equal("fresh-branch");
        }
        finally
        {
            try
            {
                if (clipboard is not null)
                {
                    await clipboard.SetTextAsync(previousClipboardText);
                }
            }
            finally
            {
                window.Close();
                settings.Restore();
            }
        }
    }

    [AvaloniaTest]
    public async Task Branch_search_should_use_visible_root_children_and_exclude_revision_namespaces()
    {
        using TranslationTestScope translation = new("");
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        settings.EnableAllTrees();
        AppSettings.RepoObjectsTreeShowTags.Value = false;
        using RepoObjectsTree control = new();
        Window window = new() { Content = control, Width = 450, Height = 320 };
        try
        {
            window.Show();
            control.SetRefs(
            [
                CreateRef("refs/heads/Branches/visible-z"),
                CreateRef("refs/heads/Branches/visible"),
                CreateRef("refs/tags/Branches-hidden"),
            ]);
            SearchControl<string> search = control.GetVisualDescendants().OfType<SearchControl<string>>().Single();
            search.FocusSearchBox();
            search.FindControl<TextBox>("txtSearchBox")!.Text = "Branches";
            await search.PendingSearch.WaitAsync(TimeSpan.FromSeconds(10));

            ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
            results.IsVisible.Should().BeTrue();
            TreeViewItem branchRoot = control.GetTestAccessor().TreeView.Items.OfType<TreeViewItem>()
                .Single(item => item.Tag is LocalBranchTree);
            TreeViewItem branchNamespace = branchRoot.Items.OfType<TreeViewItem>().Single();
            string[] displayedBranches = branchNamespace.Items.OfType<TreeViewItem>()
                .Select(item => ((BaseRevisionNode)item.Tag!).FullPath)
                .ToArray();
            displayedBranches.Should().BeEquivalentTo(["Branches/visible", "Branches/visible-z"]);
            results.Items.Should().Equal(displayedBranches);

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // Headless hit testing reads the last composited frame, including its overlay layer.
            using IDisposable? shown = window.CaptureRenderedFrame();
            ListBoxItem second = results.ContainerFromIndex(1).Should().BeOfType<ListBoxItem>().Which;
            TopLevel.GetTopLevel(second).Should().BeSameAs(window);
            Point point = second.TranslatePoint(new Point(10, second.Bounds.Height / 2), window)!.Value;
            Visual hit = window.InputHitTest(point).Should().BeAssignableTo<Visual>().Which;
            hit.GetSelfAndVisualAncestors().Should().Contain(second, "suggestions must receive input above the underlying tree");
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            results.SelectedItem.Should().Be(displayedBranches[1]);
            results.IsVisible.Should().BeTrue("moving focus into the list must keep suggestions open");
            search.CloseDropdown();
            window.UpdateLayout();
            using IDisposable? dismissed = window.CaptureRenderedFrame();
            results.IsVisible.Should().BeFalse();
            Visual underlying = window.InputHitTest(point).Should().BeAssignableTo<Visual>().Which;
            underlying.GetSelfAndVisualAncestors().Should().Contain(control.GetTestAccessor().TreeView);
        }
        finally
        {
            window.Close();
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public async Task Controlled_tree_reload_should_not_wait_for_unrelated_global_work()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        TaskCompletionSource unrelated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadHelper.FileAndForget(unrelated.Task);
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            IGitRef reference = CreateRef("refs/heads/main");
            Stopwatch elapsed = Stopwatch.StartNew();
            control.SetRefs([reference]);
            elapsed.Stop();

            elapsed.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20),
                "waiting for this tree's load must not wait for an unrelated application operation");
            unrelated.Task.IsCompleted.Should().BeFalse("the fixture must not cancel or finish unrelated application work");
            control.GetTestAccessor().TreeView.Items.OfType<TreeViewItem>()
                .SelectMany(root => root.Items.OfType<TreeViewItem>())
                .Select(item => item.Tag).OfType<BaseRevisionNode>()
                .Should().ContainSingle(node => ReferenceEquals(node.GitRef, reference));
        }
        finally
        {
            unrelated.TrySetResult();
            try
            {
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);
            }
            finally
            {
                settings.Restore();
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public void Selected_tree_header_should_leave_the_expander_and_hierarchy_unpainted(bool focused)
    {
        TreeViewItem item = new() { Header = "Branches", Items = { new TreeViewItem { Header = "main" } }, IsExpanded = true };
        TreeView tree = new() { Classes = { "gitextensions-native-tree" }, Items = { item }, SelectedItem = item, Focusable = true };
        Button other = new() { Content = "Other" };
        StackPanel content = new() { Children = { tree, other } };
        Window window = new() { Width = 300, Height = 200, Content = content };
        window.Resources["GitExtensionsHighlightBackgroundBrush"] = new SolidColorBrush(Color.Parse("#0078D7"));
        window.Resources["GitExtensionsInactiveSelectionBackgroundBrush"] = new SolidColorBrush(Color.Parse("#BFCDDB"));
        try
        {
            window.Show();
            window.UpdateLayout();
            (focused ? (Avalonia.Input.InputElement)tree : other).Focus().Should().BeTrue();
            window.UpdateLayout();
            Grid header = item.GetVisualDescendants().OfType<Grid>()
                .Single(control => control.Name == "PART_NativeHeaderContent" && control.FindAncestorOfType<TreeViewItem>() == item);
            ContentPresenter label = item.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_HeaderPresenter" && control.FindAncestorOfType<TreeViewItem>() == item);
            header.Background.Should().BeNull("the native expander is outside the selected label rectangle");
            label.Background.Should().NotBeNull();
            Color selection = focused ? Color.Parse("#0078D7") : Color.Parse("#BFCDDB");
            ((SolidColorBrush)label.Background!).Color.Should().Be(selection);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Tree_toolbar_should_inherit_the_native_ControlText_role_and_update_when_it_changes()
    {
        RepoObjectsTree tree = new();
        tree.Resources["GitExtensionsControlForegroundBrush"] = new SolidColorBrush(Colors.Magenta);
        tree.Resources["GitExtensionsKnownColorControlTextBrush"] = new SolidColorBrush(Colors.White);
        Window window = new() { Width = 300, Height = 350, Content = tree };
        try
        {
            window.Show();
            window.UpdateLayout();
            StackPanel toolbar = tree.FindControl<StackPanel>("leftPanelToolStrip")!;
            tree.Foreground.Should().BeOfType<SolidColorBrush>().Which.Color.Should().Be(Colors.White);
            foreach (Button button in toolbar.Children.OfType<Button>())
            {
                button.Foreground.Should().BeOfType<SolidColorBrush>().Which.Color.Should().Be(Colors.White);
            }

            tree.Resources["GitExtensionsKnownColorControlTextBrush"] = new SolidColorBrush(Colors.Cyan);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            tree.Foreground.Should().BeOfType<SolidColorBrush>().Which.Color.Should().Be(Colors.Cyan);
            foreach (Button button in toolbar.Children.OfType<Button>())
            {
                button.Foreground.Should().BeOfType<SolidColorBrush>().Which.Color.Should().Be(Colors.Cyan);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Tree_should_accept_keyboard_focus_without_focusing_the_search_button()
    {
        RepoObjectsTree control = new();
        Window window = new() { Width = 360, Height = 560, Content = control };
        try
        {
            window.Show();
            window.UpdateLayout();
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.TreeView.Focus(NavigationMethod.Tab).Should().BeTrue();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            accessor.TreeView.IsKeyboardFocusWithin.Should().BeTrue();
            control.btnSearch.IsFocused.Should().BeFalse();
            accessor.GetSearchBox().Margin.Should().Be(default(Avalonia.Thickness));
            accessor.GetSearchBox().Bounds.Height.Should().Be(23);
            accessor.GetSearchBox().Bounds.Y.Should().BeApproximately(1, 0.5);
            CaptureNode root = new AvaloniaControlTreeReader(control, 1)
                .ReadPrimary(control, PixelSize.FromSize(control.Bounds.Size, 1)).Root;
            CaptureNode input = Descendants(root).Single(node => node.FieldName == "txtSearchBox");
            input.ClientSizeDip.Width.Should().Be(input.BoundsDip.Width);
            input.ClientSizeDip.Height.Should().Be(input.BoundsDip.Height);
            input.BorderStyle.Should().Be("FixedSingle");
            Descendants(root).Should().Contain(node => node.FieldName == "listBoxSearchResult" && node.Visible == false);
        }
        finally
        {
            window.Close();
        }

        return;

        static IEnumerable<CaptureNode> Descendants(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Tree_toolbar_should_keep_native_image_item_allocations()
    {
        RepoObjectsTree tree = new();
        Window window = new() { Width = 300, Height = 350, Content = tree };
        try
        {
            window.Show();
            window.UpdateLayout();
            StackPanel toolbar = tree.FindControl<StackPanel>("leftPanelToolStrip")!;
            toolbar.Children.Should().HaveCount(7);
            Grid search = tree.FindControl<Grid>("branchSearchPanel")!;
            IconButton searchButton = tree.FindControl<IconButton>("btnSearch")!;
            SearchControl<string> searchControl = tree.GetVisualDescendants().OfType<SearchControl<string>>().Single();
            TextBox searchEdit = searchControl.GetVisualDescendants().OfType<TextBox>().Single();
            foreach ((double scale, int width, int height, int stripHeight, int searchHeight, int buttonWidth, int buttonHeight, int editHeight) in new[]
            {
                (1.0, 23, 22, 25, 26, 26, 26, 23),
                (1.25, 29, 24, 27, 29, 36, 26, 27),
                (1.5, 34, 28, 33, 34, 42, 30, 31),
                (1.0, 23, 22, 25, 26, 26, 26, 23),
            })
            {
                window.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                (toolbar.Bounds.Height * scale).Should().BeApproximately(stripHeight, 0.01);
                (search.Bounds.Top * scale).Should().BeApproximately(stripHeight, 0.01);
                (search.Bounds.Height * scale).Should().BeApproximately(searchHeight, 0.01);
                (searchButton.Bounds.Width * scale).Should().BeApproximately(buttonWidth, 0.01);
                (searchButton.Bounds.Height * scale).Should().BeApproximately(buttonHeight, 0.01);
                (searchEdit.Bounds.Height * scale).Should().BeApproximately(editHeight, 0.01);
                for (int index = 0; index < toolbar.Children.Count; index++)
                {
                    Control item = toolbar.Children[index];
                    Point point = item.TranslatePoint(default, toolbar)!.Value;
                    (point.X * scale).Should().BeApproximately(index * width, 0.01);
                    (point.Y * scale).Should().BeApproximately(Math.Round(scale), 0.01);
                    (item.Bounds.Width * scale).Should().BeApproximately(width, 0.01);
                    (item.Bounds.Height * scale).Should().BeApproximately(height, 0.01);
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static readonly ObjectId StashId = ObjectId.Parse("3333333333333333333333333333333333333333");

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(Key.Space)]
    [TestCase(Key.Enter)]
    public void Tree_keyboard_navigation_should_wait_for_explicit_activation(Key activationKey)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs([CreateRef("refs/heads/main")], [], "main");
            TreeView tree = control.GetTestAccessor().TreeView;
            int navigations = 0;
            control.NodeSelectionChanged += (_, _) => navigations++;
            tree.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            tree.SelectedItem = tree.Items[1];

            navigations.Should().Be(0);
            tree.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = activationKey });
            navigations.Should().Be(1);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Refs_should_keep_the_WinForms_tree_boundaries_and_nested_paths()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs(
            [
                CreateRef("refs/heads/main"),
                CreateRef("refs/heads/feature/ui/buttons"),
                CreateRef("refs/remotes/origin/main", "origin"),
                CreateRef("refs/remotes/origin/feature/ui"),
                CreateRef("refs/tags/release/v1"),
            ], [], "main");

            TreeViewItem[] roots = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>().ToArray();
            roots.Should().HaveCount(6);
            HeaderText(roots[0]).Should().Be("Branches");
            HeaderText(roots[1]).Should().Be("Remotes");
            HeaderText(roots[2]).Should().Be("Worktrees");
            HeaderText(roots[3]).Should().Be("Tags");
            HeaderText(roots[4]).Should().Be("Submodules");
            HeaderText(roots[5]).Should().Be("Stashes");

            TreeViewItem main = roots[0].Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "main");
            HeaderLabel(main).FontWeight.Should().Be(FontWeight.Bold);
            TreeViewItem feature = roots[0].Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "feature");
            TreeViewItem ui = feature.Items.Cast<TreeViewItem>().Single();
            TreeViewItem buttons = ui.Items.Cast<TreeViewItem>().Single();
            HeaderText(ui).Should().Be("ui");
            HeaderText(buttons).Should().Be("buttons");

            TreeViewItem origin = roots[1].Items.Cast<TreeViewItem>().Single();
            HeaderText(origin).Should().Be("origin");
            origin.Items.Cast<TreeViewItem>().Should().Contain(item => HeaderText(item) == "main");
            HeaderText(roots[3].Items.Cast<TreeViewItem>().Single()).Should().Be("release");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void SetRefs_should_restore_selection_without_navigating_the_revision_grid(bool removeSelectedBranch)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitRef[] refs = [CreateRef("refs/heads/main"), CreateRef("refs/tags/v1")];
            RepoObjectsTree control = new();
            control.SetRefs(refs, [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeView tree = accessor.TreeView;
            TreeViewItem[] roots = tree.Items.Cast<TreeViewItem>().ToArray();
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            roots[0].IsExpanded = false;
            roots[3].IsExpanded = true;
            int selectionChanges = 0;
            control.NodeSelectionChanged += (_, _) => selectionChanges++;

            control.SetRefs(removeSelectedBranch ? [refs[1]] : refs, [], "main");

            selectionChanges.Should().Be(0);
            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo(
                removeSelectedBranch ? new[] { "v1" } : ["main", "v1"]);
            tree.SelectedItems!.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("v1");
            roots = tree.Items.Cast<TreeViewItem>().ToArray();
            roots[0].IsExpanded.Should().BeFalse();
            roots[3].IsExpanded.Should().BeTrue();
            tree.SelectedItem = roots[0];
            selectionChanges.Should().BeGreaterThan(0, "real selection must still navigate after refresh");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void UpdateNodes_should_restore_selection_notifications_after_a_nested_failure()
    {
        RepoObjectsTree control = new();
        control.SetRefs([CreateRef("refs/heads/main")]);
        int selectionChanges = 0;
        control.NodeSelectionChanged += (_, _) => selectionChanges++;
        Action update = () => control.UpdateNodes(() =>
            control.UpdateNodes(() => throw new InvalidOperationException("Test refresh failure")));

        update.Should().Throw<InvalidOperationException>();
        TreeView tree = control.GetTestAccessor().TreeView;
        tree.SelectedItem = tree.Items.Cast<TreeViewItem>().First();
        selectionChanges.Should().Be(1);
    }

    [AvaloniaTest]
    public void SelectNode_should_match_single_control_and_shift_selection_semantics()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs(
            [
                CreateRef("refs/heads/main"),
                CreateRef("refs/heads/feature/one"),
                CreateRef("refs/heads/feature/two"),
            ], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();

            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<BranchPathNode>(["Branches", "feature"], multiple: true, includingDescendants: true);

            accessor.GetLogicalSelection().Select(HeaderText)
                .Should().BeEquivalentTo("main", "feature", "one", "two");
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("feature");
            accessor.GetLogicalSelection().Should().OnlyContain(item => HeaderLabel(item).TextDecorations == TextDecorations.Underline);

            accessor.SelectNode<BranchPathNode>(["Branches", "feature"], multiple: true, includingDescendants: true);
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("main");
            accessor.TreeView.SelectedItems.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("feature");

            accessor.SelectNode<LocalBranchNode>(["Branches", "feature", "one"]);
            accessor.TreeView.SelectedItems.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("one");
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("one");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(Key.Space)]
    [TestCase(Key.Enter)]
    public void Keyboard_caret_and_activation_should_preserve_logical_multi_selection(Key activationKey)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs([CreateRef("refs/heads/main"), CreateRef("refs/heads/feature"), CreateRef("refs/tags/v1")], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            TreeViewItem feature = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item) == "feature");
            accessor.TreeView.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            accessor.TreeView.SelectedItem = feature;
            accessor.TreeView.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = activationKey });

            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo("main", "v1");
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().Equal(feature);
            HeaderLabel(feature).TextDecorations.Should().BeNull();
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Refresh_should_restore_logical_flags_and_an_independent_caret()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitRef[] refs = [CreateRef("refs/heads/main"), CreateRef("refs/heads/feature"), CreateRef("refs/tags/v1")];
            RepoObjectsTree control = new();
            control.SetRefs(refs, [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.GetLogicalSelection().Should().BeEmpty("initial current-branch highlighting is not source logical multi-selection");
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            accessor.TreeView.SelectedItem = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item) == "feature");

            control.SetRefs(refs, [], "main");

            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo("main", "v1");
            HeaderText((TreeViewItem)accessor.TreeView.SelectedItem!).Should().Be("feature");
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().ContainSingle();
            accessor.GetLogicalSelection().Should().OnlyContain(item => HeaderLabel(item).TextDecorations == TextDecorations.Underline);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [TestCase("keyboard", false)]
    [TestCase("keyboard", true)]
    [TestCase("programmatic", false)]
    [TestCase("programmatic", true)]
    [TestCase("double-click", false)]
    [TestCase("double-click", true)]
    [TestCase("expander", false)]
    [TestCase("expander", true)]
    public void Remote_node_should_cancel_expansion_before_publishing_it(string route, bool initiallyExpanded)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        Window window = new() { Width = 350, Height = 400 };
        try
        {
            settings.EnableAllTrees();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/remotes/origin/main", "origin")]);
            TreeViewItem remote = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => item.Tag is RemoteBranchTree).Items.Cast<TreeViewItem>().Single();
            remote.Tag.Should().BeOfType<RemoteRepoNode>();
            remote.IsExpanded = initiallyExpanded;
            window.Content = control;
            window.Show();
            window.UpdateLayout();
            Point position = HeaderLabel(remote).TranslatePoint(new Point(5, 8), window)!.Value;
            ToggleButton expander = remote.GetVisualDescendants().OfType<ToggleButton>().First();
            Point expanderPosition = expander.TranslatePoint(new Point(expander.Bounds.Width / 2, expander.Bounds.Height / 2), window)!.Value;
            int changes = 0;
            remote.Expanded += (_, _) => changes++;
            remote.Collapsed += (_, _) => changes++;

            window.MouseDown(position, MouseButton.Left);
            window.MouseUp(position, MouseButton.Left);
            switch (route)
            {
                case "keyboard":
                    Key key = initiallyExpanded ? Key.Left : Key.Right;
                    PhysicalKey physicalKey = initiallyExpanded ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight;
                    window.KeyPress(key, RawInputModifiers.None, physicalKey, keySymbol: null);
                    window.KeyRelease(key, RawInputModifiers.None, physicalKey, keySymbol: null);
                    break;
                case "programmatic":
                    remote.IsExpanded = !initiallyExpanded;
                    break;
                case "expander":
                    window.MouseDown(expanderPosition, MouseButton.Left);
                    window.MouseUp(expanderPosition, MouseButton.Left);
                    break;
                default:
                    window.MouseDown(position, MouseButton.Left);
                    window.MouseUp(position, MouseButton.Left);
                    break;
            }

            remote.IsExpanded.Should().Be(initiallyExpanded);
            expander.IsChecked.Should().Be(initiallyExpanded, "the chevron must show the actual expansion state after cancellation");
            changes.Should().Be(0, "a cancelled native transition never publishes Expanded or Collapsed");
            commands.Received(route == "double-click" ? 1 : 0).StartRemotesDialog(control, "origin");

            remote.IsExpanded = !initiallyExpanded;
            remote.IsExpanded.Should().Be(!initiallyExpanded, "the source consumes its recent press before notifying consumers");
            changes.Should().Be(1);
        }
        finally
        {
            window.Close();
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Pointer_ctrl_and_right_click_should_keep_one_caret_and_independent_logical_flags()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        bool confirmCheckout = AppSettings.ConfirmBranchCheckout.Value;
        Window window = new() { Width = 350, Height = 450 };
        try
        {
            settings.EnableAllTrees();
            AppSettings.ConfirmBranchCheckout.Value = false;
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/main"), CreateRef("refs/heads/feature")], [], "main");
            window.Content = control;
            window.Show();
            window.UpdateLayout();
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem[] leaves = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>().ToArray();
            TreeViewItem main = leaves.Single(item => HeaderText(item) == "main");
            TreeViewItem feature = leaves.Single(item => HeaderText(item) == "feature");
            ClickNode(main, MouseButton.Left, RawInputModifiers.None);
            ClickNode(feature, MouseButton.Left, RawInputModifiers.Control);
            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo("main", "feature");
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().Equal(feature);
            ClickNode(feature, MouseButton.Left, RawInputModifiers.Control);
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("main");
            accessor.TreeView.SelectedItem.Should().BeSameAs(feature, "Ctrl toggles the logical flag, never the native caret");
            ClickNode(main, MouseButton.Right, RawInputModifiers.None);
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("main");
            accessor.TreeView.SelectedItem.Should().BeSameAs(main);
        }
        finally
        {
            window.Close();
            AppSettings.ConfirmBranchCheckout.Value = confirmCheckout;
            settings.Restore();
        }

        return;

        void ClickNode(TreeViewItem item, MouseButton button, RawInputModifiers modifiers)
        {
            Point position = HeaderLabel(item).TranslatePoint(new Point(5, 8), window)!.Value;
            window.MouseDown(position, button, modifiers);
            window.MouseUp(position, button, modifiers);
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Search_should_follow_breadth_first_order_without_changing_logical_flags()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs([CreateRef("refs/heads/match/deep"), CreateRef("refs/tags/match")], [], "");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SelectNode<LocalBranchNode>(["Branches", "match", "deep"]);
            accessor.GetSearchBox().Text = "match";
            // The source consumes the initial changed flag on the second search, after
            // a nonempty result exists, and only then starts rotating that result list.
            accessor.Search();
            List<NodeBase> matches = [];
            for (int index = 0; index < 4; index++)
            {
                accessor.Search();
                matches.Add((NodeBase)((TreeViewItem)accessor.TreeView.SelectedItem!).Tag!);
            }

            matches.Select(node => node.SearchText).Should().Equal("match", "match", "match/deep", "match");
            matches[0].Should().BeOfType<BranchPathNode>();
            matches[1].Should().BeOfType<TagNode>();
            matches[2].Should().BeOfType<LocalBranchNode>();
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("deep");
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().ContainSingle();
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Editing_search_should_retain_old_node_colors_until_search_runs_and_should_not_trim_criteria()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs([CreateRef("refs/heads/feature")]);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.GetSearchBox().Text = "feature";
            accessor.Search();
            TreeViewItem match = (TreeViewItem)accessor.TreeView.SelectedItem!;
            match.Classes.Should().Contain("repo-search-result");
            accessor.GetSearchBox().Text = " feature ";
            match.Classes.Should().Contain("repo-search-result", "the source only marks changed criteria until the next search command");
            accessor.Search();
            match.Classes.Should().NotContain("repo-search-result");
            match.Classes.Should().Contain("repo-search-cleared");
            match.Classes.Should().Contain("repo-search-foreground", "source clear resets BackColor, not ForeColor");
            accessor.TreeView.SelectedItem.Should().BeSameAs(match);
            ((NodeBase)match.Tag!).ApplyStyle();
            match.Classes.Should().NotContain("repo-search-foreground", "BaseRevisionNode reapplies its own ForeColor");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Search_palette_should_paint_only_the_native_image_label_and_preserve_selected_precedence(bool dark, bool focused)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        RepoObjectsTree control = new();
        Window window = new() { Width = 360, Height = 420, Content = control };
        try
        {
            settings.EnableAllTrees();
            control.SetRefs([CreateRef("refs/heads/feature")]);
            Color info = Color.Parse(dark ? "#50503C" : "#FFFFE1");
            Color text = Color.Parse(dark ? "#BEBEBE" : "#000000");
            Color backdrop = Color.Parse(dark ? "#323232" : "#FFFFFF");
            Color selected = Color.Parse(dark ? "#626262" : "#CCE8FF");
            window.Resources["GitExtensionsNativeTreeSearchBackgroundBrush"] = new SolidColorBrush(info);
            window.Resources["GitExtensionsNativeTreeSearchForegroundBrush"] = new SolidColorBrush(text);
            window.Resources["GitExtensionsNativeTreeDefaultBackgroundBrush"] = new SolidColorBrush(backdrop);
            window.Resources["GitExtensionsNativeTreeSelectionBackgroundBrush"] = new SolidColorBrush(selected);
            window.Show();
            window.UpdateLayout();
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.GetSearchBox().Text = "feature";
            accessor.Search();
            TreeViewItem match = (TreeViewItem)accessor.TreeView.SelectedItem!;
            (focused ? (InputElement)accessor.TreeView : control.btnSearch).Focus().Should().BeTrue();
            window.UpdateLayout();
            Border selection = match.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_NativeSelectionBorder" && border.FindAncestorOfType<TreeViewItem>() == match);
            Grid header = match.GetVisualDescendants().OfType<Grid>()
                .Single(grid => grid.Name == "PART_NativeHeaderContent" && grid.FindAncestorOfType<TreeViewItem>() == match);
            ((SolidColorBrush)selection.Background!).Color.Should().Be(focused ? selected : info);
            header.Background.Should().BeNull("the native search color does not paint the hierarchy or the remainder of the row");
            if (!focused)
            {
                ((SolidColorBrush)HeaderLabel(match).Foreground!).Color.Should().Be(text);
                accessor.GetSearchBox().Text = string.Empty;
                accessor.Search();
                ((SolidColorBrush)selection.Background!).Color.Should().Be(backdrop);
                ((SolidColorBrush)HeaderLabel(match).Foreground!).Color.Should().Be(text);
            }
        }
        finally
        {
            window.Close();
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void SetRefs_should_select_the_current_branch_when_the_previous_selection_disappears()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs(
            [
                CreateRef("refs/heads/main"),
                CreateRef("refs/heads/feature"),
            ], [], "main");
            TreeView tree = control.GetTestAccessor().TreeView;
            TreeViewItem branches = tree.Items.Cast<TreeViewItem>().First();
            tree.SelectedItems!.Clear();
            tree.SelectedItem = branches.Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "feature");

            control.SetRefs([CreateRef("refs/heads/main")], [], "main");

            tree.SelectedItems.Cast<TreeViewItem>().Should().ContainSingle();
            HeaderText(tree.SelectedItems.Cast<TreeViewItem>().Single()).Should().Be("main");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Module_change_should_clear_selection_and_restore_first_load_expansion_rules()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string parentPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-module-change-{Guid.NewGuid():N}");
            string oldPath = Path.Combine(parentPath, "old");
            string newPath = Path.Combine(parentPath, "new");
            GitWorktree oldMain = new(oldPath, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false);
            GitWorktree newMain = new(newPath, GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "main", IsDeleted: false);
            GitWorktree linked = new(Path.Combine(parentPath, "new-feature"), GitWorktreeHeadType.Branch, "3333333333333333333333333333333333333333", "feature", IsDeleted: false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs(
                [CreateRef("refs/heads/main")],
                [],
                "main",
                [],
                [],
                Substitute.For<IConfigFileRemoteSettingsManager>(),
                [oldMain],
                oldPath);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem worktrees = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            worktrees.IsExpanded = false;
            accessor.TreeView.SelectedItem = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>().Single();

            source.UICommandsChanged += Raise.Event<EventHandler<GitUICommandsChangedEventArgs>>(
                source,
                new GitUICommandsChangedEventArgs(commands));

            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().BeEmpty();
            accessor.SetWorktrees([newMain, linked], newPath);
            worktrees.IsExpanded.Should().BeTrue(
                "the source reapplies first-load expansion after changing repositories");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void SetRefs_should_not_carry_selection_or_expansion_between_repositories()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string parentPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-repository-state-{Guid.NewGuid():N}");
            string oldPath = Path.Combine(parentPath, "old");
            string newPath = Path.Combine(parentPath, "new");
            RepoObjectsTree control = new();
            control.SetRefs(
                [CreateRef("refs/heads/main"), CreateRef("refs/heads/old-feature")],
                [],
                "main",
                [],
                [],
                Substitute.For<IConfigFileRemoteSettingsManager>(),
                [],
                oldPath);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem branches = accessor.TreeView.Items.Cast<TreeViewItem>().First();
            branches.IsExpanded = false;
            accessor.TreeView.SelectedItem = branches.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item) == "old-feature");

            control.SetRefs(
                [CreateRef("refs/heads/new-main")],
                [],
                "new-main",
                [],
                [],
                Substitute.For<IConfigFileRemoteSettingsManager>(),
                [],
                newPath);

            branches = accessor.TreeView.Items.Cast<TreeViewItem>().First();
            branches.IsExpanded.Should().BeTrue();
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().ContainSingle();
            HeaderText(accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Single()).Should().Be("new-main");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Search_should_cycle_matching_nodes_and_expand_their_paths()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs(
            [
                CreateRef("refs/heads/feature/buttons"),
                CreateRef("refs/tags/release/buttons"),
            ]);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.GetSearchBox().Text = "buttons";

            accessor.Search();
            TreeViewItem first = (TreeViewItem)accessor.TreeView.SelectedItem!;
            HeaderText(first).Should().Be("buttons");
            ((NodeBase)first.Tag!).Parent!.TreeViewNode.IsExpanded.Should().BeTrue();

            accessor.Search();
            accessor.TreeView.SelectedItem.Should().BeSameAs(first, "the source consumes initial changed criteria only after results exist");
            accessor.Search();
            TreeViewItem second = (TreeViewItem)accessor.TreeView.SelectedItem!;
            second.Should().NotBeSameAs(first);
            HeaderText(second).Should().Be("buttons");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Disabled_trees_should_exclude_but_remember_their_logical_selection()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitRef[] refs = [CreateRef("refs/heads/main"), CreateRef("refs/tags/v1")];
            RepoObjectsTree control = new();
            control.SetRefs(refs);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            control.tsbShowTags.IsChecked = false;
            Click(control.tsbShowTags);
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("main");

            control.SetRefs(refs);
            accessor.GetLogicalSelection().Select(HeaderText).Should().Equal("main");
            control.tsbShowTags.IsChecked = true;
            Click(control.tsbShowTags);
            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo("main", "v1");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Non_revision_search_should_use_the_displayed_caption_not_a_hidden_absolute_path()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string parentPath = Path.Combine(Path.GetTempPath(), "hidden-search-prefix");
            string mainPath = Path.Combine(parentPath, "main");
            RepoObjectsTree control = new();
            control.SetRefs([], []);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SetWorktrees([new GitWorktree(mainPath, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false)], mainPath);
            TreeViewItem worktrees = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            TreeViewItem main = worktrees.Items.Cast<TreeViewItem>().Single();
            HeaderText(main).Should().NotContain("hidden-search-prefix");
            accessor.TreeView.SelectedItem = worktrees;
            accessor.GetSearchBox().Text = "hidden-search-prefix";
            accessor.Search();
            accessor.TreeView.SelectedItem.Should().BeSameAs(worktrees);
            main.Classes.Should().NotContain("repo-search-result");

            accessor.GetSearchBox().Text = "main";
            accessor.Search();
            accessor.TreeView.SelectedItem.Should().BeSameAs(main);
            main.Classes.Should().Contain("repo-search-result");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Category_visibility_and_order_should_use_the_existing_settings()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            control.SetRefs([], []);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();

            control.tsbShowTags.IsChecked = false;
            Click(control.tsbShowTags);
            AppSettings.RepoObjectsTreeShowTags.Value.Should().BeFalse();
            accessor.TreeView.Items.Cast<TreeViewItem>().Select(HeaderText).Should().NotContain(text => text.StartsWith("Tags", StringComparison.Ordinal));

            control.tsbShowTags.IsChecked = true;
            Click(control.tsbShowTags);
            TreeViewItem tags = accessor.TreeView.Items.Cast<TreeViewItem>().Single(item => HeaderText(item).StartsWith("Tags", StringComparison.Ordinal));
            SelectNode<TagTree>(accessor, tags);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            MenuItem moveUp = accessor.GetActionMenuItem("MoveUp");
            moveUp.IsVisible.Should().BeTrue();
            int previousTagIndex = AppSettings.RepoObjectsTreeTagsIndex;
            int previousWorktreeIndex = AppSettings.RepoObjectsTreeWorktreesIndex;
            Click(moveUp);
            AppSettings.RepoObjectsTreeTagsIndex.Value.Should().Be(previousWorktreeIndex);
            AppSettings.RepoObjectsTreeWorktreesIndex.Value.Should().Be(previousTagIndex);

            control.tsbShowSubmodules.IsChecked = false;
            Click(control.tsbShowSubmodules);
            AppSettings.RepoObjectsTreeShowSubmodules.Value.Should().BeFalse();
            accessor.TreeView.Items.Cast<TreeViewItem>().Select(HeaderText).Should().NotContain(text => text.StartsWith("Submodules", StringComparison.Ordinal));

            control.tsbShowWorktrees.IsChecked = false;
            Click(control.tsbShowWorktrees);
            AppSettings.RepoObjectsTreeShowWorktrees.Value.Should().BeFalse();
            accessor.TreeView.Items.Cast<TreeViewItem>().Select(HeaderText).Should().NotContain(text => text.StartsWith("Worktrees", StringComparison.Ordinal));
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.4")]
    public void Local_branch_context_actions_should_route_to_the_existing_commands()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/feature")], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem branch = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>().Single();

            SelectNode<LocalBranchNode>(accessor, branch);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            accessor.GetActionMenuItem("Copy").Should().BeOfType<CopyContextMenuItem>();
            MenuItem reset = accessor.GetActionMenuItem("Reset");
            MenuItem rename = accessor.GetActionMenuItem("RenameBranch");
            MenuItem delete = accessor.GetActionMenuItem("DeleteBranch");
            reset.IsVisible.Should().BeTrue();
            reset.Header.Should().Be("Re_set current branch to here...");
            rename.IsVisible.Should().BeTrue();
            delete.IsVisible.Should().BeTrue();
            Click(reset);
            Click(rename);
            Click(delete);

            commands.Received(1).StartResetCurrentBranchDialog(control, "feature");
            commands.Received(1).StartRenameDialog(control, "feature");
            commands.Received(1).StartDeleteBranchDialog(control, "feature");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Local_branch_actions_should_preserve_the_target_and_return_each_command_result([Values] bool success)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        bool confirmCheckout = AppSettings.ConfirmBranchCheckout.Value;
        try
        {
            settings.EnableAllTrees();
            AppSettings.ConfirmBranchCheckout.Value = false;
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            const string branch = "topic/feature";
            control.SetRefs([CreateRef($"refs/heads/{branch}")], [], "main");
            TreeViewItem root = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>().First();
            TreeViewItem folder = root.Items.Cast<TreeViewItem>().Single();
            LocalBranchNode node = folder.Items.Cast<TreeViewItem>().Single().Tag.Should().BeOfType<LocalBranchNode>().Which;
            commands.StartCheckoutBranch(control, branch, remote: false).Returns(success);
            commands.StartCreateBranchDialog(control, branch).Returns(success);
            commands.StartMergeBranchDialog(control, branch).Returns(success);
            commands.StartRenameDialog(control, branch).Returns(success);
            commands.StartDeleteBranchDialog(control, branch).Returns(success);

            node.Checkout().Should().Be(success);
            node.CreateBranch().Should().Be(success);
            node.Merge().Should().Be(success);
            node.Rename().Should().Be(success);
            node.Delete().Should().Be(success);

            commands.Received(1).StartCheckoutBranch(control, branch, remote: false);
            commands.Received(1).StartCreateBranchDialog(control, branch);
            commands.Received(1).StartMergeBranchDialog(control, branch);
            commands.Received(1).StartRenameDialog(control, branch);
            commands.Received(1).StartDeleteBranchDialog(control, branch);
        }
        finally
        {
            AppSettings.ConfirmBranchCheckout.Value = confirmCheckout;
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Context_actions_should_use_the_highlighted_caret_with_the_original_logical_selection_count(int logicalSelectionCount)
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/main"), CreateRef("refs/heads/feature"), CreateRef("refs/tags/v1")], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            if (logicalSelectionCount > 0)
            {
                accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            }

            if (logicalSelectionCount > 1)
            {
                accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            }

            TreeViewItem feature = accessor.TreeView.Items.Cast<TreeViewItem>().First().Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item) == "feature");
            accessor.TreeView.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            accessor.TreeView.SelectedItem = feature;
            accessor.TreeView.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

            accessor.GetLogicalSelection().Should().HaveCount(logicalSelectionCount);
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().Equal(feature);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Any(item => item.IsVisible && item.IsEnabled).Should().Be(logicalSelectionCount > 0);
            accessor.GetActionMenuItem("Reset").IsVisible.Should().Be(logicalSelectionCount == 1);
            accessor.GetActionMenuItem("Copy").IsVisible.Should().Be(logicalSelectionCount == 1);
            accessor.GetActionMenuItem("Filter").IsVisible.Should().Be(logicalSelectionCount > 0);
            if (logicalSelectionCount == 1)
            {
                Click(accessor.GetActionMenuItem("Reset"));
                commands.Received(1).StartResetCurrentBranchDialog(control, "feature");
            }
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.3")]
    [Category("P4.4")]
    public void Ref_nodes_should_expose_the_original_action_interfaces_and_missing_routes()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs(
            [
                CreateRef("refs/heads/main"),
                CreateRef("refs/remotes/origin/feature", "origin"),
                CreateRef("refs/tags/v1"),
            ], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem[] roots = [.. accessor.TreeView.Items.Cast<TreeViewItem>()];
            TreeViewItem local = roots.Single(item => HeaderText(item).StartsWith("Branches", StringComparison.Ordinal)).Items.Cast<TreeViewItem>().Single();
            TreeViewItem remote = roots.Single(item => HeaderText(item).StartsWith("Remotes", StringComparison.Ordinal)).Items.Cast<TreeViewItem>().Single().Items.Cast<TreeViewItem>().Single();
            TreeViewItem tag = roots.Single(item => HeaderText(item).StartsWith("Tags", StringComparison.Ordinal)).Items.Cast<TreeViewItem>().Single();

            local.Tag.Should().BeAssignableTo<IGitRefActions>();
            local.Tag.Should().BeAssignableTo<ICanRename>();
            local.Tag.Should().BeAssignableTo<ICanDelete>();
            remote.Tag.Should().BeAssignableTo<IGitRefActions>();
            remote.Tag.Should().BeAssignableTo<ICanDelete>();
            tag.Tag.Should().BeAssignableTo<IGitRefActions>();
            tag.Tag.Should().BeAssignableTo<ICanDelete>();

            SelectNode<RemoteBranchNode>(accessor, remote);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            accessor.GetActionMenuItem("DeleteRemoteBranch").IsVisible.Should().BeTrue();
            Click(accessor.GetActionMenuItem("DeleteRemoteBranch"));

            SelectNode<TagNode>(accessor, tag);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            accessor.GetActionMenuItem("CheckoutTag").IsVisible.Should().BeTrue();
            Click(accessor.GetActionMenuItem("CheckoutTag"));

            commands.Received(1).StartDeleteRemoteBranchDialog(control, "origin/feature");
            commands.Received(1).StartCheckoutRevisionDialog(control, "v1");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.4")]
    public void Resort_refs_should_requery_each_ref_tree_and_preserve_loaded_context()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        string prioritizedBranches = AppSettings.PrioritizedBranchNames;
        try
        {
            settings.EnableAllTrees();
            AppSettings.PrioritizedBranchNames.Value = "main";
            RepoObjectsTree control = new();
            control.SetRefs([CreateRef("refs/heads/main")], [CreateStash()], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem[] originalRoots = [.. accessor.TreeView.Items.Cast<TreeViewItem>()];
            TreeViewItem originalBranches = originalRoots.Single(item => HeaderText(item).StartsWith("Branches", StringComparison.Ordinal));
            TreeViewItem originalCurrentBranch = originalBranches.Items.Cast<TreeViewItem>().Single();
            originalBranches.IsExpanded = true;
            accessor.TreeView.SelectedItem = originalCurrentBranch;
            List<RefsFilter> requestedFilters = [];

            control.ResortRefs(filter =>
            {
                lock (requestedFilters)
                {
                    requestedFilters.Add(filter);
                }

                return filter switch
                {
                    RefsFilter.Heads =>
                    [
                        CreateRef("refs/heads/z-last"),
                        CreateRef("refs/heads/main"),
                        CreateRef("refs/heads/a-first"),
                    ],
                    RefsFilter.Remotes => [CreateRef("refs/remotes/origin/main", "origin")],
                    RefsFilter.Tags => [CreateRef("refs/tags/v1")],
                    _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, null),
                };
            });

            RepoObjectsTreeTestExtensions.WaitForLoading(control);
            requestedFilters.Should().BeEquivalentTo([RefsFilter.Heads, RefsFilter.Remotes, RefsFilter.Tags],
                "like the original, each ref tree requeries its refs on its own background load");
            TreeViewItem[] roots = [.. accessor.TreeView.Items.Cast<TreeViewItem>()];
            roots.Should().Equal(originalRoots);
            TreeViewItem branches = roots.Single(item => HeaderText(item).StartsWith("Branches", StringComparison.Ordinal));
            branches.Should().BeSameAs(originalBranches);
            branches.IsExpanded.Should().BeTrue();
            branches.Items.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("main", "z-last", "a-first");
            TreeViewItem currentBranch = branches.Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "main");
            HeaderLabel(currentBranch).FontWeight.Should().Be(FontWeight.Bold);
            accessor.TreeView.SelectedItems!.Cast<TreeViewItem>().Should().Contain(currentBranch);
            HeaderText(roots.Single(item => HeaderText(item).StartsWith("Stashes", StringComparison.Ordinal))).Should().Be("Stashes");
        }
        finally
        {
            AppSettings.PrioritizedBranchNames.Value = prioritizedBranches;
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Async_owner_reload_should_restore_same_name_caret_and_logical_filters_without_transient_activation()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            module.IsValidGitWorkingDir().Returns(true);
            IBrowseRepo browseRepo = Substitute.For<IBrowseRepo>();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.BrowseRepo.Returns(browseRepo);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/main"), CreateRef("refs/heads/feature"), CreateRef("refs/tags/v1")], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem[] originalRoots = [.. accessor.TreeView.Items.Cast<TreeViewItem>()];
            TreeViewItem branches = originalRoots.First();
            LocalBranchTree branchTree = (LocalBranchTree)branches.Tag!;
            TreeViewItem originalMain = branches.Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "main");
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            accessor.TreeView.SelectedItem = originalMain;
            browseRepo.ClearReceivedCalls();
            int selectionEvents = 0;
            control.NodeSelectionChanged += (_, _) => selectionEvents++;
            Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs = _ => [CreateRef("refs/heads/main"), CreateRef("refs/heads/feature")];
            Func<Func<RefsFilter, IReadOnlyList<IGitRef>>, CancellationToken, Task<Nodes>> loadNodes = async (refs, token) =>
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                Nodes loaded = new(branchTree);
                foreach (IGitRef gitRef in refs(RefsFilter.Heads))
                {
                    loaded.AddNode(new LocalBranchNode(branchTree, gitRef.ObjectId, gitRef.Name, gitRef.Name == "main", visible: true));
                }

                return loaded;
            };

            // Exercise the actual protected source-shaped async reload boundary on
            // the owner's real branch tree, without adding a production test API.
            MethodInfo reload = typeof(Tree).GetMethod("ReloadNodesDetached", BindingFlags.Instance | BindingFlags.NonPublic)!;
            JoinableTask operation = (JoinableTask)reload.Invoke(branchTree, [loadNodes, getRefs])!;
            await operation.JoinAsync();
            Dispatcher.UIThread.RunJobs();

            TreeViewItem refreshedMain = branches.Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "main");
            refreshedMain.Should().BeSameAs(originalMain, "like the original, an equal node recycles the existing item");
            accessor.TreeView.Items.Cast<TreeViewItem>().Should().Equal(originalRoots);
            accessor.TreeView.SelectedItem.Should().BeSameAs(refreshedMain);
            accessor.TreeView.SelectedItems.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(refreshedMain);
            accessor.GetLogicalSelection().Select(HeaderText).Should().BeEquivalentTo(["main", "v1"]);
            foreach (TreeViewItem item in accessor.GetLogicalSelection())
            {
                HeaderLabel(item).TextDecorations.Should().BeSameAs(TextDecorations.Underline);
            }

            selectionEvents.Should().Be(0);
            browseRepo.DidNotReceiveWithAnyArgs().GoToRef(default!, default, default);
            TreeViewItem feature = branches.Items.Cast<TreeViewItem>().Single(item => HeaderText(item) == "feature");

            branches.Items.Remove(refreshedMain);

            accessor.TreeView.SelectedItem.Should().BeSameAs(feature);
            selectionEvents.Should().Be(1, "ordinary deletion is no longer inside the owner's source suppression boundary");
            browseRepo.Received(1).GoToRef("feature", showNoRevisionMsg: true, toggleSelection: false);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.3")]
    public void Node_collection_and_hotkeys_should_preserve_the_original_tree_contract()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
            loader.LoadHotkeys(RepoObjectsTree.HotkeySettingsName).Returns(
            [
                new HotkeyCommand((int)RepoObjectsTree.Command.Delete, nameof(RepoObjectsTree.Command.Delete))
                {
                    KeyData = WinFormsShims.Keys.Delete,
                },
            ]);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(loader);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/feature")], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem branches = accessor.TreeView.Items.Cast<TreeViewItem>().First();
            TreeViewItem branch = branches.Items.Cast<TreeViewItem>().Single();

            accessor.GetNodes(branches).Count.Should().Be(1);
            accessor.GetNodes(branches).LastNode.Should().BeSameAs(branch.Tag);
            accessor.GetNodes(branches).DepthEnumerator<LocalBranchNode>().Should().ContainSingle();

            accessor.TreeView.SelectedItem = branch;
            control.ProcessHotkey(WinFormsShims.Keys.Delete).Should().BeTrue();

            commands.Received(1).StartDeleteBranchDialog(control, "feature");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.3")]
    public void Invalid_tree_positions_should_be_normalized_to_stable_sequential_indices()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            AppSettings.RepoObjectsTreeBranchesIndex.Value = 9;
            AppSettings.RepoObjectsTreeRemotesIndex.Value = 9;
            AppSettings.RepoObjectsTreeWorktreesIndex.Value = -1;
            AppSettings.RepoObjectsTreeTagsIndex.Value = 20;
            AppSettings.RepoObjectsTreeSubmodulesIndex.Value = 2;
            AppSettings.RepoObjectsTreeStashesIndex.Value = 2;

            _ = RepoObjectsTreeTestExtensions.Create(Substitute.For<IGitUICommandsSource>());

            int[] positions =
            [
                AppSettings.RepoObjectsTreeBranchesIndex,
                AppSettings.RepoObjectsTreeRemotesIndex,
                AppSettings.RepoObjectsTreeWorktreesIndex,
                AppSettings.RepoObjectsTreeTagsIndex,
                AppSettings.RepoObjectsTreeSubmodulesIndex,
                AppSettings.RepoObjectsTreeStashesIndex,
            ];
            positions.OrderBy(position => position).Should().Equal(0, 1, 2, 3, 4, 5);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Remotes_should_include_configured_empty_and_inactive_entries()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            RepoObjectsTree control = new();
            Remote empty = new("empty", "https://example.test/empty.git", "https://example.test/empty.git");
            Remote inactive = new("inactive", "https://example.test/inactive.git", "https://example.test/inactive.git");
            control.SetRefs(
                [],
                [],
                currentBranch: string.Empty,
                enabledRemotes: [empty],
                disabledRemotes: [inactive],
                Substitute.For<IConfigFileRemoteSettingsManager>());

            TreeViewItem remotes = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>().Single(item => HeaderText(item).StartsWith("Remotes", StringComparison.Ordinal));
            TreeViewItem[] remoteItems = remotes.Items.Cast<TreeViewItem>().ToArray();
            HeaderText(remoteItems[0]).Should().Be("empty");
            HeaderText(remoteItems[1]).Should().Be("[ Inactive ]");
            HeaderText(remoteItems[1].Items.Cast<TreeViewItem>().Single()).Should().Be("inactive");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Multi_selection_should_filter_the_revision_grid_for_all_selected_refs()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string? filter = null;
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(filterRevisionGridBySpaceSeparatedRefs: value => filter = value);
            control.SetRefs(
            [
                CreateRef("refs/heads/main"),
                CreateRef("refs/tags/v1"),
            ]);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SelectNode<LocalBranchNode>(["Branches", "main"]);
            accessor.SelectNode<TagNode>(["Tags", "v1"], multiple: true);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            MenuItem filterItem = accessor.GetActionMenuItem("Filter");
            filterItem.IsVisible.Should().BeTrue();
            Click(filterItem);

            filter.Should().NotBeNull();
            filter!.Split(' ').Should().BeEquivalentTo("main", "v1");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Stashes_should_keep_the_WinForms_node_identity_and_select_the_stash_revision()
    {
        bool originalShowStashes = AppSettings.RepoObjectsTreeShowStashes;
        try
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = true;
            RepoObjectsTree control = new();
            GitRevision stash = CreateStash();

            control.SetRefs([], [stash]);

            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem stashRoot = accessor.TreeView.Items.Cast<TreeViewItem>().Last();
            TreeViewItem stashItem = stashRoot.Items.Cast<TreeViewItem>().Single();
            ((TextBlock)((StackPanel)stashRoot.Header!).Children[1]).Text.Should().Be("Stashes");
            ((TextBlock)((StackPanel)stashItem.Header!).Children[1]).Text.Should().Be("@{0}: On main: saved work");

            accessor.TreeView.SelectedItem = stashItem;

            control.SelectedRef.Should().BeNull();
            control.SelectedRevisionObjectId.Should().Be(StashId);

            AppSettings.RepoObjectsTreeShowStashes.Value = false;
            control.SetRefs([], [stash]);
            accessor.TreeView.Items.Cast<TreeViewItem>().Should().HaveCount(5);
        }
        finally
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = originalShowStashes;
        }
    }

    /// <summary>
    /// Processes UI jobs until the left panel's visibility update has applied, as the original runs it
    /// on the UI thread once the tree has loaded. The caller asserts the final state afterwards.
    /// </summary>
    private static void WaitForVisibilityUpdate(Func<bool> applied)
    {
        System.Diagnostics.Stopwatch wait = System.Diagnostics.Stopwatch.StartNew();
        while (!applied() && wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    [AvaloniaTest]
    public void Stashes_should_start_hidden_and_apply_grid_visibility_after_loading()
    {
        bool originalShowStashes = AppSettings.RepoObjectsTreeShowStashes;
        try
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = true;
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(StashId).Returns(false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, refsSource: refsSource, revisionGridInfo: Substitute.For<IRevisionGridInfo>());
            control.SetRefs([], [CreateStash()]);
            TreeViewItem stash = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>().Last().Items.Cast<TreeViewItem>().Single();
            WaitForVisibilityUpdate(() => ReferenceEquals(StashIcon(), NativeTreeImageListImage.Create(GitUI.Properties.Images.EyeClosed)));

            NativeTreeImageListImage.Create(((Image)((StackPanel)stash.Header!).Children[0]).Source!)
                .Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.EyeClosed));

            refsSource.Contains(StashId).Returns(true);
            control.RefreshRevisionsLoaded();
            WaitForVisibilityUpdate(() => ReferenceEquals(StashIcon(), NativeTreeImageListImage.Create(GitUI.Properties.Images.Stash)));

            NativeTreeImageListImage.Create(((Image)((StackPanel)stash.Header!).Children[0]).Source!)
                .Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.Stash));

            Avalonia.Media.IImage StashIcon() => NativeTreeImageListImage.Create(((Image)((StackPanel)stash.Header!).Children[0]).Source!);
        }
        finally
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = originalShowStashes;
        }
    }

    [AvaloniaTest]
    public void Bisect_refs_should_appear_first_in_source_order_and_stay_out_of_saved_tree_order()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            IBrowseRepo browse = Substitute.For<IBrowseRepo>();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.BrowseRepo.Returns(browse);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(Arg.Any<ObjectId>()).Returns(true);
            using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, refsSource: refsSource);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            GitRef branch = new(module, ObjectId.Random(), "refs/heads/main");
            GitRef bad = new(module, ObjectId.Random(), "refs/bisect/bad");
            ObjectId goodId = ObjectId.Random();
            ObjectId skippedId = ObjectId.Random();
            GitRef good = new(module, goodId, "refs/bisect/good-" + goodId);
            GitRef skip = new(module, skippedId, "refs/bisect/skip-" + skippedId);
            GitRef invalid = new(module, default, "refs/bisect/skip-invalid");

            control.SetRefs([branch, invalid]);
            accessor.TreeView.Items.OfType<TreeViewItem>().Select(HeaderText).Should().NotContain(GitUI.TranslatedStrings.Bisect);

            control.SetRefs([skip, branch, invalid, good, bad]);
            WaitForVisibilityUpdate(() => Roots().FirstOrDefault() is { } root
                && HeaderText(root) == GitUI.TranslatedStrings.Bisect && root.Items.Count == 3);
            TreeViewItem[] roots = Roots();
            TreeViewItem bisect = roots[0];
            HeaderText(bisect).Should().Be(GitUI.TranslatedStrings.Bisect);
            bisect.IsExpanded.Should().BeTrue();
            TreeViewItem[] nodes = [.. bisect.Items.OfType<TreeViewItem>()];
            nodes.Select(HeaderText).Should().Equal("bad", "good-" + goodId.ToShortString(), "skip-" + skippedId.ToShortString());
            nodes.Select(ToolTip.GetTip).Should().Equal(bad.CompleteName, good.CompleteName, skip.CompleteName);

            NativeIcon(nodes[0]).Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.BisectBad));
            NativeIcon(nodes[1]).Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.BisectGood));
            NativeIcon(nodes[2]).Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.BisectSkip));

            refsSource.Contains(skippedId).Returns(false);
            control.RefreshRevisionsLoaded();
            IImage hidden = NativeTreeImageListImage.Create(GitUI.Properties.Images.EyeClosed);
            WaitForVisibilityUpdate(() => ReferenceEquals(NativeIcon(nodes[2]), hidden));
            NativeIcon(nodes[2]).Should().BeSameAs(hidden);
            ToolTip.GetTip(nodes[2]).Should().Be(skip.CompleteName);

            control.SelectGitRef("good-" + goodId);
            browse.Received(1).GoToRef(goodId.ToString(), showNoRevisionMsg: true, toggleSelection: false);
            control.SelectedRevisionObjectId.Should().Be(goodId);

            accessor.ReorderTreeNode(bisect, up: false);
            accessor.ReorderTreeNode(roots[1], up: true);
            Roots().Should().Equal(roots);

            control.SetRefs([branch]);
            WaitForVisibilityUpdate(() => !Roots().Contains(bisect));
            Roots().Should().Equal(roots.Skip(1));

            TreeViewItem[] Roots() => [.. accessor.TreeView.Items.OfType<TreeViewItem>()];

            static IImage NativeIcon(TreeViewItem item)
                => NativeTreeImageListImage.Create(((Image)((StackPanel)item.Header!).Children[0]).Source!);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    [Category("P4.3")]
    public void Current_branch_double_click_should_use_the_original_checkout_route()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = null;
        try
        {
            settings.EnableAllTrees();
            try
            {
                originalMessageBoxHost = WinFormsShims.ShimHost.MessageBoxHost;
            }
            catch (InvalidOperationException)
            {
            }

            WinFormsShims.IMessageBoxHost messageBoxHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
            messageBoxHost.Show(
                    Arg.Any<WinFormsShims.IWin32Window?>(),
                    Arg.Any<string?>(),
                    Arg.Any<string?>(),
                    Arg.Any<WinFormsShims.MessageBoxButtons>(),
                    Arg.Any<WinFormsShims.MessageBoxIcon>(),
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
                .Returns(WinFormsShims.DialogResult.Yes);
            WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;

            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([CreateRef("refs/heads/main")], [], "main");
            LocalBranchNode currentBranch = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .First()
                .Items.Cast<TreeViewItem>()
                .Select(item => item.Tag)
                .OfType<LocalBranchNode>()
                .Single();

            currentBranch.OnDoubleClick();

            commands.Received(1).StartCheckoutBranch(control, "main", remote: false);
        }
        finally
        {
            settings.Restore();
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? Substitute.For<WinFormsShims.IMessageBoxHost>();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Stash_context_actions_should_route_to_the_existing_commands(bool stale)
    {
        bool originalShowStashes = AppSettings.RepoObjectsTreeShowStashes;
        bool originalDontConfirmDrop = AppSettings.DontConfirmStashDrop.Value;
        try
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = true;
            AppSettings.DontConfirmStashDrop.Value = true;
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            module.RevParse("refs/stash@{0}").Returns(stale ? default(ObjectId) : StashId);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([], [CreateStash()]);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem stashRoot = accessor.TreeView.Items.Cast<TreeViewItem>().Last();
            TreeViewItem stashItem = stashRoot.Items.Cast<TreeViewItem>().Single();

            SelectNode<StashTree>(accessor, stashRoot);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnStashAllFromRootNode.IsVisible.Should().BeTrue();
            control.mnubtnOpenStash.IsVisible.Should().BeFalse();
            Click(control.mnubtnStashAllFromRootNode);
            Click(control.mnubtnStashStagedFromRootNode);
            Click(control.mnubtnManageStashFromRootNode);

            commands.Received(1).StashSave(
                control,
                AppSettings.IncludeUntrackedFilesInManualStash,
                false,
                string.Empty,
                null);
            commands.Received(1).StashStaged(control);
            commands.Received(1).StartStashDialog(control, manageStashes: true);

            SelectNode<StashNode>(accessor, stashItem);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnStashAllFromRootNode.IsVisible.Should().BeFalse();
            control.mnubtnOpenStash.IsVisible.Should().BeTrue();
            Click(control.mnubtnOpenStash);
            Click(control.mnubtnApplyStash);
            Click(control.mnubtnPopStash);
            Click(control.mnubtnDropStash);

            commands.Received(1).StartStashDialog(control, manageStashes: true, StashId.ToString());
            commands.Received(1).StashApply(control, StashId.ToString());
            commands.Received(stale ? 0 : 1).StashPop(control, "refs/stash@{0}");
            commands.Received(stale ? 0 : 1).StashDrop(control, "refs/stash@{0}");
        }
        finally
        {
            AppSettings.RepoObjectsTreeShowStashes.Value = originalShowStashes;
            AppSettings.DontConfirmStashDrop.Value = originalDontConfirmDrop;
        }
    }

    [AvaloniaTest]
    public void Stash_context_actions_should_reuse_the_existing_translation_keys()
    {
        RepoObjectsTree control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnStashAllFromRootNode", "Text", "&Stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnStashStagedFromRootNode", "Text", "S&tash staged");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnManageStashFromRootNode", "Text", "&Manage stashes...");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnOpenStash", "Text", "&Open stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnApplyStash", "Text", "&Apply stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnPopStash", "Text", "&Pop stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnDropStash", "Text", "&Drop stash...");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnOpenStash", "ToolTipText", "Open this stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnApplyStash", "ToolTipText", "Apply this stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnPopStash", "ToolTipText", "Pop this stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnDropStash", "ToolTipText", "Drop this stash");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowBranches", "Text", "&Branches");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowRemotes", "Text", "&Remotes");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowTags", "Text", "&Tags");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowSubmodules", "Text", "&Submodules");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowStashes", "Text", "St&ashes");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Stash_tree_should_keep_each_reload_completion_with_its_own_background_read(bool switchRepository)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
        control.SetRefs([], []);
        TreeViewItem root = control.GetTestAccessor().TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is StashTree);
        StashTree tree = (StashTree)root.Tag!;
        FieldInfo completion = typeof(Tree).GetField("LoadingCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!;
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        using ManualResetEventSlim releaseFirst = new();
        using ManualResetEventSlim releaseSecond = new();
        TaskCompletionSource<bool> firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            tree.Refresh(new Lazy<IReadOnlyCollection<GitRevision>>(() => ReadStashes(firstEntered, releaseFirst, [CreateStash()], timeout)));
            (await firstEntered.Task.WaitAsync(timeout)).Should().BeTrue("the shared stash read must leave the dispatcher");
            Task firstCompletion = ((TaskCompletionSource)completion.GetValue(tree)!).Task;
            firstCompletion.IsCompleted.Should().BeFalse();

            if (switchRepository)
            {
                commands.Module.Returns(Substitute.For<IGitModule>());
                releaseFirst.Set();
                await firstCompletion.WaitAsync(timeout);
                root.Items.Should().BeEmpty();
                return;
            }

            tree.Refresh(new Lazy<IReadOnlyCollection<GitRevision>>(() => ReadStashes(secondEntered, releaseSecond, [CreateStash()], timeout)));
            (await secondEntered.Task.WaitAsync(timeout)).Should().BeTrue();
            Task secondCompletion = ((TaskCompletionSource)completion.GetValue(tree)!).Task;
            secondCompletion.IsCompleted.Should().BeFalse();

            releaseFirst.Set();
            Task completed = await Task.WhenAny(firstCompletion, secondCompletion).WaitAsync(timeout);
            completed.Should().BeSameAs(firstCompletion);
            secondCompletion.IsCompleted.Should().BeFalse();
            root.Items.Should().BeEmpty();

            releaseSecond.Set();
            await secondCompletion.WaitAsync(timeout);
            root.Items.OfType<TreeViewItem>().Should().ContainSingle().Which.Tag.Should().BeOfType<StashNode>();
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
            RepoObjectsTreeTestExtensions.WaitForLoading(control);
        }

        static IReadOnlyCollection<GitRevision> ReadStashes(
            TaskCompletionSource<bool> entered,
            ManualResetEventSlim release,
            IReadOnlyCollection<GitRevision> result,
            TimeSpan timeout)
        {
            bool background = !Dispatcher.UIThread.CheckAccess();
            entered.SetResult(background);
            if (background && !release.Wait(timeout))
            {
                throw new TimeoutException("The test did not release the stash read.");
            }

            return result;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Tree_stash_drop_should_keep_the_repository_that_offered_the_stash(bool switchRepository)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        AppSettings.DontConfirmStashDrop.Value = false;
        const string selector = "refs/stash@{0}";
        IGitModule module = Substitute.For<IGitModule>();
        module.RevParse(selector).Returns(StashId);
        IGitModule otherModule = Substitute.For<IGitModule>();
        otherModule.RevParse(selector).Returns(StashId);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
        control.SetRefs([], [CreateStash()]);
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        TreeViewItem root = accessor.TreeView.Items.OfType<TreeViewItem>().Single(item => item.Tag is StashTree);
        SelectNode<StashNode>(accessor, root.Items.OfType<TreeViewItem>().Single());
        using UpstreamTaskDialogObserver confirmation = new(window =>
        {
            if (switchRepository)
            {
                commands.Module.Returns(otherModule);
            }

            UpstreamTaskDialogObserver.Click(window, "Yes");
        });

        accessor.OpenContextMenu();
        Click(control.mnubtnDropStash);

        confirmation.Count.Should().Be(1);
        confirmation.Failure.Should().BeNull();
        commands.Received(switchRepository ? 0 : 1).StashDrop(control, selector);
    }

    [AvaloniaTest]
    public void context_menu_should_offer_worktree_actions_on_worktrees_but_not_on_their_folders()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeWorktreesIndex.Value = 2;
        AppSettings.RepoObjectsTreeTagsIndex.Value = 3;
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create();
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        accessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(Paths("project"), GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(Paths("project.worktrees", "agent", "one"), GitWorktreeHeadType.Branch, Sha1: null, "one", IsDeleted: false),
                new(Paths("project.worktrees", "agent", "two"), GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
                new(Paths("project.worktrees", "release", "three"), GitWorktreeHeadType.Branch, Sha1: null, "three", IsDeleted: false),
            ],
            Paths("project"));
        string worktrees = accessor.WorktreeTree.TreeViewNode.GetText();

        accessor.SelectNode<WorktreeFolderNode>([worktrees, "agent"]);
        accessor.OpenContextMenu();

        control.mnubtnOpenWorktree.IsEnabled.Should().BeFalse();
        control.mnubtnDeleteWorktree.IsEnabled.Should().BeFalse();
        control.mnubtnCopyWorktreePath.IsEnabled.Should().BeFalse();

        accessor.SelectNode<WorktreeNode>([worktrees, "agent", "one (one)"]);
        accessor.OpenContextMenu();

        control.mnubtnOpenWorktree.IsEnabled.Should().BeTrue();
        control.mnubtnDeleteWorktree.IsEnabled.Should().BeTrue();
        control.mnubtnCopyWorktreePath.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void SelectGitRef_and_collapse_all_should_follow_the_displayed_roots(bool hideBranches)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeTagsIndex.Value = hideBranches ? 1 : 0;
        AppSettings.RepoObjectsTreeBranchesIndex.Value = hideBranches ? 0 : 1;
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create();
        control.SetRefs([CreateRef("refs/heads/release"), CreateRef("refs/tags/release")]);
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        TreeViewItem branches = accessor.BranchTree.TreeViewNode;
        TreeViewItem tags = accessor.TagTree.TreeViewNode;
        branches.IsExpanded = true;
        tags.IsExpanded = true;
        if (hideBranches)
        {
            control.tsbShowBranches.IsChecked = false;
            Click(control.tsbShowBranches);
        }

        control.SelectGitRef("release");
        control.SelectedNode.Should().BeOfType<TagNode>().Which.FullPath.Should().Be("release");

        Click(control.FindControl<Button>("tsbCollapseAll")!);
        tags.IsExpanded.Should().BeFalse();
        branches.IsExpanded.Should().Be(hideBranches);
    }

    [AvaloniaTest]
    public void SelectGitRef_should_select_the_tag_and_not_a_worktree_folder_with_the_same_name()
    {
        // The worktrees are shown before the tags.
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeWorktreesIndex.Value = 2;
        AppSettings.RepoObjectsTreeTagsIndex.Value = 3;
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create();
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        accessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(Paths("project"), GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(Paths("project.worktrees", "release", "one"), GitWorktreeHeadType.Branch, Sha1: null, "one", IsDeleted: false),
                new(Paths("project.worktrees", "agent", "two"), GitWorktreeHeadType.Branch, Sha1: null, "two", IsDeleted: false),
            ],
            Paths("project"));
        Tree tagTree = accessor.TagTree;
        Nodes tags = new(tagTree);
        tags.AddNode(new TagNode(tagTree, ObjectId.Parse("1111111111111111111111111111111111111111"), "release", visible: true));
        tagTree.GetTreeTestAccessor().ReplaceNodes(tags, firstTime: true);

        control.SelectGitRef("release");

        accessor.TreeView.SelectedItem.Should().NotBeNull();
        ((TreeViewItem)accessor.TreeView.SelectedItem!).Tag.Should().BeOfType<TagNode>().Which.FullPath.Should().Be("release");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void BranchTree_should_mark_worktree_branches_whichever_tree_loads_first(bool worktreesFirst)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        IRevisionGridInfo revisionGridInfo = Substitute.For<IRevisionGridInfo>();
        revisionGridInfo.GetCurrentBranch().Returns("main");
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(revisionGridInfo: revisionGridInfo);
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        if (worktreesFirst)
        {
            FillBranchWorktrees(accessor);
        }

        FillWorktreeBranches(accessor);
        if (!worktreesFirst)
        {
            FillBranchWorktrees(accessor);
        }

        LocalBranchNode main = GetWorktreeBranch(accessor, "main");
        LocalBranchNode feature = GetWorktreeBranch(accessor, "feature/one");
        LocalBranchNode detached = GetWorktreeBranch(accessor, "detached");
        string linkedPath = Paths("project.worktrees", "agent", "one");
        string tooltip = string.Format(GitUI.TranslatedStrings.BranchCheckedOutInWorktree, linkedPath);
        main.Worktree!.Path.Should().Be(Paths("project"));
        ToolTip.GetTip(main.TreeViewNode).Should().BeNull();
        detached.Worktree.Should().BeNull();
        feature.Worktree!.Path.Should().Be(linkedPath);
        ToolTip.GetTip(feature.TreeViewNode).Should().Be(tooltip);
        HeaderImage(feature).Should().BeSameAs(NativeTreeWorktreeImage.Get(LocalBranchNode.BranchLocalWorktreeImageKey));

        feature.IsMerged = true;

        ToolTip.GetTip(feature.TreeViewNode).Should().Be($"{string.Format(GitUI.TranslatedStrings.ContainedInCurrentCommit, feature.Name)}\n{tooltip}");
        HeaderImage(feature).Should().BeSameAs(NativeTreeWorktreeImage.Get(LocalBranchNode.BranchLocalMergedWorktreeImageKey));

        control.tsbShowWorktrees.IsChecked = false;
        Click(control.tsbShowWorktrees);

        feature.Worktree.Should().BeNull();
        ToolTip.GetTip(feature.TreeViewNode).Should().Be(string.Format(GitUI.TranslatedStrings.ContainedInCurrentCommit, feature.Name));

        control.tsbShowWorktrees.IsChecked = true;
        Click(control.tsbShowWorktrees);

        feature.Worktree!.Path.Should().Be(linkedPath);
        HeaderImage(feature).Should().BeSameAs(NativeTreeWorktreeImage.Get(LocalBranchNode.BranchLocalMergedWorktreeImageKey));

        accessor.WorktreeTree.GetTestAccessor().FillTree(
            [new(Paths("project"), GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true }],
            Paths("project"), firstTime: false);

        feature.Worktree.Should().BeNull();
    }

    [AvaloniaTest]
    public void Worktree_context_menu_should_reveal_the_worktree_or_branch_inside_collapsed_folders()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create();
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        FillWorktreeBranches(accessor);
        FillBranchWorktrees(accessor);
        LocalBranchNode feature = GetWorktreeBranch(accessor, "feature/one");
        LocalBranchNode detached = GetWorktreeBranch(accessor, "detached");
        WorktreeNode worktree = accessor.WorktreeTree.FindWorktree(Paths("project.worktrees", "agent", "one"))!;
        worktree.Parent!.TreeViewNode.IsExpanded = false;
        accessor.WorktreeTree.TreeViewNode.IsExpanded = false;

        SelectNode<LocalBranchNode>(accessor, detached.TreeViewNode);
        accessor.OpenContextMenu();
        control.mnubtnShowBranchWorktree.IsVisible.Should().BeFalse();

        SelectNode<LocalBranchNode>(accessor, feature.TreeViewNode);
        accessor.OpenContextMenu();
        control.mnubtnShowBranchWorktree.IsEnabled.Should().BeTrue();
        Click(control.mnubtnShowBranchWorktree);

        accessor.TreeView.SelectedItem.Should().BeSameAs(worktree.TreeViewNode);
        worktree.Parent.TreeViewNode.IsExpanded.Should().BeTrue();
        accessor.WorktreeTree.TreeViewNode.IsExpanded.Should().BeTrue();

        feature.Parent!.TreeViewNode.IsExpanded = false;
        accessor.OpenContextMenu();
        control.mnubtnShowWorktreeBranch.IsEnabled.Should().BeTrue();
        Click(control.mnubtnShowWorktreeBranch);

        accessor.TreeView.SelectedItem.Should().BeSameAs(feature.TreeViewNode);
        feature.Parent.TreeViewNode.IsExpanded.Should().BeTrue();

        control.tsbShowBranches.IsChecked = false;
        Click(control.tsbShowBranches);
        SelectNode<WorktreeNode>(accessor, worktree.TreeViewNode);
        accessor.OpenContextMenu();
        control.mnubtnShowWorktreeBranch.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void BranchTree_should_not_restore_worktrees_from_the_previous_repository()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        FillWorktreeBranches(accessor);
        FillBranchWorktrees(accessor);
        GetWorktreeBranch(accessor, "feature/one").Worktree.Should().NotBeNull();

        accessor.RemoveTree(accessor.WorktreeTree);
        control.ClearTrees();
        source.UICommandsChanged += Raise.Event<EventHandler<GitUICommandsChangedEventArgs>>(source, new GitUICommandsChangedEventArgs(commands));
        FillWorktreeBranches(accessor);
        accessor.AddTree(accessor.WorktreeTree);

        GetWorktreeBranch(accessor, "feature/one").Worktree.Should().BeNull();
        accessor.WorktreeTree.FindWorktree(Paths("project.worktrees", "agent", "one")).Should().BeNull();
    }

    private static void FillWorktreeBranches(RepoObjectsTree.TestAccessor accessor)
        => accessor.BranchTree.GetTestAccessor().FillTree(
            [.. new[] { "main", "feature/one", "detached" }.Select(name => new GitRef(null!, ObjectId.Parse("1111111111111111111111111111111111111111"), $"refs/heads/{name}"))]);

    private static void FillBranchWorktrees(RepoObjectsTree.TestAccessor accessor)
        => accessor.WorktreeTree.GetTestAccessor().FillTree(
            [
                new(Paths("project"), GitWorktreeHeadType.Branch, Sha1: null, "main", IsDeleted: false) { IsMain = true },
                new(Paths("project.worktrees", "agent", "one"), GitWorktreeHeadType.Branch, Sha1: null, "feature/one", IsDeleted: false),
                new(Paths("project.worktrees", "agent", "two"), GitWorktreeHeadType.Detached, Sha1: "3333333333333333333333333333333333333333", Branch: null, IsDeleted: false),
            ],
            Paths("project"));

    private static LocalBranchNode GetWorktreeBranch(RepoObjectsTree.TestAccessor accessor, string name)
        => accessor.BranchTree.DepthEnumerator<LocalBranchNode>().Single(node => node.FullPath == name);

    private static IImage? HeaderImage(NodeBase node)
        => ((StackPanel)node.TreeViewNode.Header!).Children.OfType<Image>().Single().Source;

    private static string Paths(params string[] parts)
        => Path.Combine([Path.GetPathRoot(Path.GetTempPath())!, "repos", .. parts]);

    [AvaloniaTest]
    public void Worktrees_should_preserve_display_state_and_select_their_revision()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string parentPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-worktree-tree-{Guid.NewGuid():N}");
            string mainPath = Path.Combine(parentPath, "repo");
            string linkedRoot = Path.Combine(parentPath, "repo.worktrees");
            GitWorktree main = new(mainPath, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false);
            GitWorktree feature = new(Path.Combine(linkedRoot, "feature-a"), GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "feature-a", IsDeleted: false);
            GitWorktree deleted = new(Path.Combine(linkedRoot, "feature-b"), GitWorktreeHeadType.Detached, "3333333333333333333333333333333333333333", null, IsDeleted: true);
            RepoObjectsTree control = new();

            control.GetTestAccessor().SetWorktrees([main, feature, deleted], mainPath);

            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem root = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            HeaderText(root).Should().Be("Worktrees");
            root.IsExpanded.Should().BeTrue();
            TreeViewItem[] items = root.Items.Cast<TreeViewItem>().ToArray();
            HeaderText(items[0]).Should().Be("repo (main)");
            HeaderLabel(items[0]).FontWeight.Should().Be(FontWeight.Bold);
            HeaderText(items[1]).Should().Be("feature-a (feature-a)");
            HeaderText(items[2]).Should().Be("feature-b (detached at 3333333)");
            items[2].Classes.Should().Contain("worktree-deleted");
            ToolTip.GetTip(items[0])!.ToString().Should().Contain("(current)").And.Contain("HEAD: 1111111");

            accessor.TreeView.SelectedItem = items[1];

            control.SelectedRevisionObjectId.Should().Be(ObjectId.Parse(feature.Sha1!));
            control.SelectedRef.Should().BeNull();

            int selectionChanges = 0;
            control.NodeSelectionChanged += (_, _) => selectionChanges++;
            accessor.SetWorktrees([main, feature, deleted], mainPath);
            selectionChanges.Should().Be(0);
            control.SelectedRevisionObjectId.Should().Be(ObjectId.Parse(feature.Sha1!));
            accessor.TreeView.SelectedItem = root.Items.Cast<TreeViewItem>().First();
            selectionChanges.Should().BeGreaterThan(0);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Worktrees_should_show_lock_and_prune_state()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string parentPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-worktree-lock-{Guid.NewGuid():N}");
            string mainPath = Path.Combine(parentPath, "repo");
            GitWorktree main = new(mainPath, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false);
            GitWorktree locked = new(Path.Combine(parentPath, "usb"), GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "usb", IsDeleted: true)
            {
                IsLocked = true,
                LockReason = "on USB drive",
            };
            GitWorktree prunable = new(Path.Combine(parentPath, "gone"), GitWorktreeHeadType.Branch, "3333333333333333333333333333333333333333", "gone", IsDeleted: false)
            {
                IsPrunable = true,
                PrunableReason = "gitdir file points to non-existent location",
            };
            RepoObjectsTree control = new();

            control.GetTestAccessor().SetWorktrees([main, locked, prunable], mainPath);

            TreeViewItem root = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            TreeViewItem[] items = root.Items.Cast<TreeViewItem>().ToArray();
            items[0].Classes.Should().NotContain("worktree-deleted");
            ToolTip.GetTip(items[0])!.ToString().Should().NotContain("Locked").And.NotContain("Prunable");
            items[1].Classes.Should().Contain("worktree-deleted");
            ToolTip.GetTip(items[1])!.ToString().Should().EndWith("\nLocked: on USB drive");
            items[2].Classes.Should().Contain("worktree-deleted");
            ToolTip.GetTip(items[2])!.ToString().Should().EndWith("\nPrunable: gitdir file points to non-existent location");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Worktree_context_actions_should_match_the_WinForms_enablement_and_commands()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        string parentPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-worktree-actions-{Guid.NewGuid():N}");
        string mainPath = Path.Combine(parentPath, "repo");
        string linkedPath = Path.Combine(parentPath, "feature");
        Directory.CreateDirectory(mainPath);
        Directory.CreateDirectory(linkedPath);
        try
        {
            settings.EnableAllTrees();
            GitWorktree main = new(mainPath, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false);
            GitWorktree linked = new(linkedPath, GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "feature", IsDeleted: false);
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            module.WorkingDir.Returns(mainPath);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([], []);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            accessor.SetWorktrees([main, linked], mainPath);
            TreeViewItem root = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal));
            TreeViewItem current = root.Items.Cast<TreeViewItem>().First();
            TreeViewItem other = root.Items.Cast<TreeViewItem>().Last();

            SelectNode<WorktreeTree>(accessor, root);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnCreateWorktreeFromRootNode.IsVisible.Should().BeTrue();
            control.mnubtnPruneWorktreesFromRootNode.IsVisible.Should().BeTrue();
            control.mnubtnManageWorktreesFromRootNode.IsVisible.Should().BeTrue();
            Click(control.mnubtnCreateWorktreeFromRootNode);
            commands.Received(1).WorktreeCreate(control, mainPath);

            SelectNode<WorktreeNode>(accessor, current);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnOpenWorktree.IsVisible.Should().BeTrue();
            control.mnubtnOpenWorktree.IsEnabled.Should().BeFalse();
            control.mnubtnDeleteWorktree.IsEnabled.Should().BeFalse();

            SelectNode<WorktreeNode>(accessor, other);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnOpenWorktree.IsEnabled.Should().BeTrue();
            control.mnubtnDeleteWorktree.IsEnabled.Should().BeTrue();
            control.mnubtnCopyWorktreePath.IsEnabled.Should().BeTrue();
            control.mnubtnShowWorktreeInFolder.IsEnabled.Should().BeTrue();
            Click(control.mnubtnOpenWorktree);
            Click(control.mnubtnDeleteWorktree);

            commands.Received(1).WorktreeSwitch(control, linkedPath);
            commands.Received(1).WorktreeDelete(control, linkedPath);

            accessor.SetWorktrees([main with { IsMain = true }, linked], linkedPath);
            TreeViewItem mainFromLinked = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Worktrees", StringComparison.Ordinal))
                .Items.Cast<TreeViewItem>().First();
            SelectNode<WorktreeNode>(accessor, mainFromLinked);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            control.mnubtnOpenWorktree.IsEnabled.Should().BeTrue();
            control.mnubtnDeleteWorktree.IsEnabled.Should().BeFalse("the noncurrent main worktree still owns the entire repository");
        }
        finally
        {
            settings.Restore();
            Directory.Delete(parentPath, recursive: true);
        }
    }

    [AvaloniaTest]
    public void Worktree_context_actions_should_reuse_the_existing_translation_keys()
    {
        RepoObjectsTree control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnCreateWorktreeFromRootNode", "Text", "&Create worktree...");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnPruneWorktreesFromRootNode", "Text", "&Prune worktrees");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnManageWorktreesFromRootNode", "Text", "&Manage worktrees...");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnOpenWorktree", "Text", "&Open worktree");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnDeleteWorktree", "Text", "&Delete worktree...");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnCopyWorktreePath", "Text", "Copy &path");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnShowWorktreeInFolder", "Text", "Show &in folder");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnOpenWorktree", "ToolTipText", "Open this worktree");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnDeleteWorktree", "ToolTipText", "Delete this worktree");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnCopyWorktreePath", "ToolTipText", "Copy the worktree path to clipboard");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "mnubtnShowWorktreeInFolder", "ToolTipText", "Show the worktree in File Explorer");
        translation.Received(1).AddTranslationItem(nameof(RepoObjectsTree), "tsbShowWorktrees", "Text", "&Worktrees");
    }

    [AvaloniaTest]
    public void Submodules_should_match_existing_paths_and_report_a_missing_checkout()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = host.GetValue(null);
        try
        {
            settings.EnableAllTrees();
            WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            string top = Path.GetTempPath();
            string path = Path.Combine(top, Path.GetRandomFileName());
            using RepoObjectsTree control = new();
            control.SetRefs([], []);
            control.GetTestAccessor().SetSubmodules(CreateSubmoduleResult(top, new SubmoduleInfo("missing", path, bold: false)));
            SubmoduleTree tree = (SubmoduleTree)typeof(RepoObjectsTree)
                .GetField("_submoduleTree", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
            MethodInfo update = typeof(SubmoduleTree).GetMethod("TryUpdateExistingNodes", BindingFlags.Instance | BindingFlags.NonPublic)!;
            SubmoduleInfo changed = new("missing (topic)", path, bold: true);

            update.Invoke(tree, [CreateSubmoduleResult(top, changed)]).Should().Be(true);
            SubmoduleNode node = tree.DescendantsAndSelf().OfType<SubmoduleNode>().Single(item => item.Info.Path == path);
            node.Info.Should().BeSameAs(changed);
            node.LaunchGitExtensions();
            messages.ReceivedCalls().Should().Contain(call => call.GetArguments().OfType<string>().Any(value => value.Contains(path)));
            update.Invoke(tree, [CreateSubmoduleResult(top)]).Should().Be(false);
        }
        finally
        {
            host.SetValue(null, previous);
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Submodule_tree_should_report_missing_superprojects_and_skip_only_their_children()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = host.GetValue(null);
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            settings.EnableAllTrees();
            WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            string missing = Path.Combine(directory.FullName, "missing");
            string outside = Path.Combine(directory.Parent!.FullName, "outside");
            SubmoduleInfoResult result = CreateSubmoduleResult(
                directory.FullName,
                new SubmoduleInfo("missing", missing, bold: false),
                new SubmoduleInfo("child", Path.Combine(missing, "child"), bold: false),
                new SubmoduleInfo("outside", outside, bold: false));
            using RepoObjectsTree control = new();
            control.SetRefs([], []);
            control.GetTestAccessor().SetSubmodules(result);

            SubmoduleTree tree = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>().Select(item => item.Tag).OfType<SubmoduleTree>().Single();
            tree.DepthEnumerator<SubmoduleNode>().Select(node => node.Info.Path).Should().Equal(directory.FullName, missing);
            string[] errors = [.. messages.ReceivedCalls().Select(call => (string)call.GetArguments()[1]!)];
            errors.Should().HaveCount(2);
            errors[0].Should().Contain(missing).And.Contain("child");
            errors[1].Should().Contain(outside);
        }
        finally
        {
            host.SetValue(null, previous);
            settings.Restore();
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    public void Submodules_should_keep_the_top_project_and_nested_folder_hierarchy()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            settings.EnableAllTrees();
            string topPath = Path.Combine(directory.FullName, "repo");
            Directory.CreateDirectory(Path.Combine(topPath, "Externals", "alpha"));
            SubmoduleInfoResult result = CreateSubmoduleResult(
                topPath,
                new SubmoduleInfo("Externals/alpha (main)", Path.Combine(topPath, "Externals", "alpha"), bold: false),
                new SubmoduleInfo("Externals/beta (release)", Path.Combine(topPath, "Externals", "beta"), bold: false),
                new SubmoduleInfo("nested/deep (topic)", Path.Combine(topPath, "Externals", "alpha", "nested", "deep"), bold: false));
            RepoObjectsTree control = new();
            control.SetRefs([], []);
            control.GetTestAccessor().SetSubmodules(result);

            TreeViewItem submodules = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Submodules", StringComparison.Ordinal));
            HeaderText(submodules).Should().Be("Submodules");
            TreeViewItem top = submodules.Items.Cast<TreeViewItem>().Single();
            HeaderText(top).Should().Be("repo (main)");
            HeaderLabel(top).FontWeight.Should().Be(FontWeight.Bold);
            TreeViewItem externals = top.Items.Cast<TreeViewItem>().Single();
            HeaderText(externals).Should().Be("Externals");
            TreeViewItem alpha = externals.Items.Cast<TreeViewItem>().Single(item => HeaderText(item).StartsWith("alpha", StringComparison.Ordinal));
            externals.Items.Cast<TreeViewItem>().Should().Contain(item => HeaderText(item).StartsWith("beta", StringComparison.Ordinal));
            HeaderText(alpha.Items.Cast<TreeViewItem>().Single()).Should().Be("nested");
            HeaderText(alpha.Items.Cast<TreeViewItem>().Single().Items.Cast<TreeViewItem>().Single()).Should().Be("deep (topic)");

            control.GetTestAccessor().TreeView.SelectedItem = alpha;
            control.GetTestAccessor().SetSubmodules(result);
            HeaderText((TreeViewItem)control.GetTestAccessor().TreeView.SelectedItem!).Should().Be("alpha (main)");
        }
        finally
        {
            settings.Restore();
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    public void Submodule_folder_nodes_should_compact_single_child_chains()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            string topPath = Path.GetTempPath();
            RepoObjectsTree control = new();
            control.SetRefs([], []);
            control.GetTestAccessor().SetSubmodules(CreateSubmoduleResult(
                topPath,
                new SubmoduleInfo("group/one/two/leaf", Path.Combine(topPath, "group", "one", "two", "leaf"), bold: false)));

            TreeViewItem submodules = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Submodules", StringComparison.Ordinal));
            TreeViewItem top = submodules.Items.Cast<TreeViewItem>().Single();
            TreeViewItem compactFolder = top.Items.Cast<TreeViewItem>().Single();
            HeaderText(compactFolder).Should().Be("group/one/two");
            HeaderLabel(compactFolder).FontStyle.Should().Be(FontStyle.Italic);
            HeaderText(compactFolder.Items.Cast<TreeViewItem>().Single()).Should().Be("leaf");
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Submodule_status_provider_should_refresh_the_existing_tree_root()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            ISubmoduleStatusProvider provider = Substitute.For<ISubmoduleStatusProvider>();
            SubmoduleInfoResult result = CreateSubmoduleResult(
                Path.GetTempPath(),
                new SubmoduleInfo("child", Path.Combine(Path.GetTempPath(), "child"), bold: false));
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(result.Module!);
            commands.GetService(typeof(ISubmoduleStatusProvider)).Returns(provider);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([], []);

            provider.StatusUpdated += Raise.Event<EventHandler<SubmoduleStatusEventArgs>>(
                provider,
                new SubmoduleStatusEventArgs(result, structureUpdated: true, CancellationToken.None));

            TreeViewItem submodules = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Submodules", StringComparison.Ordinal));
            submodules.Items.Should().BeEmpty("the provider notification returns before the background structure is applied");
            RepoObjectsTreeTestExtensions.WaitForLoading(control);
            HeaderText(submodules).Should().Be("Submodules");
            HeaderText(submodules.Items.Cast<TreeViewItem>().Single().Items.Cast<TreeViewItem>().Single()).Should().Be("child");

            TreeView tree = control.GetTestAccessor().TreeView;
            tree.SelectedItem = submodules.Items.Cast<TreeViewItem>().Single().Items.Cast<TreeViewItem>().Single();
            int selectionChanges = 0;
            control.NodeSelectionChanged += (_, _) => selectionChanges++;
            provider.StatusUpdated += Raise.Event<EventHandler<SubmoduleStatusEventArgs>>(
                provider,
                new SubmoduleStatusEventArgs(result, structureUpdated: true, CancellationToken.None));
            RepoObjectsTreeTestExtensions.WaitForLoading(control);
            selectionChanges.Should().Be(0);
            HeaderText((TreeViewItem)tree.SelectedItem!).Should().Be("child");
            tree.SelectedItem = submodules;
            selectionChanges.Should().BeGreaterThan(0);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Submodule_context_actions_should_route_to_the_existing_workflows()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        string topPath = Path.Combine(Path.GetTempPath(), $"GitExtensions-submodule-tree-{Guid.NewGuid():N}");
        string childPath = Path.Combine(topPath, "libs", "child");
        Directory.CreateDirectory(childPath);
        try
        {
            settings.EnableAllTrees();
            IGitModule module = Substitute.For<IGitModule>();
            module.IsBareRepository().Returns(false);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            IBrowseRepo browseRepo = Substitute.For<IBrowseRepo>();
            commands.BrowseRepo.Returns(browseRepo);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
            control.SetRefs([], []);
            control.GetTestAccessor().SetSubmodules(CreateSubmoduleResult(
                topPath,
                new SubmoduleInfo("libs/child (main)", childPath, bold: false)));
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem submodules = accessor.TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Submodules", StringComparison.Ordinal));
            TreeViewItem top = submodules.Items.Cast<TreeViewItem>().Single();
            TreeViewItem child = top.Items.Cast<TreeViewItem>().Single().Items.Cast<TreeViewItem>().Single();

            SelectNode<SubmoduleNode>(accessor, child);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            accessor.GetActionMenuItem("Copy").IsVisible.Should().BeFalse();
            accessor.GetActionMenuItem("Filter").IsVisible.Should().BeFalse();
            accessor.GetActionMenuItem("OpenSubmodule").IsVisible.Should().BeTrue();
            accessor.GetActionMenuItem("ManageSubmodules").IsVisible.Should().BeFalse();
            Click(accessor.GetActionMenuItem("OpenSubmodule"));
            Click(accessor.GetActionMenuItem("UpdateSubmodule"));

            browseRepo.Received(1).SetWorkingDir(childPath);
            commands.Received(1).StartUpdateSubmoduleDialog(control, "libs/child", topPath);

            SelectNode<SubmoduleNode>(accessor, top);
            accessor.OpenContextMenu();
            accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => item.IsVisible && item.IsEnabled);
            accessor.GetActionMenuItem("OpenSubmodule").IsVisible.Should().BeFalse();
            accessor.GetActionMenuItem("ManageSubmodules").IsVisible.Should().BeTrue();
            Click(accessor.GetActionMenuItem("ManageSubmodules"));
            Click(accessor.GetActionMenuItem("SynchronizeSubmodules"));
            commands.Received(1).StartSubmodulesDialog(control);
            commands.Received(1).StartSyncSubmodulesDialog(control);

            module.IsBareRepository().Returns(true);
            accessor.OpenContextMenu();
            accessor.GetActionMenuItem("OpenSubmoduleInGitExtensions").IsVisible.Should().BeTrue();
            accessor.GetActionMenuItem("UpdateSubmodule").IsVisible.Should().BeTrue();
            foreach (string action in new[] { "ManageSubmodules", "SynchronizeSubmodules", "ResetSubmodule", "StashSubmodule", "CommitSubmodule" })
            {
                accessor.GetActionMenuItem(action).IsVisible.Should().BeFalse(action);
                accessor.GetActionMenuItem(action).IsEnabled.Should().BeFalse(action);
            }
        }
        finally
        {
            settings.Restore();
            Directory.Delete(topPath, recursive: true);
        }
    }

    [AvaloniaTest]
    public void Branch_context_menu_should_remove_scripts_when_the_revision_is_filtered_out()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        IScriptsManager scripts = Substitute.For<IScriptsManager>();
        scripts.GetScripts().Returns(new System.ComponentModel.BindingList<ScriptInfo>(
        [
            new ScriptInfo { Name = "Check branch", AddToRevisionGridContextMenu = true },
            new ScriptInfo { Name = "Nested script" },
        ]));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        commands.GetService(typeof(IScriptsManager)).Returns(scripts);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        IGitRef branch = CreateRef("refs/heads/topic");
        ICheckRefs refs = Substitute.For<ICheckRefs>();
        refs.Contains(branch.ObjectId).Returns(true);
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, refsSource: refs);
        control.SetRefs([branch]);
        RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
        LocalBranchNode node = accessor.BranchTree.DepthEnumerator<LocalBranchNode>().Single();
        SelectNode<LocalBranchNode>(accessor, node.TreeViewNode);
        accessor.OpenContextMenu();
        MenuItem host = accessor.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Name == "runScriptToolStripMenuItem");
        host.IsVisible.Should().BeTrue();
        host.Items.Should().HaveCount(1);
        accessor.ContextMenu.Items.OfType<MenuItem>().Should().Contain(item => Equals(item.Header, "Check branch"));

        refs.Contains(branch.ObjectId).Returns(false);
        control.RefreshRevisionsLoaded();
        WaitForVisibilityUpdate(() => !node.Visible);
        accessor.OpenContextMenu();

        host.IsVisible.Should().BeFalse();
        host.Items.Should().BeEmpty();
        accessor.ContextMenu.Items.OfType<MenuItem>().Should().NotContain(item => Equals(item.Header, "Check branch"));
    }

    [AvaloniaTest]
    public void Branch_selection_should_preserve_ahead_behind_related_ref_and_modifier_semantics()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitRef branch = CreateRef("refs/heads/feature");
            IBrowseRepo browseRepo = Substitute.For<IBrowseRepo>();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.BrowseRepo.Returns(browseRepo);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            IAheadBehindDataProvider aheadBehind = Substitute.For<IAheadBehindDataProvider>();
            aheadBehind.GetData().Returns(new Dictionary<string, AheadBehindData>
            {
                ["feature"] = new("feature", "refs/remotes/origin/feature", "2", "1"),
            });
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(branch.ObjectId).Returns(true);
            IRevisionGridInfo revisionGridInfo = Substitute.For<IRevisionGridInfo>();
            revisionGridInfo.GetCurrentBranch().Returns("main");
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, aheadBehind, refsSource, revisionGridInfo);
            control.SetRefs([branch], [], "main");
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem branchItem = accessor.TreeView.Items.Cast<TreeViewItem>()
                .First()
                .Items.Cast<TreeViewItem>()
                .Single();

            HeaderText(branchItem).Should().Be("feature (2↑ 1↓)");
            branchItem.Classes.Should().Contain("leaf-node");
            accessor.TreeView.SelectedItem = branchItem;
            browseRepo.Received(1).GoToRef("feature", showNoRevisionMsg: true, toggleSelection: false);

            accessor.TreeView.SelectedItem = null;
            accessor.TreeView.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.LeftAlt,
                KeyModifiers = KeyModifiers.Alt | KeyModifiers.Control,
            });
            accessor.TreeView.SelectedItem = branchItem;
            browseRepo.Received(1).GoToRef("refs/remotes/origin/feature", showNoRevisionMsg: true, toggleSelection: true);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Loaded_visibility_should_block_hidden_ref_navigation_and_use_the_hidden_style()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        try
        {
            settings.EnableAllTrees();
            IGitRef visibleBranch = CreateRef("refs/heads/main");
            IGitRef hiddenTag = CreateRef("refs/tags/v1");
            IBrowseRepo browseRepo = Substitute.For<IBrowseRepo>();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.BrowseRepo.Returns(browseRepo);
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(visibleBranch.ObjectId).Returns(true);
            refsSource.Contains(hiddenTag.ObjectId).Returns(false);
            IRevisionGridInfo revisionGridInfo = Substitute.For<IRevisionGridInfo>();
            revisionGridInfo.GetCurrentBranch().Returns("main");
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, refsSource: refsSource, revisionGridInfo: revisionGridInfo);
            control.SetRefs([visibleBranch, hiddenTag], [], "main");

            control.RefreshRevisionsLoaded();

            TreeViewItem tag = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Tags", StringComparison.Ordinal))
                .Items.Cast<TreeViewItem>()
                .Single();
            WaitForVisibilityUpdate(() => tag.Classes.Contains("repo-node-invisible"));
            Image icon = (Image)((StackPanel)tag.Header!).Children[0];
            NativeTreeImageListImage.Create(icon.Source!)
                .Should().BeSameAs(NativeTreeImageListImage.Create(GitUI.Properties.Images.EyeClosed));
            tag.Classes.Should().Contain("repo-node-invisible");
            ToolTip.GetTip(tag)!.ToString().Should().Contain("v1");

            control.GetTestAccessor().TreeView.SelectedItem = tag;
            browseRepo.DidNotReceiveWithAnyArgs().GoToRef(default!, default, default);
        }
        finally
        {
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Tag_foreground_should_follow_the_native_invisible_style_until_its_revision_is_visible()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        Window window = new() { Width = 400, Height = 350 };
        try
        {
            settings.EnableAllTrees();
            IGitRef gitRef = CreateRef("refs/tags/v1");
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(commands);
            ICheckRefs refsSource = Substitute.For<ICheckRefs>();
            refsSource.Contains(gitRef.ObjectId).Returns(false);
            RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source, refsSource: refsSource);
            SolidColorBrush invisible = new(Colors.Coral);
            control.Resources["GitExtensionsRepoNodeInvisibleBrush"] = invisible;
            control.SetRefs([gitRef]);

            TreeViewItem root = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Tags", StringComparison.Ordinal));
            root.IsExpanded = true;
            TreeViewItem tag = root.Items.Cast<TreeViewItem>().Single();
            window.Content = control;
            window.Show();
            window.UpdateLayout();

            control.RefreshRevisionsLoaded();
            WaitForVisibilityUpdate(() => HeaderLabel(tag).Foreground is ISolidColorBrush brush && brush.Color == invisible.Color);
            HeaderLabel(tag).Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(invisible.Color);

            refsSource.Contains(gitRef.ObjectId).Returns(true);
            control.RefreshRevisionsLoaded();
            WaitForVisibilityUpdate(() => !tag.Classes.Contains("repo-node-invisible"));
            HeaderLabel(tag).Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().NotBe(invisible.Color);
        }
        finally
        {
            window.Close();
            settings.Restore();
        }
    }

    [AvaloniaTest]
    public void Collapse_toolbar_should_copy_the_localized_menu_tooltip()
    {
        using TranslationTestScope translation = new("Dutch");
        RepoObjectsTree control = new();
        ToolTip.GetTip(control.FindControl<MenuItem>("mnubtnCollapse")!).Should().Be("Alle subknooppunten samenvouwen");
        ToolTip.GetTip(control.FindControl<Button>("tsbCollapseAll")!).Should().Be("Alle subknooppunten samenvouwen");
    }

    [AvaloniaTest]
    public void Search_button_should_use_the_named_tooltip_with_the_source_translation()
    {
        using TranslationTestScope translation = new("Dutch");
        RepoObjectsTree control = new();
        ToolTip tip = ToolTip.GetTip(control.FindControl<Button>("btnSearch")!).Should().BeOfType<ToolTip>().Subject;
        tip.Name.Should().Be("toolTip");
        tip.Content.Should().Be("Zoeken");
    }

    [AvaloniaTest]
    public void Remote_roots_should_use_remote_priorities_independently_of_branch_priorities()
    {
        SettingsSnapshot settings = SettingsSnapshot.Capture();
        string prioritizedBranches = AppSettings.PrioritizedBranchNames;
        string prioritizedRemotes = AppSettings.PrioritizedRemoteNames;
        try
        {
            settings.EnableAllTrees();
            AppSettings.PrioritizedBranchNames.Value = "origin/.*";
            AppSettings.PrioritizedRemoteNames.Value = "upstream;origin";
            RepoObjectsTree control = new();
            control.SetRefs(
            [
                CreateRef("refs/remotes/origin/main", "origin"),
                CreateRef("refs/remotes/upstream/main", "upstream"),
            ]);

            TreeViewItem remotes = control.GetTestAccessor().TreeView.Items.Cast<TreeViewItem>()
                .Single(item => HeaderText(item).StartsWith("Remotes", StringComparison.Ordinal));
            remotes.Items.Cast<TreeViewItem>().Select(HeaderText).Should().Equal("upstream", "origin");
        }
        finally
        {
            AppSettings.PrioritizedBranchNames.Value = prioritizedBranches;
            AppSettings.PrioritizedRemoteNames.Value = prioritizedRemotes;
            settings.Restore();
        }
    }

    private static SubmoduleInfoResult CreateSubmoduleResult(string topPath, params SubmoduleInfo[] submodules)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(topPath);
        module.GetTopModule().Returns(module);
        module.SuperprojectModule.Returns((IGitModule?)null);
        SubmoduleInfoResult result = new()
        {
            Module = module,
            TopProject = new SubmoduleInfo($"{Path.GetFileName(topPath)} (main)", topPath, bold: true),
        };
        foreach (SubmoduleInfo submodule in submodules)
        {
            result.AllSubmodules.Add(submodule);
        }

        return result;
    }

    private static GitRevision CreateStash()
        => new(StashId)
        {
            ReflogSelector = "refs/stash@{0}",
            Subject = "On main: saved work",
        };

    private static GitRef CreateRef(string completeName, string remote = "")
        => new(Substitute.For<IGitModule>(), ObjectId.Random(), completeName, remote);

    private static string HeaderText(TreeViewItem item)
        => HeaderLabel(item).Text!;

    private static TextBlock HeaderLabel(TreeViewItem item)
        => (TextBlock)((StackPanel)item.Header!).Children[1];

    private static void SelectNode<TNode>(RepoObjectsTree.TestAccessor accessor, TreeViewItem item)
        where TNode : NodeBase
    {
        Stack<string> path = new();
        for (NodeBase? node = item.Tag as NodeBase; node is not null; node = node.Parent)
        {
            path.Push(HeaderText(node.TreeViewNode));
        }

        accessor.SelectNode<TNode>(path.ToArray());
    }

    private static void Click(MenuItem item)
        => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void Click(Button button)
        => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private readonly record struct SettingsSnapshot(
        bool ShowBranches,
        bool ShowRemotes,
        bool ShowWorktrees,
        bool ShowTags,
        bool ShowSubmodules,
        bool ShowStashes,
        int BranchesIndex,
        int RemotesIndex,
        int WorktreesIndex,
        int TagsIndex,
        int SubmodulesIndex,
        int StashesIndex)
    {
        public static SettingsSnapshot Capture()
            => new(
                AppSettings.RepoObjectsTreeShowBranches,
                AppSettings.RepoObjectsTreeShowRemotes,
                AppSettings.RepoObjectsTreeShowWorktrees,
                AppSettings.RepoObjectsTreeShowTags,
                AppSettings.RepoObjectsTreeShowSubmodules,
                AppSettings.RepoObjectsTreeShowStashes,
                AppSettings.RepoObjectsTreeBranchesIndex,
                AppSettings.RepoObjectsTreeRemotesIndex,
                AppSettings.RepoObjectsTreeWorktreesIndex,
                AppSettings.RepoObjectsTreeTagsIndex,
                AppSettings.RepoObjectsTreeSubmodulesIndex,
                AppSettings.RepoObjectsTreeStashesIndex);

        public void EnableAllTrees()
        {
            AppSettings.RepoObjectsTreeShowBranches.Value = true;
            AppSettings.RepoObjectsTreeShowRemotes.Value = true;
            AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
            AppSettings.RepoObjectsTreeShowTags.Value = true;
            AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
            AppSettings.RepoObjectsTreeShowStashes.Value = true;
            AppSettings.RepoObjectsTreeBranchesIndex.Value = 0;
            AppSettings.RepoObjectsTreeRemotesIndex.Value = 1;
            AppSettings.RepoObjectsTreeWorktreesIndex.Value = 2;
            AppSettings.RepoObjectsTreeTagsIndex.Value = 3;
            AppSettings.RepoObjectsTreeSubmodulesIndex.Value = 4;
            AppSettings.RepoObjectsTreeStashesIndex.Value = 5;
        }

        public void Restore()
        {
            AppSettings.RepoObjectsTreeShowBranches.Value = ShowBranches;
            AppSettings.RepoObjectsTreeShowRemotes.Value = ShowRemotes;
            AppSettings.RepoObjectsTreeShowWorktrees.Value = ShowWorktrees;
            AppSettings.RepoObjectsTreeShowTags.Value = ShowTags;
            AppSettings.RepoObjectsTreeShowSubmodules.Value = ShowSubmodules;
            AppSettings.RepoObjectsTreeShowStashes.Value = ShowStashes;
            AppSettings.RepoObjectsTreeBranchesIndex.Value = BranchesIndex;
            AppSettings.RepoObjectsTreeRemotesIndex.Value = RemotesIndex;
            AppSettings.RepoObjectsTreeWorktreesIndex.Value = WorktreesIndex;
            AppSettings.RepoObjectsTreeTagsIndex.Value = TagsIndex;
            AppSettings.RepoObjectsTreeSubmodulesIndex.Value = SubmodulesIndex;
            AppSettings.RepoObjectsTreeStashesIndex.Value = StashesIndex;
        }
    }
}
