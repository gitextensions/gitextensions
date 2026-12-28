using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Theming;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class NativeTreeExpanderTests
{
    [AvaloniaTest]
    public void Explorer_chevron_should_follow_the_pointer_and_expansion_independently_of_selection(
        [Values("light", "dark", "custom")] string theme, [Values] bool initiallyExpanded)
    {
        using AppSettingsTestScope settings = new();
        Application application = Application.Current!;
        ThemeVariant? originalVariant = application.RequestedThemeVariant;
        bool dark = theme != "light";
        Color collapsed = Color.Parse(dark ? "#D9D9D9" : "#8B8B8B");
        Color expanded = Color.Parse(dark ? "#FFFFFF" : "#1B1B1B");
        Color expandedHover = Color.Parse(dark ? "#D9D9D9" : "#6A6A6A");
        Color disabled = Color.Parse(dark ? "#969696" : "#6D6D6D");
        TextBlock label = new() { Text = "Branches" };
        NativeTreeViewItem parent = new()
        {
            Header = label,
            Items = { new NativeTreeViewItem { Header = "main" } },
            IsExpanded = initiallyExpanded,
        };
        NativeTreeViewItem sibling = new() { Header = "Tags", Items = { new NativeTreeViewItem { Header = "v1" } } };
        TreeView tree = new()
        {
            Classes = { "gitextensions-native-tree", "gitextensions-explorer-tree", "gitextensions-hide-tree-selection" },
            Focusable = true,
            Items = { parent, sibling },
            SelectedItem = sibling,
        };
        Window window = new()
        {
            Width = 320,
            Height = 180,
            Content = tree,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
            AppSettings.ThemeVariations = ThemeVariations.None;
            AvaloniaThemeSettings.ApplyAppSettings();
            if (theme == "custom")
            {
                ThemePathProvider paths = new();
                Directory.CreateDirectory(paths.UserThemesDirectory!);
                ThemeId id = new("tree-buttons");
                File.WriteAllText(paths.GetThemePath(id),
                    "@import url(\"dark.css\");\n.PanelBackground { color: #284269; }\n.WindowText { color: #EDDBBA; }");
                AppSettings.ThemeId = id;
                ThemeModule.TestAccessor.ReloadThemeSettings(new ThemeRepository());
                AvaloniaThemeResources.Apply(application, ThemeModule.Settings);
                AvaloniaThemeResources.GetThemeBrush("GitExtensionsPanelBackgroundBrush").Color.Should().Be(Color.Parse("#284269"));
            }

            window.Show();
            Layout();
            NativeTreeExpander toggle = Expander(parent);
            NativeTreeExpander other = Expander(sibling);
            toggle.Bounds.Size.Should().Be(new Size(12, 12));
            toggle.Focusable.Should().BeFalse();
            Point arrow = toggle.TranslatePoint(new Rect(toggle.Bounds.Size).Center, window)!.Value;
            Point caption = label.TranslatePoint(new Rect(label.Bounds.Size).Center, window)!.Value;

            window.MouseMove(caption, RawInputModifiers.None);
            Layout();
            parent.IsSelected.Should().BeFalse();
            AssertState(initiallyExpanded, hovered: false);
            window.MouseMove(arrow, RawInputModifiers.None);
            Layout();
            AssertState(initiallyExpanded, hovered: true);
            Border row = parent.GetVisualDescendants().OfType<Border>()
                .Single(frame => frame.Name == "PART_LayoutRoot" && frame.TemplatedParent == parent);
            row.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.A.Should().Be(0,
                "the tree changes only its glyph when the pointer enters an unselected arrow");
            window.MouseMove(caption, RawInputModifiers.None);
            Layout();

            tree.SelectedItem = parent;
            tree.Focus().Should().BeTrue();
            Layout();
            parent.IsSelected.Should().BeTrue();
            AssertState(initiallyExpanded, hovered: false);

            window.MouseMove(arrow, RawInputModifiers.None);
            Layout();
            AssertState(initiallyExpanded, hovered: true);
            window.MouseDown(arrow, MouseButton.Left);
            Layout();
            toggle.IsPressed.Should().BeTrue();
            AssertState(initiallyExpanded, hovered: true);
            window.MouseUp(arrow, MouseButton.Left);
            Layout();
            AssertState(!initiallyExpanded, hovered: true);

            window.MouseMove(caption, RawInputModifiers.None);
            Layout();
            AssertState(!initiallyExpanded, hovered: false);
            tree.SelectedItem = sibling;
            Layout();
            parent.IsSelected.Should().BeFalse();
            AssertState(!initiallyExpanded, hovered: false);

            parent.IsEnabled = false;
            Layout();
            toggle.IsEffectivelyEnabled.Should().BeFalse();
            GlyphColor(toggle).Should().Be(disabled);
            window.MouseMove(arrow, RawInputModifiers.None);
            Layout();
            GlyphColor(toggle).Should().Be(disabled);
            window.MouseMove(caption, RawInputModifiers.None);
            parent.IsEnabled = true;
            Layout();
            AssertState(!initiallyExpanded, hovered: false);

            void AssertState(bool isExpanded, bool hovered)
            {
                parent.IsExpanded.Should().Be(isExpanded);
                toggle.IsChecked.Should().Be(isExpanded);
                toggle.IsPointerOver.Should().Be(hovered);
                Color expected = isExpanded
                    ? (hovered ? expandedHover : expanded)
                    : (hovered ? expanded : collapsed);
                GlyphColor(toggle).Should().Be(expected);
                other.IsPointerOver.Should().BeFalse();
                GlyphColor(other).Should().Be(collapsed);
            }
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant = originalVariant;
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [TestCase("repo")]
    [TestCase("settings")]
    [TestCase("dialog")]
    public void Collapsing_should_move_the_caret_without_drawing_keyboard_focus_across_the_row(string host)
    {
        TreeViewItem leaf = new() { Header = "Leaf" };
        TreeViewItem branch = new() { Header = "Branch", Items = { leaf }, IsExpanded = true };
        TreeViewItem parent = host == "dialog" ? new TreeViewItem() : new NativeTreeViewItem();
        TextBlock caption = new() { Text = "Parent" };
        parent.Header = caption;
        parent.Items.Add(branch);
        parent.IsExpanded = true;
        TreeViewItem sibling = new() { Header = "Sibling" };
        TreeView tree = new()
        {
            Classes = { "gitextensions-native-tree", "gitextensions-explorer-tree" },
            Items = { parent, sibling },
        };
        tree.Classes.Set("gitextensions-dialog-tree", host == "dialog");
        tree.Classes.Set("gitextensions-hot-track-tree", host == "settings");
        tree.Classes.Set("gitextensions-hide-tree-selection", host != "settings");
        if (host == "repo")
        {
            _ = new NativeTreeKeyboardAdapter(tree);
        }

        TextBox editor = new();
        Window window = new() { Width = 320, Height = 180, Content = new StackPanel { Children = { tree, editor } } };
        try
        {
            window.Show();
            editor.Focus().Should().BeTrue();
            tree.SelectedItem = leaf;
            Layout();
            leaf.Focus(NavigationMethod.Directional).Should().BeTrue();
            Layout();
            WinFormsFocusAdorner cue = window.GetVisualDescendants().OfType<WinFormsFocusAdorner>().Single();
            Border selection = leaf.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeSelectionBorder");
            AdornerLayer.GetAdornedElement(cue).Should().BeSameAs(selection);
            cue.Bounds.Size.Should().Be(selection.Bounds.Size);

            Border frame = parent.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_NativeSelectionBorder" && border.TemplatedParent == parent);
            Point label = caption.TranslatePoint(new Rect(caption.Bounds.Size).Center, window)!.Value;
            window.MouseMove(label);
            Layout();
            caption.IsPointerOver.Should().BeTrue();
            caption.TextDecorations.Should().BeNullOrEmpty();
            if (host == "settings")
            {
                tree.TryFindResource("GitExtensionsNativeTreeHotBackgroundBrush", tree.ActualThemeVariant, out object? hot).Should().BeTrue();
                frame.Background.Should().BeSameAs(hot);
            }
            else
            {
                (frame.Background is null or ISolidColorBrush { Color.A: 0 }).Should().BeTrue();
            }

            NativeTreeExpander arrow = Expander(parent);
            Point point = arrow.TranslatePoint(new Rect(arrow.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Layout();
            parent.IsExpanded.Should().BeFalse();
            parent.IsSelected.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(parent);
            tree.SelectedItems.Cast<object>().Should().ContainSingle();
            parent.IsKeyboardFocusWithin.Should().BeTrue();
            leaf.IsKeyboardFocusWithin.Should().BeFalse();
            window.GetVisualDescendants().OfType<WinFormsFocusAdorner>().Should().BeEmpty();

            window.MouseMove(label);
            Layout();
            caption.TextDecorations.Should().BeNullOrEmpty();
            leaf.IsEffectivelyVisible.Should().BeFalse();
            IExpandCollapseProvider provider = (IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(parent)!;
            provider.Expand();
            Layout();
            leaf.IsEffectivelyVisible.Should().BeTrue();
            tree.SelectedItem.Should().BeSameAs(parent);
            tree.SelectedItem = leaf;
            editor.Focus().Should().BeTrue();
            provider.Collapse();
            Layout();
            tree.SelectedItem.Should().BeSameAs(parent);
            leaf.IsEffectivelyVisible.Should().BeFalse();
            editor.IsFocused.Should().BeTrue();

            provider.Expand();
            Layout();
            parent.Focus(NavigationMethod.Directional).Should().BeTrue();
            Press(Key.Left, PhysicalKey.ArrowLeft);
            parent.IsExpanded.Should().BeFalse();
            parent.IsKeyboardFocusWithin.Should().BeTrue();
            leaf.IsEffectivelyVisible.Should().BeFalse();
            Press(Key.Down, PhysicalKey.ArrowDown);
            tree.SelectedItem.Should().BeSameAs(sibling);

            parent.IsExpanded = true;
            parent.IsExpanded = false;
            tree.SelectedItem.Should().BeSameAs(sibling);
            parent.IsEnabled = false;
            window.MouseMove(point);
            window.MouseMove(label);
            Layout();
            arrow.IsEffectivelyEnabled.Should().BeFalse();
            (frame.Background is null or ISolidColorBrush { Color.A: 0 }).Should().BeTrue();
            caption.TextDecorations.Should().BeNullOrEmpty();
            tree.SelectedItem.Should().BeSameAs(sibling);
        }
        finally
        {
            window.Close();
        }

        return;

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, keySymbol: null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, keySymbol: null);
            Layout();
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    public void Standard_tree_should_switch_between_classic_buttons_and_dark_arrows()
    {
        using AppSettingsTestScope settings = new();
        Application application = Application.Current!;
        ThemeVariant? originalVariant = application.RequestedThemeVariant;
        TreeViewItem leaf = new() { Header = "IOException" };
        TreeViewItem parent = new() { Header = "Exception", Items = { leaf } };
        TreeView tree = new()
        {
            Classes = { "gitextensions-native-tree", "gitextensions-explorer-tree", "gitextensions-dialog-tree" },
            Items = { parent },
        };
        Window window = new() { Width = 320, Height = 180, Content = tree };
        try
        {
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AppSettings.ThemeVariations = ThemeVariations.None;
            AvaloniaThemeSettings.ApplyAppSettings();
            window.Show();
            Layout();
            NativeTreeExpander toggle = Expander(parent);
            toggle.UseClassicGlyph.Should().BeTrue();
            Border square = Part("PART_ClassicGlyph");
            Border plus = Part("PART_Plus");
            Border minus = Part("PART_Minus");
            square.Bounds.Size.Should().Be(new Size(9, 9));
            Point corner = square.TranslatePoint(default, window)!.Value;
            corner.Should().Be(new Point(Math.Round(corner.X), Math.Round(corner.Y)),
                "half-pixel edges would wash out the border and the one-pixel plus and minus strokes");
            square.BorderBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse("#919191"));
            plus.Bounds.Size.Should().Be(new Size(1, 5));
            minus.Bounds.Size.Should().Be(new Size(5, 1));
            plus.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse("#294272"));
            Point arrow = toggle.TranslatePoint(new Rect(toggle.Bounds.Size).Center, window)!.Value;
            window.MouseMove(arrow, RawInputModifiers.None);
            Layout();
            toggle.IsPointerOver.Should().BeTrue();
            minus.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse("#4B63A7"));
            window.MouseDown(arrow, MouseButton.Left);
            window.MouseUp(arrow, MouseButton.Left);
            Layout();
            parent.IsExpanded.Should().BeTrue();
            plus.IsVisible.Should().BeFalse();
            minus.IsEffectivelyVisible.Should().BeTrue();
            Expander(leaf).IsEffectivelyVisible.Should().BeFalse();

            window.MouseMove(new Point(180, 100), RawInputModifiers.None);
            AppSettings.ThemeId = ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            Layout();
            toggle.UseClassicGlyph.Should().BeFalse();
            GlyphColor(toggle).Should().Be(Colors.White);
            window.MouseMove(arrow, RawInputModifiers.None);
            Layout();
            GlyphColor(toggle).Should().Be(Color.Parse("#D9D9D9"));

            Border Part(string name) => toggle.GetVisualDescendants().OfType<Border>().Single(border => border.Name == name);
        }
        finally
        {
            window.Close();
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant = originalVariant;
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static NativeTreeExpander Expander(TreeViewItem item)
        => item.GetVisualDescendants().OfType<NativeTreeExpander>()
            .Single(toggle => toggle.Name == "PART_ExpandCollapseChevron" && toggle.TemplatedParent == item);

    private static Color GlyphColor(NativeTreeExpander toggle)
    {
        PathShape glyph = toggle.GetVisualDescendants().OfType<PathShape>().Single(path => path.Name == "ChevronPath");
        glyph.IsEffectivelyVisible.Should().BeTrue();
        Rect ink = glyph.Data!.Bounds.TransformToAABB(glyph.TransformToVisual(toggle)!.Value);
        bool dialog = toggle.FindAncestorOfType<TreeView>()!.Classes.Contains("gitextensions-dialog-tree");
        double longSide = dialog ? 7.2 : 9;
        double shortSide = dialog ? 4.8 : 6;
        ink.Width.Should().BeApproximately(toggle.IsChecked == true ? longSide : shortSide, 0.75);
        ink.Height.Should().BeApproximately(toggle.IsChecked == true ? shortSide : longSide, 0.75);
        return glyph.Fill.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
    }
}
