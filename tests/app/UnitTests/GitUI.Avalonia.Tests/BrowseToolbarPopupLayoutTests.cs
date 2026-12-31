using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.ParityCapture;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using SkiaSharp;
using Point = Avalonia.Point;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class BrowseToolbarPopupLayoutTests
{
    private static IEnumerable<TestCaseData> LayoutCases
        => from name in new[] { "branchSelect", "toolStripButtonPull" }
           from rightToLeft in new[] { false, true }
           from points in new[] { 9, 11, 14 }
           select new TestCaseData(name, rightToLeft, points);

    [AvaloniaTest]
    [TestCase("toolStripButtonLevelUp", 1.0)]
    [TestCase("toolStripButtonLevelUp", 1.5)]
    [TestCase("_NO_TRANSLATE_WorkingDir", 1.0)]
    [TestCase("_NO_TRANSLATE_WorkingDir", 1.5)]
    public void Browse_toolbar_popup_should_overlap_the_owner_by_one_device_pixel(string name, double scale)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9);
        fixture.Window.SetRenderScaling(scale);
        fixture.Settle();
        fixture.Open();
        fixture.Menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
        (fixture.Menu.Popup.VerticalOffset * scale).Should().BeApproximately(-1, 0.001);
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.5)]
    public void Browse_toolbar_popup_should_autosize_rows_with_an_authored_width(double scale)
    {
        using PopupFixture fixture = new("toolStripButtonLevelUp", rightToLeft: false, points: 9);
        fixture.Window.SetRenderScaling(scale);
        MenuItem module = fixture.Menu.Items.OfType<MenuItem>().First();
        module.Width = 200;
        module.Header = "A long module caption that needs more room than its initial width";
        MenuItem command = fixture.Menu.Items.OfType<MenuItem>().Last();
        fixture.Open();

        Point moduleOrigin = module.TranslatePoint(default, fixture.Presenter)!.Value;
        Point commandOrigin = command.TranslatePoint(default, fixture.Presenter)!.Value;
        moduleOrigin.X.Should().Be(commandOrigin.X).And.Be(0);
        module.Bounds.Width.Should().Be(command.Bounds.Width).And.BeGreaterThan(200);
        fixture.Menu.Hide();
        fixture.Menu.Items.Remove(module);
        module.Width.Should().Be(200);
    }

    [AvaloniaTest]
    [TestCase("menuCommitInfoPosition")]
    [TestCase("toolStripButtonLevelUp")]
    [TestCase("toolStripWorktrees")]
    [TestCase("branchSelect")]
    [TestCase("toolStripButtonPull")]
    [TestCase("toolStripSplitStash")]
    [TestCase("userShell")]
    public void Browse_toolbar_menus_should_open_unselected_by_mouse_and_select_the_first_enabled_command_by_keyboard(string name)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9);
        fixture.Window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = true;
        MenuFlyout menu = fixture.Menu;
        Rect arrow = fixture.Owner.DropDownButtonBounds;
        Point point = fixture.Owner.TranslatePoint(arrow.Center, fixture.Window)!.Value;
        fixture.Window.MouseMove(point);
        fixture.Window.MouseDown(point, MouseButton.Left);
        try
        {
            fixture.Settle();
            menu.IsOpen.Should().BeTrue();
        }
        finally
        {
            fixture.Window.MouseUp(point, MouseButton.Left);
        }

        fixture.Settle();
        menu.IsOpen.Should().BeTrue();
        menu.ShowMode.Should().Be(FlyoutShowMode.Transient);
        menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
        menu.Popup.VerticalOffset.Should().Be(-1);
        AssertSourceLayout(fixture);
        MenuItem[] commands = menu.Items.OfType<MenuItem>().ToArray();
        commands.Should().OnlyContain(item => !item.IsSelected);
        fixture.Presenter.SelectedItem.Should().BeNull();
        fixture.Window.TryFindResource("GitExtensionsMenuBackgroundBrush", fixture.Window.ActualThemeVariant, out object? menuBrush).Should().BeTrue();
        fixture.Presenter.Background.Should().BeSameAs(menuBrush);
        MenuItem first = commands.First(item => item.IsVisible && item.IsEffectivelyEnabled);
        first.Classes.Should().Contain("gitextensions-filter-menu-system-renderer");
        TopLevel root = TopLevel.GetTopLevel(first)!;
        root.MouseMove(first.TranslatePoint(new Rect(first.Bounds.Size).Center, root)!.Value);
        fixture.Settle();
        first.IsSelected.Should().BeTrue();
        Border selection = first.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_NativeSelectionBorder" && ReferenceEquals(part.TemplatedParent, first));
        selection.IsVisible.Should().BeTrue();
        fixture.Window.TryFindResource("GitExtensionsHighlightBackgroundBrush", fixture.Window.ActualThemeVariant, out object? highlight)
            .Should().BeTrue();
        ColorOf(selection.Background).Should().Be(ColorOf((IBrush?)highlight));
        menu.Hide();
        fixture.Settle();
        commands.Should().OnlyContain(item => !item.IsSelected);

        fixture.Window.MouseMove(new Point(600, 400));
        fixture.Owner.Focus(NavigationMethod.Tab).Should().BeTrue();
        fixture.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
        fixture.Window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
        fixture.Settle();
        menu.IsOpen.Should().BeTrue();
        menu.ShowMode.Should().Be(FlyoutShowMode.Standard);
        fixture.Presenter.SelectedItem.Should().BeSameAs(first);
        commands.Where(item => item.IsSelected).Should().Equal(first);
    }

    [AvaloniaTest]
    public void Pull_should_refresh_fetch_all_visibility_before_sizing_the_retained_dropdown()
    {
        using PopupFixture fixture = new("toolStripButtonPull", rightToLeft: false, points: 9);
        IGitModule module = fixture.Form.Module;
        module.IsValidGitWorkingDir().Returns(true);
        foreach (bool multiple in new[] { false, true, false })
        {
            module.GetRemoteNames().Returns(multiple ? new[] { "origin", "upstream" } : new[] { "origin" });
            fixture.Open();
            fixture.Form.fetchAllToolStripMenuItem.IsVisible.Should().Be(multiple);
            AssertSourceLayout(fixture);
            fixture.Menu.Hide();
            fixture.Settle();
        }
    }

    [AvaloniaTest]
    public void Working_directory_should_retain_its_hosted_editor_layout_and_toolbar_placement()
    {
        using PopupFixture fixture = new("_NO_TRANSLATE_WorkingDir", rightToLeft: true, points: 9);
        fixture.Open();
        fixture.Menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
        fixture.Menu.Popup.VerticalOffset.Should().Be(-1);
        fixture.Presenter.Classes.Should().Contain("gitextensions-working-directory-menu")
            .And.NotContain("gitextensions-filter-menu");
        MenuItem host = fixture.Menu.Items.OfType<MenuItem>().First();
        host.Classes.Should().Contain("gitextensions-working-directory-filter")
            .And.NotContain("gitextensions-filter-menu");
        host.Header.Should().BeAssignableTo<TextBox>().Which.IsEffectivelyVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCaseSource(nameof(LayoutCases))]
    public void Browse_selectors_should_use_source_rows_and_padding_in_the_real_popup_before_and_after_reopening(
        string name, bool rightToLeft, int points)
    {
        using PopupFixture fixture = new(name, rightToLeft, points);
        object?[] retained = fixture.Menu.Items.ToArray();
        for (int cycle = 0; cycle < 2; cycle++)
        {
            fixture.Open();
            AssertSourceLayout(fixture);
            if (OperatingSystem.IsWindows())
            {
                Size expectedSize = (name, points) switch
                {
                    ("branchSelect", 9) => new Size(396, 164),
                    ("branchSelect", 11) => new Size(469, 178),
                    ("branchSelect", 14) => new Size(580, 220),
                    ("toolStripButtonPull", 9) => new Size(260, 148),
                    ("toolStripButtonPull", 11) => new Size(302, 160),
                    ("toolStripButtonPull", 14) => new Size(369, 196),
                    _ => throw new InvalidOperationException("The native selector matrix must declare its observed source size."),
                };
                fixture.Presenter.Bounds.Size.Should().Be(expectedSize,
                    "Open Sans at 96 DPI must size the same captions and explicit shortcuts in both directions");
            }

            fixture.Menu.Items.Should().Equal(retained, "the adapter must retain its supplied source command objects");
            fixture.Menu.Hide();
            fixture.Settle();
        }
    }

    [AvaloniaTest]
    [TestCase("branchSelect", false)]
    [TestCase("branchSelect", true)]
    [TestCase("toolStripButtonPull", false)]
    [TestCase("toolStripButtonPull", true)]
    public void Browse_popup_should_remeasure_actual_caption_shortcut_visibility_and_font_changes_without_losing_owned_rows(
        string name, bool rightToLeft)
    {
        using PopupFixture fixture = new(name, rightToLeft, 9);
        fixture.Open();
        AssertSourceLayout(fixture);
        MenuItem changed = fixture.Menu.Items.OfType<MenuItem>().First();
        string? originalHeader = changed.Header as string;
        changed.Header = "A deliberately wider source _caption with a literal __underscore";
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(changed, "Ctrl+Shift+B, Alt+LButton");
        fixture.Settle();
        AssertSourceLayout(fixture);
        TextBlock shortcutText = changed.GetVisualDescendants().OfType<TextBlock>()
            .Single(part => part.Name == "PART_InputGestureText" && ReferenceEquals(part.TemplatedParent, changed));
        shortcutText.Text.Should().Be("Ctrl+Shift+B, Alt+LButton");
        double wider = fixture.Presenter.Bounds.Width;
        changed.Header = originalHeader;
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(changed, string.Empty);
        fixture.Owner.FontSize = 14 * 96d / 72;
        fixture.Settle();
        AssertSourceLayout(fixture);
        shortcutText.Text.Should().NotBe("Ctrl+Shift+B, Alt+LButton",
            "removing the source override must restore the template's actual executable gesture binding");
        fixture.Owner.FontSize = 12;
        fixture.Settle();
        AssertSourceLayout(fixture);
        fixture.Presenter.Bounds.Width.Should().BeLessThan(wider);
        changed.IsVisible = false;
        fixture.Settle();
        AssertSourceLayout(fixture);
        changed.IsVisible = true;
        fixture.Settle();
        AssertSourceLayout(fixture);
    }

    [AvaloniaTest]
    [TestCase("branchSelect", false)]
    [TestCase("branchSelect", true)]
    [TestCase("toolStripButtonPull", false)]
    [TestCase("toolStripButtonPull", true)]
    public void Browse_popup_should_paint_its_border_over_the_native_canvas_without_reserving_an_extra_content_inset(
        string name, bool dark)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9, dark: dark);
        fixture.Open();
        AssertSourceLayout(fixture);
        Border chrome = fixture.Presenter.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot");
        chrome.BorderThickness.Should().Be(new Thickness(1));
        chrome.Padding.Should().Be(default(Thickness));
        MenuItem first = fixture.Menu.Items.OfType<MenuItem>().First(item => item.IsVisible);
        Point firstOrigin = first.TranslatePoint(default, fixture.Presenter)
            ?? throw new InvalidOperationException("The real source row must have a popup-relative origin.");
        firstOrigin.X.Should().Be(0, "the source native border overlays its item canvas");
        firstOrigin.Y.Should().Be(2);
        TopLevel root = TopLevel.GetTopLevel(fixture.Presenter)
            ?? throw new InvalidOperationException("The retained popup must have a rendered root.");
        Point origin = fixture.Presenter.TranslatePoint(default, root)
            ?? throw new InvalidOperationException("The popup frame must have an actual rendered origin.");
        using WriteableBitmap frame = root.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("The actual opened popup must render a frame.");
        using MemoryStream stream = new();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using SKBitmap pixels = SKBitmap.Decode(stream)
            ?? throw new InvalidOperationException("The retained popup frame must decode.");
        Color border = ColorOf(chrome.BorderBrush);
        Color background = ColorOf(fixture.Presenter.Background);
        int x = (int)origin.X;
        int y = (int)origin.Y;
        pixels.GetPixel(x, y).Should().Be(new SKColor(border.R, border.G, border.B, border.A));
        pixels.GetPixel(x + 1, y + 1).Should().Be(new SKColor(background.R, background.G, background.B, background.A));
    }

    [AvaloniaTest]
    [TestCase("branchSelect", false)]
    [TestCase("branchSelect", true)]
    [TestCase("toolStripButtonPull", false)]
    [TestCase("toolStripButtonPull", true)]
    public void Popup_tree_should_keep_native_raw_color_roles_separate_from_renderer_paint(string name, bool dark)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9, dark: dark);
        fixture.Form.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        // Exercise Professional explicitly. In light System mode the popup and raw Control colors coincide.
        fixture.Window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = false;
        fixture.Window.TryFindResource("GitExtensionsControlForegroundBrush", fixture.Window.ActualThemeVariant, out object? ambientForeground).Should().BeTrue();
        string expectedForeground = ToArgb(ColorOf((IBrush?)ambientForeground));
        MenuItem detached = new() { Header = "Detached source item" };
        TopLevel.GetTopLevel(detached).Should().BeNull();
        ColorOf(detached.Foreground).Should().Be(Colors.Black,
            "the detached framework default is not the source's themed ambient ForeColor");
        ReadDetached().Colors.Foreground.Should().Be(expectedForeground);
        detached.Foreground = Brushes.Cyan;
        ReadDetached().Colors.Foreground.Should().Be("#FF00FFFF");
        detached.ClearValue(TemplatedControl.ForegroundProperty);
        ReadDetached().Colors.Foreground.Should().Be(expectedForeground);
        using (detached.SetValue(TemplatedControl.ForegroundProperty, Brushes.Red, BindingPriority.StyleTrigger))
        {
            ReadDetached().Colors.Foreground.Should().Be(expectedForeground,
                "a template or hover style is paint, not an authored raw ForeColor");
        }

        fixture.Open();
        fixture.Window.TryFindResource("GitExtensionsControlBackgroundBrush", fixture.Window.ActualThemeVariant, out object? rawBackground).Should().BeTrue();

        // This detached layout fixture loads static styles, not the desktop theme
        // publisher. Runtime Apply publishes both aliases from the same resolved
        // SystemColors.Control value; keep that raw role local to this fixture.
        fixture.Form.Resources["GitExtensionsKnownColorControlBrush"] = rawBackground;
        string expectedBackground = ToArgb(ColorOf((IBrush?)rawBackground));
        Color renderedBackground = ColorOf(fixture.Presenter.Background);
        ToArgb(renderedBackground).Should().NotBe(expectedBackground,
            "the source's raw popup BackColor differs from its Professional renderer's body color");
        MenuItem item = fixture.Menu.Items.OfType<MenuItem>().First();
        item.Foreground = Brushes.Cyan;
        item.BorderBrush = Brushes.Magenta;
        fixture.Settle();

        CaptureNode popup = ReadPopup();
        popup.Colors.Background.Should().Be(expectedBackground);
        popup.Colors.DisabledBackground.Should().Be(expectedBackground);
        CaptureNode firstItem = popup.Children.First(child => child.ControlKind == "menuItem");
        firstItem.Colors.Foreground.Should().Be("#FF00FFFF",
            "the source reader records the item's explicitly resolved ForeColor, not a generic framework palette");
        firstItem.Colors.Border.Should().BeNull(
            "ToolStripItem has no raw border role; selection borders belong to its renderer");
        ColorOf(item.BorderBrush).Should().Be(Colors.Magenta,
            "capturing must neither rewrite nor mistake the unused inherited Avalonia brush for native item chrome");

        foreach (Color authored in new[] { Color.Parse("#00FFFFFF"), Colors.CornflowerBlue })
        {
            item.Background = new SolidColorBrush(authored);
            fixture.Settle();
            CaptureNode authoredItem = ReadPopup().Children.First(child => child.ControlKind == "menuItem");
            authoredItem.Colors.Background.Should().Be(ToArgb(authored));
            authoredItem.Colors.DisabledBackground.Should().Be(ToArgb(authored));
        }

        item.ClearValue(TemplatedControl.BackgroundProperty);
        fixture.Settle();
        ReadPopup().Children.First(child => child.ControlKind == "menuItem").Colors.Background.Should().Be(expectedBackground,
            "clearing an authored BackColor must restore the native ambient role, not the template's renderer paint");
        using (item.SetValue(TemplatedControl.BackgroundProperty, Brushes.Lime, BindingPriority.StyleTrigger))
        {
            fixture.Settle();
            ColorOf(item.Background).Should().Be(Colors.Lime);
            ReadPopup().Children.First(child => child.ControlKind == "menuItem").Colors.Background.Should().Be(expectedBackground,
                "a framework style-trigger background is renderer paint, not an authored native BackColor");
        }

        fixture.Presenter.Background = Brushes.Orange;
        fixture.Settle();
        ReadPopup().Colors.Background.Should().Be(expectedBackground,
            "changing the rendered surface must not overwrite the separate ambient property role");
        TopLevel root = TopLevel.GetTopLevel(fixture.Presenter)
            ?? throw new InvalidOperationException("The actual popup must retain its rendered root.");
        Point origin = fixture.Presenter.TranslatePoint(default, root)
            ?? throw new InvalidOperationException("The popup must have an actual frame origin.");
        using WriteableBitmap frame = root.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("The opened popup must have an actual rendered frame.");
        using MemoryStream stream = new();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        using SKBitmap pixels = SKBitmap.Decode(stream)
            ?? throw new InvalidOperationException("The actual popup frame must decode.");
        pixels.GetPixel((int)origin.X + 1, (int)origin.Y + 1).Should().Be(new SKColor(255, 165, 0, 255),
            "the diagnostic paint change remains visible in the independent image even though raw BackColor is unchanged");

        CaptureNode ReadPopup() => new AvaloniaControlTreeReader(fixture.Form, renderScale: 1)
            .ReadSurface(fixture.Presenter, "popup:0", new PixelRect(0, 0,
                (int)fixture.Presenter.Bounds.Width, (int)fixture.Presenter.Bounds.Height)).Root;

        CaptureNode ReadDetached() => new AvaloniaControlTreeReader(fixture.Window, renderScale: 1)
            .ReadPrimary(detached, new PixelSize(40, 22)).Root;

        static string ToArgb(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    [AvaloniaTest]
    [TestCase("branchSelect")]
    [TestCase("toolStripButtonPull")]
    public void Source_shortcut_scope_should_release_only_its_owned_text_value_and_restore_the_live_template_binding(string name)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9);
        fixture.Open();
        MenuItem command = fixture.Menu.Items.OfType<MenuItem>().First();
        TextBlock text = command.GetVisualDescendants().OfType<TextBlock>()
            .Single(part => part.Name == "PART_InputGestureText" && ReferenceEquals(part.TemplatedParent, command));
        string source = WinFormsToolStripMenuSizer.GetShortcutDisplayString(command)
            ?? throw new InvalidOperationException("The source probe must supply its explicit shortcut caption.");
        text.Text.Should().Be(source);
        text.Text = "Authored template override";
        WinFormsToolStripMenuSizer.ClearToolbarDropDown(fixture.Menu);
        text.Text.Should().Be("Authored template override");
        text.ClearValue(TextBlock.TextProperty);
        string? fallback = text.Text;
        WinFormsToolStripMenuSizer.ConfigureToolbarDropDown(fixture.Menu, fixture.Owner);
        fixture.Menu.Hide();
        fixture.Settle();
        fixture.Open();
        text.Text.Should().Be(source);
        WinFormsToolStripMenuSizer.ClearToolbarDropDown(fixture.Menu);
        text.Text.Should().Be(fallback);
        command.InputGesture = new KeyGesture(Key.F8);
        fixture.Settle();
        text.Text.Should().Contain("F8", "the original template binding must remain active after adapter retirement");
    }

    [AvaloniaTest]
    [TestCase("branchSelect")]
    [TestCase("toolStripButtonPull")]
    public void Source_shortcut_scope_should_follow_actual_template_replacement_and_release_the_detached_part(string name)
    {
        using PopupFixture fixture = new(name, rightToLeft: false, points: 9);
        fixture.Open();
        MenuItem command = fixture.Menu.Items.OfType<MenuItem>().First();
        TextBlock previous = ShortcutPart(command);
        string source = WinFormsToolStripMenuSizer.GetShortcutDisplayString(command)
            ?? throw new InvalidOperationException("The source probe must supply its explicit shortcut caption.");
        TextBlock replacement = new() { Name = "PART_InputGestureText" };
        replacement.SetValue(TextBlock.TextProperty, "Replacement fallback", BindingPriority.Template);
        command.Template = new FuncControlTemplate<MenuItem>((_, _) => replacement);
        command.ApplyTemplate();
        fixture.Settle();
        ShortcutPart(command).Should().BeSameAs(replacement);
        replacement.Text.Should().Be(source);
        previous.TemplatedParent.Should().BeNull();
        previous.Text.Should().NotBe(source);
        command.Template = null;
        command.ApplyTemplate();
        fixture.Settle();
        replacement.TemplatedParent.Should().BeNull();
        replacement.Text.Should().Be("Replacement fallback", "removing a template must release the detached source override even without a new TemplateApplied event");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Source_shortcut_scope_should_not_retain_a_part_replaced_or_retired_synchronously_during_text_publication(bool retireScope)
    {
        using PopupFixture fixture = new("toolStripButtonPull", rightToLeft: false, points: 9);
        fixture.Open();
        MenuItem command = fixture.Menu.Items.OfType<MenuItem>().First();
        string source = WinFormsToolStripMenuSizer.GetShortcutDisplayString(command)
            ?? throw new InvalidOperationException("The source probe must supply its explicit shortcut caption.");
        TextBlock first = new() { Name = "PART_InputGestureText" };
        TextBlock second = new() { Name = "PART_InputGestureText" };
        first.SetValue(TextBlock.TextProperty, "First fallback", BindingPriority.Template);
        second.SetValue(TextBlock.TextProperty, "Second fallback", BindingPriority.Template);
        bool intercepted = false;
        first.PropertyChanged += (_, change) =>
        {
            if (!intercepted && change.Property == TextBlock.TextProperty && first.Text == source)
            {
                intercepted = true;
                if (retireScope)
                {
                    WinFormsToolStripMenuSizer.ClearToolbarDropDown(fixture.Menu);
                }
                else
                {
                    command.Template = new FuncControlTemplate<MenuItem>((_, _) => second);
                    command.ApplyTemplate();
                }
            }
        };
        command.Template = new FuncControlTemplate<MenuItem>((_, _) => first);
        command.ApplyTemplate();
        fixture.Settle();
        intercepted.Should().BeTrue("the actual source text publication must trigger the synchronous lifetime change");
        first.Text.Should().Be("First fallback");
        if (retireScope)
        {
            command.Classes.Should().NotContain("gitextensions-filter-menu");
        }
        else
        {
            ShortcutPart(command).Should().BeSameAs(second);
            first.TemplatedParent.Should().BeNull();
            second.Text.Should().Be(source);
            WinFormsToolStripMenuSizer.ClearToolbarDropDown(fixture.Menu);
            second.Text.Should().Be("Second fallback");
        }
    }

    private static Color ColorOf(IBrush? brush)
        => brush is ISolidColorBrush solid ? solid.Color : throw new InvalidOperationException("The source popup paint must resolve to a solid brush.");

    private static TextBlock ShortcutPart(MenuItem item)
        => item.GetVisualDescendants().OfType<TextBlock>()
            .Single(part => part.Name == "PART_InputGestureText" && ReferenceEquals(part.TemplatedParent, item));

    private static void AssertSourceLayout(PopupFixture fixture)
    {
        MenuFlyout menu = fixture.Menu;
        MenuItem[] commands = menu.Items.OfType<MenuItem>().ToArray();
        double tabWidth = Math.Ceiling(NativeToolStripDropDownLayout.MeasureSourceText(fixture.Owner, "\t").Width);
        int maximumTextWidth = 0;
        int maximumTextHeight = 0;
        foreach (MenuItem command in commands)
        {
            string caption = AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(command.Header as string ?? string.Empty)
                .Replace("&", "&&", StringComparison.Ordinal);
            string shortcut = WinFormsToolStripMenuSizer.GetShortcutDisplayString(command) ?? command.InputGesture?.ToString() ?? string.Empty;
            Size text = NativeToolStripDropDownLayout.MeasureSourceText(command, caption);
            Size gesture = NativeToolStripDropDownLayout.MeasureSourceText(command, shortcut);
            maximumTextWidth = Math.Max(maximumTextWidth, (int)Math.Ceiling(text.Width + tabWidth + gesture.Width));
            maximumTextHeight = Math.Max(maximumTextHeight, (int)Math.Ceiling(Math.Max(text.Height, gesture.Height)));
        }

        // Native Browse probes establish image gutter25, text padding8/9 and arrow10+8;
        // native row height adds text padding2, rounds up to even and adds its final2.
        int expectedWidth = 25 + 8 + maximumTextWidth + 9 + 10 + 8;
        int rowHeight = Math.Max(maximumTextHeight + 2, 16 + 4);
        rowHeight += rowHeight % 2;
        rowHeight += 2;
        int popupWidth = expectedWidth + 1;
        fixture.Presenter.Classes.Should().Contain("gitextensions-filter-menu",
            "Browse selectors must opt into the already source-measured ToolStrip popup algorithm");
        double y = 2;
        foreach (Control control in menu.Items.OfType<Control>())
        {
            if (!control.IsVisible)
            {
                control.IsEffectivelyVisible.Should().BeFalse();
                continue;
            }

            double height = control is Separator ? 6 : rowHeight;
            Point origin = control.TranslatePoint(default, fixture.Presenter)
                ?? throw new InvalidOperationException("The actual popup row must have an arranged origin.");
            origin.Y.Should().Be(y);
            if (control is Separator)
            {
                origin.X.Should().Be(2);
                control.Bounds.Size.Should().Be(new Size(popupWidth - 4, height));
            }
            else
            {
                origin.X.Should().Be(0);
                control.Bounds.Size.Should().Be(new Size(expectedWidth, height));
            }

            y += height;
        }

        fixture.Presenter.Bounds.Size.Should().Be(new Size(popupWidth, y + 2));
        fixture.Menu.Items.OfType<MenuItem>().Should().OnlyContain(item => item.FontSize == fixture.Owner.FontSize);
        foreach (MenuItem command in commands)
        {
            if (WinFormsToolStripMenuSizer.GetShortcutDisplayString(command) is string sourceShortcut)
            {
                TextBlock text = command.GetVisualDescendants().OfType<TextBlock>()
                    .Single(part => part.Name == "PART_InputGestureText" && ReferenceEquals(part.TemplatedParent, command));
                text.Text.Should().Be(sourceShortcut, "the source hotkey caption must be painted, not merely measured");
            }
        }
    }

    private sealed class PopupFixture : IDisposable
    {
        private readonly JoinableTaskContext? _previousContext;
        private readonly JoinableTaskContext _context;

        public PopupFixture(string name, bool rightToLeft, int points, bool dark = false)
        {
            AvaloniaSynchronizationContext.InstallIfNeeded();
            _previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
            _context = new JoinableTaskContext(Thread.CurrentThread, SynchronizationContext.Current);
            ThreadHelper.JoinableTaskContext = _context;
            Form = new FormBrowse();
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            (typeof(GitModuleForm).GetProperty(nameof(GitModuleForm.UICommands), BindingFlags.Instance | BindingFlags.Public)
                ?? throw new InvalidOperationException("The original-shaped UICommands boundary must remain available."))
                .SetValue(Form, commands);
            Owner = Form.FindControl<NativeToolStripSplitButton>(name)
                ?? throw new InvalidOperationException("The actual Browse must retain its source-named selector.");
            Menu = Owner.Flyout as MenuFlyout
                ?? throw new InvalidOperationException("The actual source selector must retain its menu.");
            Owner.IsEnabled = true;
            Owner.FontSize = points * 96d / 72;
            if (name == "branchSelect")
            {
                MenuItem checkout = new()
                {
                    Header = "Chec_kout branch...",
                    InputGesture = new KeyGesture(Key.OemPeriod, KeyModifiers.Control),
                };
                WinFormsToolStripMenuSizer.SetShortcutDisplayString(checkout, "Ctrl+OemPeriod");
                Menu.Items.Add(checkout);
                Menu.Items.Add(new Separator());
                foreach (string branch in new[]
                {
                    "Avalonia_Port", "backup/Avalonia_Port-pre-upstream-rebase-20260816",
                    "backup/Avalonia_Port-pre-upstream-rebase-20260830", "backup/Avalonia_Port-pre-upstream-rebase-20261004",
                    "backup/master-pre-Avalonia-merge-20261004", "master",
                })
                {
                    MenuItem item = new() { Header = branch.Replace("_", "__", StringComparison.Ordinal) };
                    Menu.Items.Add(item);
                }
            }
            else if (name == "toolStripButtonPull")
            {
                Form.pullToolStripMenuItem1.InputGesture = new KeyGesture(Key.Down, KeyModifiers.Control);
                WinFormsToolStripMenuSizer.SetShortcutDisplayString(Form.pullToolStripMenuItem1, "Ctrl+Down");
            }
            else if (name is "toolStripButtonLevelUp" or "toolStripWorktrees")
            {
                // Repository rows are supplied after construction on the live Browse form.
                Menu.Items.Add(new MenuItem { Header = name == "toolStripButtonLevelUp" ? "modules/clean (main)" : "repository (main)" });
                Menu.Items.Add(new Separator());
                Menu.Items.Add(new MenuItem { Header = name == "toolStripButtonLevelUp" ? "Update all submodules" : "Manage worktrees..." });
            }
            else if (name == "userShell" && Menu.Items.Count == 0)
            {
                // The machine running a layout test may have no discoverable shell.
                Menu.Items.Add(new MenuItem { Header = "Terminal" });
                Owner.IsVisible = true;
            }

            // Keep the actual source-named button, retained menu and opening handlers, but
            // do not start Browse repository/plugin lifecycles for a layout contract.
            Form.ToolStripMain.Items.Remove(Owner);
            Window = new Window
            {
                Width = 1800,
                Height = 650,
                FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                Content = new Border { Child = Owner, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top },
            };
            Window.Show();
            Settle();
        }

        public FormBrowse Form { get; }

        public Window Window { get; }

        public NativeToolStripSplitButton Owner { get; }

        public MenuFlyout Menu { get; }

        public MenuFlyoutPresenter Presenter => Menu.Popup.Child as MenuFlyoutPresenter
            ?? throw new InvalidOperationException("The real source popup presenter must be available after opening.");

        public void Open()
        {
            if (Owner is IconSplitButton icon)
            {
                icon.ShowDropDown();
            }
            else
            {
                Menu.ShowAt(Owner);
            }

            Settle();
            Menu.IsOpen.Should().BeTrue();
        }

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            Menu.Hide();
            Window.Close();
            try
            {
                ((IDisposable)Form).Dispose();
            }
            finally
            {
                ThreadHelper.JoinableTaskContext = _previousContext!;
                _context.Dispose();
            }
        }
    }
}
