using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Theming;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using SkiaSharp;
using Color = Avalonia.Media.Color;
using ColorHelper = GitExtUtils.GitUI.Theming.ColorHelper;
using DrawingColor = System.Drawing.Color;
using KnownColor = System.Drawing.KnownColor;
using Point = Avalonia.Point;
using SourceControls = GitUI.Compat.WinFormsControls;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class MainWindowMenuChromeTests
{
    [AvaloniaTest]
    [TestCaseSource(nameof(TitlePaddingCases))]
    public void Top_title_padded_allocation_should_receive_actual_pointer_hover_and_native_chrome(string theme, string region)
    {
        using MenuFixture fixture = new(theme);
        fixture.RenderPointerFrame();
        Rect allocation = fixture.Title.Bounds;
        Point point = fixture.TitleInputPoint(fixture.Title, region);
        fixture.Window.MouseMove(new Point(300, 100));
        fixture.Window.MouseMove(point);
        fixture.Layout();
        fixture.RetainTitleHover(theme, region);

        fixture.AssertTitleHit(fixture.Title, point);
        fixture.Title.IsPointerOver.Should().BeTrue("the complete allocated title must receive pointer input at {0}", region);
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.AssertHoveredTitleChrome(fixture.Title);
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);

        fixture.Window.MouseMove(new Point(300, 100));
        fixture.Layout();
        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        GetColor(fixture.TitleChrome.Background).A.Should().Be(0);
        fixture.Title.Bounds.Should().Be(allocation);
    }

    [AvaloniaTest]
    [TestCaseSource(nameof(TitlePaddingCases))]
    public void Top_title_padded_allocation_should_open_its_popup_on_actual_pointer_press(string theme, string region)
    {
        using MenuFixture fixture = new(theme);
        fixture.RenderPointerFrame();
        Point point = fixture.TitleInputPoint(fixture.Title, region);
        fixture.Window.MouseMove(point);
        fixture.Layout();
        fixture.AssertTitleHit(fixture.Title, point);
        fixture.Title.IsPointerOver.Should().BeTrue();
        fixture.Window.MouseDown(point, MouseButton.Left);
        bool openedOnPress = fixture.Title.IsSubMenuOpen;
        fixture.Window.MouseUp(point, MouseButton.Left);
        fixture.Layout();

        openedOnPress.Should().BeTrue("the actual pointer press must open the title at {0}, not only over caption ink", region);
        fixture.Title.IsPointerOver.Should().Be(!fixture.PopupBounds(fixture.Title).Contains(point),
            "the actual popup owns the connected bottom seam after opening");
        fixture.Title.IsSubMenuOpen.Should().BeTrue();
        fixture.AssertOpenTitleChrome();
        fixture.AssertTitleText();
        TopLevel.GetTopLevel(fixture.PopupItem).Should().NotBeNull("the press must open the actual child popup");
    }

    [AvaloniaTest]
    [TestCaseSource(nameof(TitlePaddingCases))]
    public void Top_title_padded_siblings_should_follow_closed_hover_and_switch_the_open_menu(string theme, string region)
    {
        using MenuFixture fixture = new(theme, includeSiblingTitles: true);
        fixture.RenderPointerFrame();
        Point point = fixture.TitleInputPoint(fixture.SiblingTitle, region);
        fixture.Window.MouseMove(point);
        fixture.Layout();
        fixture.AssertTitleHit(fixture.SiblingTitle, point);

        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.SiblingTitle.IsPointerOver.Should().BeTrue();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.SiblingTitle.IsSubMenuOpen.Should().BeFalse();
        fixture.AssertHoveredTitleChrome(fixture.SiblingTitle);

        fixture.ClickTitle();
        fixture.Title.IsSubMenuOpen.Should().BeTrue();
        fixture.PopupBounds(fixture.Title).Contains(point).Should().BeFalse(
            "the fixture's first popup must not cover the sibling padding that is being tested");
        fixture.Window.MouseMove(point);
        fixture.Layout();

        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.SiblingTitle.IsSubMenuOpen.Should().BeTrue("an open menu must switch across the whole sibling allocation at {0}", region);
        fixture.SiblingTitle.IsPointerOver.Should().Be(!fixture.PopupBounds(fixture.SiblingTitle).Contains(point),
            "the newly opened sibling popup owns its actual connected bottom seam");
        Border chrome = fixture.GetTitleChrome(fixture.SiblingTitle);
        fixture.Window.TryFindResource("GitExtensionsNativeMenuOpenBackgroundBrush", fixture.Window.ActualThemeVariant, out object? background)
            .Should().BeTrue();
        chrome.Background.Should().BeSameAs(background);
        GetColor(chrome.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuOpenBorderBrush"));
        chrome.BorderThickness.Should().Be(new Thickness(1, 1, 1, 0));

        Point outside = new(300, 100);
        fixture.Window.MouseMove(outside);
        fixture.Window.MouseDown(outside, MouseButton.Left);
        fixture.Window.MouseUp(outside, MouseButton.Left);
        fixture.Layout();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.SiblingTitle.IsSubMenuOpen.Should().BeFalse();
        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.SiblingTitle.IsPointerOver.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase("title")]
    [TestCase("command")]
    [TestCase("command through owner")]
    [TestCase("empty client area")]
    public void Top_title_drag_should_switch_menus_and_match_the_source_release(string release)
    {
        using MenuFixture fixture = new("light", includeSiblingTitles: true);
        Menu menu = (Menu)fixture.Title.Parent!;
        MenuItem command = new SourceControls.ToolStripMenuItem { Header = "_About" };
        MenuItem tools = new SourceControls.ToolStripMenuItem { Header = "_Tools", Items = { new MenuItem { Header = "Options" } } };
        MenuItem help = new SourceControls.ToolStripMenuItem { Header = "_Help", Items = { command } };
        menu.Items.Add(tools);
        menu.Items.Add(help);
        int clicks = 0;
        command.Click += (_, _) => clicks++;
        IPointer? pressedPointer = null;
        fixture.Window.AddHandler(InputElement.PointerPressedEvent,
            (_, e) => pressedPointer = e.Pointer, RoutingStrategies.Tunnel);
        fixture.RenderPointerFrame();

        Point start = fixture.TitleInputPoint(fixture.Title, "text");
        fixture.Window.MouseMove(start);
        fixture.Window.MouseDown(start, MouseButton.Left);
        fixture.RenderPointerFrame();
        fixture.Title.IsSubMenuOpen.Should().BeTrue();

        foreach (MenuItem title in new[] { fixture.SiblingTitle, tools, help })
        {
            Point point = fixture.TitleInputPoint(title, "text");
            fixture.Window.MouseMove(point, RawInputModifiers.LeftMouseButton);
            fixture.RenderPointerFrame();
            menu.Items.OfType<MenuItem>().Where(item => item.IsSubMenuOpen).Should().Equal(title);
        }

        bool commandReleased = release.StartsWith("command", StringComparison.Ordinal);
        if (commandReleased)
        {
            TopLevel popup = TopLevel.GetTopLevel(command)
                ?? throw new AssertionException("The enabled command must be attached to the open popup.");
            Point point = command.TranslatePoint(new Rect(command.Bounds.Size).Center, popup)!.Value;
            if (release == "command")
            {
                popup.MouseMove(point, RawInputModifiers.LeftMouseButton);
                popup.MouseUp(point, MouseButton.Left);
            }
            else
            {
                // Native implicit grabs deliver the release to the owner under the popup.
                InputElement client = (InputElement)fixture.Window.Content!;
                Point ownerPoint = fixture.Window.PointToClient(popup.PointToScreen(point));
                PointerPointProperties properties = new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                client.RaiseEvent(new PointerReleasedEventArgs(client, pressedPointer!, fixture.Window, ownerPoint, 0,
                    properties, KeyModifiers.None, MouseButton.Left));
                fixture.Window.MouseUp(new Point(330, 120), MouseButton.Left);
            }
        }
        else
        {
            Point point = release == "title" ? fixture.TitleInputPoint(help, "text") : new Point(330, 120);
            fixture.Window.MouseMove(point, RawInputModifiers.LeftMouseButton);
            fixture.Window.MouseUp(point, MouseButton.Left);
        }

        fixture.RenderPointerFrame();
        clicks.Should().Be(commandReleased ? 1 : 0);
        help.IsSubMenuOpen.Should().Be(!commandReleased);
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Top_title_padded_disabled_item_should_not_open_or_paint_hover_chrome(string theme)
    {
        using MenuFixture fixture = new(theme, includeSiblingTitles: true);
        fixture.RenderPointerFrame();
        foreach (string region in new[] { "left", "right", "top", "bottom", "text" })
        {
            fixture.Window.MouseMove(new Point(300, 100));
            Point point = fixture.TitleInputPoint(fixture.DisabledTitle, region);
            fixture.Window.MouseMove(point);
            fixture.Window.MouseDown(point, MouseButton.Left);
            fixture.Window.MouseUp(point, MouseButton.Left);
            fixture.Layout();

            fixture.DisabledTitle.IsSubMenuOpen.Should().BeFalse();
            fixture.Title.IsSubMenuOpen.Should().BeFalse();
            fixture.SiblingTitle.IsSubMenuOpen.Should().BeFalse();
            GetColor(fixture.GetTitleChrome(fixture.DisabledTitle).Background).A.Should().Be(0);
        }
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Top_title_pointer_hover_should_use_the_source_fill_border_and_window_text(string theme)
    {
        using MenuFixture fixture = new(theme);
        Rect allocation = fixture.Title.Bounds;
        fixture.Window.MouseMove(fixture.TitleCentre);
        fixture.Layout();

        fixture.Title.IsPointerOver.Should().BeTrue();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        Border chrome = fixture.TitleChrome;
        GetColor(chrome.Background).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush"));
        GetColor(chrome.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBorderBrush"));
        chrome.BorderThickness.Should().Be(new Thickness(1));
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);

        fixture.Window.MouseMove(new Point(300, 100));
        fixture.Layout();

        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        GetColor(chrome.Background).A.Should().Be(0);
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Open_top_title_should_retain_menu_chrome_and_window_text_after_pointer_moves_to_the_actual_popup(string theme)
    {
        using MenuFixture fixture = new(theme);
        Rect allocation = fixture.Title.Bounds;
        fixture.ClickTitle();
        fixture.Title.IsSubMenuOpen.Should().BeTrue();
        fixture.AssertOpenTitleChrome();
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);

        fixture.MovePointerToPopup(fixture.PopupItem);

        fixture.Title.IsPointerOver.Should().BeFalse();
        fixture.Title.IsSubMenuOpen.Should().BeTrue();
        fixture.PopupItem.IsPointerOver.Should().BeTrue();
        GetColor(fixture.PopupItem.Foreground).Should().Be(fixture.ResourceColor("GitExtensionsControlForegroundBrush"));
        fixture.AssertOpenTitleChrome();
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);

        fixture.Title.IsSubMenuOpen = false;
        fixture.Window.MouseMove(new Point(300, 100));
        fixture.Layout();
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.AssertTitleText();
        fixture.Title.Bounds.Should().Be(allocation);
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Rapid_second_top_title_click_should_close_the_popup_without_leaving_a_white_caption_or_open_border(string theme)
    {
        using MenuFixture fixture = new(theme);
        List<int> clickCounts = [];
        fixture.Title.AddHandler(InputElement.PointerPressedEvent,
            (_, e) => clickCounts.Add(e.ClickCount), RoutingStrategies.Tunnel, handledEventsToo: true);
        fixture.ClickTitle();
        fixture.Title.IsSubMenuOpen.Should().BeTrue();

        fixture.ClickTitle();

        clickCounts.Should().HaveCount(2, "both clicks must travel through the actual top-level pointer input route");
        clickCounts[1].Should().Be(2, "the second physical click is a double-click, not a fabricated pseudo-class");
        fixture.Title.IsSubMenuOpen.Should().BeFalse();
        fixture.Title.IsPointerOver.Should().BeTrue();
        fixture.AssertTitleText();
        GetColor(fixture.TitleChrome.Background).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush"));
        GetColor(fixture.TitleChrome.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBorderBrush"));
        fixture.TitleChrome.BorderThickness.Should().Be(new Thickness(1));
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Top_title_caption_allocation_and_rendered_ink_should_not_move_between_normal_hover_and_open(string theme)
    {
        using MenuFixture fixture = new(theme, solidText: true);
        Rect caption = fixture.TitleCaptionBounds;
        SKRectI ink = fixture.CaptureTitleInkBounds();
        fixture.Window.MouseMove(fixture.TitleCentre);
        fixture.Layout();

        fixture.Title.IsPointerOver.Should().BeTrue();
        fixture.TitleCaptionBounds.Should().Be(caption);
        fixture.CaptureTitleInkBounds().Should().Be(ink);
        fixture.ClickTitle();

        fixture.Title.IsSubMenuOpen.Should().BeTrue();
        fixture.TitleCaptionBounds.Should().Be(caption);
        fixture.CaptureTitleInkBounds().Should().Be(ink);
        fixture.MovePointerToPopup(fixture.PopupItem);

        fixture.TitleCaptionBounds.Should().Be(caption);
        fixture.CaptureTitleInkBounds().Should().Be(ink);
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Actual_popup_should_anchor_to_the_title_edge_and_erase_only_its_connected_border(string theme)
    {
        using MenuFixture fixture = new(theme);
        fixture.ClickTitle();
        Popup popup = fixture.Title.GetVisualDescendants().OfType<Popup>().Single();
        popup.PlacementTarget.Should().BeSameAs(fixture.Title);
        popup.VerticalOffset.Should().Be(-1, "ToolStripDropDownItem BelowRight overlaps one border pixel");
        NativeToolStripMenuPopupBorder border = fixture.PopupItem.GetVisualAncestors()
            .OfType<NativeToolStripMenuPopupBorder>().Single();
        border.ConnectedTitleWidth.Should().Be(fixture.Title.Bounds.Width);

        TopLevel popupRoot = TopLevel.GetTopLevel(fixture.PopupItem)
            ?? throw new AssertionException("The connected menu must render in its actual popup root.");

        // Headless popups may render in the owner's OverlayPopupHost rather than
        // a separate TopLevel. Inspect the actual border origin in that same frame.
        Point origin = border.TranslatePoint(default, popupRoot)
            ?? throw new AssertionException("The connected border must have an actual frame coordinate.");
        int x = (int)origin.X;
        int y = (int)origin.Y;
        using SKBitmap pixels = fixture.Capture(popupRoot);
        SKColor background = ToSkColor(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        SKColor outline = ToSkColor(fixture.ResourceColor("GitExtensionsMenuRenderedBorderBrush"));
        pixels.GetPixel(x, y).Should().Be(outline);
        pixels.GetPixel(x + 1, y).Should().Be(background);
        pixels.GetPixel(x + (int)fixture.Title.Bounds.Width - 2, y).Should().Be(background);
        pixels.GetPixel(x + (int)fixture.Title.Bounds.Width, y).Should().Be(outline);
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Context_popup_hover_should_use_Professional_native_selection_without_moving_the_caption(string theme)
    {
        using MenuFixture fixture = new(theme);
        MenuItem command = new() { Header = "_Context command", InputGesture = new KeyGesture(Key.F12) };
        SourceControls.ContextMenuStrip menu = new() { Items = { command } };
        menu.Classes.Add("gitextensions-toolstrip-context-menu");
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        ContentPresenter caption = command.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_HeaderPresenter");
        Rect allocation = caption.Bounds;
        TextBlock shortcut = command.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Name == "PART_InputGestureText");
        GetColor(caption.Foreground).Should().Be(fixture.ResourceColor("GitExtensionsWindowTextBrush"));
        GetColor(shortcut.Foreground).Should().Be(fixture.ResourceColor("GitExtensionsWindowTextBrush"));
        fixture.MovePointerToPopup(command);

        command.IsPointerOver.Should().BeTrue();
        Border selection = command.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_NativeSelectionBorder");
        selection.IsVisible.Should().BeTrue();
        selection.Margin.Should().Be(new Thickness(2, 0, 1, 0));
        GetColor(selection.Background).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush"));
        GetColor(selection.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBorderBrush"));
        Color selectedText = fixture.ResourceColor("GitExtensionsControlForegroundBrush");
        GetColor(caption.Foreground).Should().Be(selectedText);
        GetColor(shortcut.Foreground).Should().Be(selectedText);
        caption.Bounds.Should().Be(allocation);
        Color background = fixture.ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush");
        GetColor(selection.BorderBrush).Should().Be(theme == "dark" ? Color.Parse("#2864B4") : Color.Parse("#0078D7"));
        background.Should().Be(theme == "dark" ? Color.Parse("#2F4159") : Color.Parse("#B3D7F3"),
            "ProfessionalColorTable blends the menu highlight into the native window color");
        menu.Close();
    }

    [AvaloniaTest]
    [TestCase(1.0, 25)]
    [TestCase(1.25, 29)]
    [TestCase(1.5, 33)]
    public void Context_popup_should_measure_hidden_shortcuts_and_reserve_one_scaled_image(double scale, int gutter)
    {
        using MenuFixture fixture = new("light");
        MenuItem command = new() { Header = "_Copy", Icon = new Image { Width = 16, Height = 16 } };
        Separator separator = new();
        MenuItem hidden = new()
        {
            Header = "_Increase the number of lines of context",
            InputGesture = new KeyGesture(Key.Add, KeyModifiers.Control),
            IsVisible = false,
        };
        SourceControls.ContextMenuStrip menu = new() { Items = { command, separator, hidden, new MenuItem { Header = "Select all" } } };
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        double width = command.Bounds.Width;
        width.Should().BeGreaterThan(200);
        WinFormsToolStripMenuSizer.ApplyContextMenu(menu, scale);
        fixture.Layout();
        NativeToolStripDropDownLayout.Group metrics = new(menu, [.. menu.Items.OfType<Control>()], null, null, scale);
        metrics.ImageMarginWidth.Should().Be(gutter);
        Border check = command.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeCheckBackground");
        check.Width.Should().BeApproximately((metrics.ImageRectangle.Width + 4) / scale, 0.01);
        check.Height.Should().BeApproximately((metrics.ImageRectangle.Height + 4 - (2 * (Math.Round(scale) - 1))) / scale, 0.01);
        check.BorderThickness.Left.Should().BeApproximately(1 / scale, 0.01);
        command.MinWidth.Should().BeApproximately(metrics.ItemSize.Width, 0.01);
        command.Height.Should().BeApproximately(metrics.ItemSize.Height, 0.01);
        separator.Height.Should().BeApproximately(6 / scale, 0.01);
        NativeMenuSeparatorChrome line = separator.GetVisualDescendants().OfType<NativeMenuSeparatorChrome>().Single();
        line.Margin.Left.Should().BeApproximately((gutter + 8) / scale, 0.01);
        line.Margin.Right.Should().BeApproximately(1 / scale, 0.01);
        Border margin = command.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_LayoutRoot");
        margin.Width.Should().BeApproximately(gutter / scale, 0.01);
        menu.Classes.Contains("gitextensions-context-single-gradient").Should().Be(gutter <= 2 * Math.Round(12 * scale));
        menu.Close();

        hidden.Header = "Edit";
        hidden.InputGesture = null;
        menu.Open(fixture.Window);
        fixture.Layout();
        command.Bounds.Width.Should().BeLessThan(width);
        menu.Close();
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Context_popup_should_reserve_only_the_native_tab_overhang_with_a_bundled_font(double scale)
    {
        using MenuFixture fixture = new("light");
        MenuItem item = new() { Header = "Provide auto completion" };
        SourceControls.ContextMenuStrip menu = new() { ItemsSource = new[] { item } };
        menu.FontFamily = AvaloniaFontSettings.UiFamily;
        menu.FontSize = AvaloniaFontSettings.DefaultUiFontSize;
        NativeToolStripDropDownLayout.Group group = new(menu, [item], null, null, scale);
        TextBlock font = new() { FontFamily = menu.FontFamily, FontSize = menu.FontSize * scale };
        Thickness padding = WinFormsTextMeasurer.GetTextRendererPadding(font);
        Size text = WinFormsTextMeasurer.MeasureSize(font.FontFamily, font.FontStyle, font.FontWeight, font.FontSize,
            (string)item.Header!, useTextRendererPadding: true);
        double expected = 25 + 8 + Math.Ceiling(text.Width) + padding.Left + padding.Right + 9 + 10 + 8;
        group.ItemWidth.Should().Be((int)expected);

        item.FontSize = 18;
        NativeToolStripDropDownLayout.Group enlarged = new(menu, [item], null, null, scale);
        enlarged.ItemWidth.Should().BeGreaterThan(group.ItemWidth);
    }

    [AvaloniaTest]
    public void Context_popup_should_fit_scaled_icons_even_with_a_small_font()
    {
        using MenuFixture fixture = new("light");
        MenuItem command = new() { Header = "Edit", FontSize = 8, Icon = new Image { Width = 16, Height = 16 } };
        SourceControls.ContextMenuStrip menu = new() { Items = { command } };
        NativeToolStripDropDownLayout.Group metrics = new(menu, [command], null, null, 1.5);
        metrics.ImageRectangle.Height.Should().Be(24);
        metrics.ItemHeight.Should().BeGreaterThanOrEqualTo(24 + 4 + 4);
    }

    [AvaloniaTest]
    public void Context_popup_should_draw_a_tick_for_the_active_sort_mode()
    {
        using MenuFixture fixture = new("light");
        MenuItem choice = new() { Header = "File path", ToggleType = MenuItemToggleType.Radio, IsChecked = true };
        MenuItem sort = new() { Header = "Sort", Items = { choice } };
        SourceControls.ContextMenuStrip menu = new() { Items = { sort } };
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        sort.IsSubMenuOpen = true;
        fixture.Layout();
        PathIcon check = choice.GetVisualDescendants().OfType<PathIcon>().Single(icon => icon.Name == "PART_NativeMenuCheck");
        check.IsEffectivelyVisible.Should().BeTrue();
        choice.IsChecked = false;
        fixture.Layout();
        choice.GetVisualDescendants().OfType<PathIcon>()
            .Should().NotContain(icon => icon.Name == "PART_NativeMenuCheck" && icon.IsEffectivelyVisible);
        menu.Close();
    }

    [AvaloniaTest]
    public void Context_popup_should_keep_the_empty_icon_column_in_plain_submenus()
    {
        using MenuFixture fixture = new("light");
        MenuItem shortRow = new() { Header = "First" };
        MenuItem longRow = new() { Header = "Second selected revision", InputGesture = new KeyGesture(Key.S, KeyModifiers.Control) };
        MenuItem parent = new() { Header = "Reset to", Items = { shortRow, longRow } };
        SourceControls.ContextMenuStrip menu = new() { Items = { parent } };
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        parent.IsSubMenuOpen = true;
        fixture.Layout();

        shortRow.Width.Should().BeGreaterThan(0);
        shortRow.Width.Should().Be(longRow.Width);
        foreach (MenuItem row in new[] { shortRow, longRow })
        {
            Border image = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeImageMargin");
            image.IsVisible.Should().BeTrue();
            ContentPresenter caption = row.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_HeaderPresenter");
            caption.TranslatePoint(default, row)!.Value.X.Should().Be(25 + 8 + WinFormsTextMeasurer.GetTextRendererPadding(menu).Left);
            Border margin = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_LayoutRoot");
            margin.Bounds.Width.Should().Be(25);
            margin.Background.Should().BeAssignableTo<ILinearGradientBrush>();
        }

        menu.Close();
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void Context_popup_should_continue_the_Professional_image_margin_through_separators(string theme)
    {
        using MenuFixture fixture = new(theme);
        MenuItem command = new() { Header = "Copy" };
        Separator separator = new();
        SourceControls.ContextMenuStrip menu = new()
        {
            Classes = { "gitextensions-toolstrip-context-menu" },
            Items = { command, separator, new MenuItem { Header = "Select all" } },
        };
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();

        Border row = MarginPart(command);
        Border gap = MarginPart(separator);
        Color begin = Color.Parse(theme == "dark" ? "#2E2E2E" : "#FCFCFC");
        Color middle = Color.Parse(theme == "dark" ? "#292929" : "#F8F8F8");
        Color end = Color.Parse(theme == "dark" ? "#202020" : "#F0F0F0");
        ((ILinearGradientBrush)row.Background!).GradientStops.Select(stop => stop.Color).Should().Equal(begin, middle, end);
        gap.Background.Should().BeSameAs(row.Background);
        gap.TranslatePoint(default, row)!.Value.X.Should().Be(0);
        gap.Bounds.Width.Should().Be(row.Bounds.Width);

        menu.Classes.Set("gitextensions-context-single-gradient", true);
        fixture.Layout();
        ((ILinearGradientBrush)row.Background!).GradientStops.Select(stop => stop.Color).Should().Equal(begin, end);
        gap.Background.Should().BeSameAs(row.Background);
        menu.Close();

        static Border MarginPart(Control control) => control.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_LayoutRoot" && ReferenceEquals(part.TemplatedParent, control));
    }

    [AvaloniaTest]
    [TestCase("light", false, 24)]
    [TestCase("dark", false, 24)]
    [TestCase("custom", true, 46)]
    public void Main_menu_should_continue_the_image_margin_through_separators_and_under_selection(string theme, bool separateCheck, int width)
    {
        using MenuFixture fixture = new(theme);
        fixture.Title.ShowCheckMargin = separateCheck;
        Separator separator = new();
        fixture.Title.Items.Add(separator);
        fixture.Title.Items.Add(new MenuItem { Header = "More commands" });
        fixture.ClickTitle();

        Border row = MarginPart(fixture.PopupItem);
        Border gap = MarginPart(separator);
        row.Bounds.Width.Should().Be(width);
        row.Background.Should().BeAssignableTo<ILinearGradientBrush>();
        gap.Background.Should().BeSameAs(row.Background);
        gap.Bounds.Width.Should().Be(width);
        gap.TranslatePoint(default, row)!.Value.X.Should().Be(0);

        TopLevel popup = TopLevel.GetTopLevel(row)!;
        Point origin = row.TranslatePoint(default, popup)!.Value;
        Point gapOrigin = gap.TranslatePoint(default, popup)!.Value;
        using SKBitmap pixels = fixture.Capture(popup);
        SKColor face = ToSkColor(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        int x = (int)origin.X;
        int y = (int)origin.Y + 2;
        SKColor first = pixels.GetPixel(x + 1, y);
        SKColor last = pixels.GetPixel(x + width - 2, y);
        first.Red.Should().BeGreaterThan(last.Red);
        pixels.GetPixel(x + width, y).Should().Be(face);
        pixels.GetPixel(x + width - 2, (int)gapOrigin.Y + (int)(gap.Bounds.Height / 2)).Should().Be(last);

        Rect bounds = fixture.PopupItem.Bounds;
        fixture.MovePointerToPopup(fixture.PopupItem);
        fixture.PopupItem.Bounds.Should().Be(bounds);
        row.Background.Should().BeSameAs(gap.Background);
        Border selection = fixture.PopupItem.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeSelectionBorder");
        selection.IsVisible.Should().BeTrue();
        GetColor(selection.Background).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush"));

        static Border MarginPart(Control control) => control.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_LayoutRoot" && ReferenceEquals(part.TemplatedParent, control));
    }

    [AvaloniaTest]
    [TestCase("title")]
    [TestCase("context")]
    [TestCase("nested")]
    public void Disabled_popup_row_should_paint_only_the_native_outline_and_ignore_clicks(string host)
    {
        using MenuFixture fixture = new("light");
        MenuItem disabled = new() { Header = "Branches", IsEnabled = false, FontStyle = FontStyle.Italic };
        int clicks = 0;
        disabled.Click += (_, _) => clicks++;
        SourceControls.ContextMenuStrip context = new();
        if (host == "context")
        {
            context.Classes.Add("gitextensions-toolstrip-context-menu");
            context.Items.Add(disabled);
            fixture.Window.ContextMenu = context;
            context.Open(fixture.Window);
        }
        else
        {
            if (host == "nested")
            {
                fixture.PopupItem.Items.Add(disabled);
            }
            else
            {
                fixture.Title.Items.Insert(0, disabled);
            }

            fixture.ClickTitle();
            if (host == "nested")
            {
                fixture.PopupItem.IsSubMenuOpen = true;
            }
        }

        fixture.Layout();
        fixture.MovePointerToPopup(disabled);
        disabled.IsPointerOver.Should().BeFalse();
        disabled.IsSelected.Should().BeTrue();
        disabled.IsEffectivelyEnabled.Should().BeFalse();
        Border border = disabled.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeSelectionBorder");
        border.IsVisible.Should().BeTrue();
        border.Margin.Should().Be(new Thickness(2, 0, 1, 0));
        GetColor(border.Background).A.Should().Be(0);
        GetColor(border.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsNativeMenuSelectedBorderBrush"));

        TopLevel popup = TopLevel.GetTopLevel(disabled)!;
        Point origin = border.TranslatePoint(default, popup)!.Value;
        using SKBitmap pixels = fixture.Capture(popup);
        int y = (int)(origin.Y + (border.Bounds.Height / 2));
        pixels.GetPixel((int)origin.X, y).Should().Be(ToSkColor(GetColor(border.BorderBrush)));
        SKColor face = ToSkColor(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        pixels.GetPixel((int)origin.X + 4, y).Should().Be(new SKColor(250, 250, 250));
        pixels.GetPixel((int)origin.X + 26, y).Should().Be(face);

        Point point = disabled.TranslatePoint(new Rect(disabled.Bounds.Size).Center, popup)!.Value;
        popup.MouseDown(point, MouseButton.Left);
        popup.MouseUp(point, MouseButton.Left);
        fixture.Layout();
        clicks.Should().Be(0);
        disabled.IsEnabled.Should().BeFalse();
        if (host == "context")
        {
            context.Close();
        }
    }

    [AvaloniaTest]
    public void Context_menu_should_move_one_outline_between_keyboard_and_pointer_without_reentering_the_row()
    {
        using MenuFixture fixture = new("dark");
        MenuItem disabled = new() { Header = "Show in folder", IsEnabled = false };
        MenuItem filter = new() { Header = "Filter file in grid" };
        MenuItem history = new() { Header = "File history" };
        SourceControls.ContextMenuStrip menu = new() { Items = { disabled, new Separator(), filter, history } };
        List<MenuItem> clicks = [];
        filter.Click += (_, _) => clicks.Add(filter);
        history.Click += (_, _) => clicks.Add(history);
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        TopLevel popup = TopLevel.GetTopLevel(filter)!;

        Move(disabled);
        AssertSelection(disabled);
        popup.PressKey(Key.Down, PhysicalKey.ArrowDown);
        AssertSelection(filter);
        Move(disabled, 8);
        AssertSelection(filter);

        Move(filter);
        AssertSelection(filter);
        popup.PressKey(Key.Down, PhysicalKey.ArrowDown);
        AssertSelection(history);
        filter.IsPointerOver.Should().BeTrue();
        Move(filter);
        AssertSelection(history);
        Move(filter, 8);
        AssertSelection(filter);

        Move(disabled);
        AssertSelection(disabled);
        Move(history);
        AssertSelection(history);
        popup.PressKey(Key.Up, PhysicalKey.ArrowUp);
        AssertSelection(filter);
        history.IsPointerOver.Should().BeTrue();
        Move(history, 8);
        AssertSelection(history);
        clicks.Should().BeEmpty();
        popup.PressKey(Key.Enter, PhysicalKey.Enter);
        clicks.Should().ContainSingle().Which.Should().BeSameAs(history);
        menu.IsOpen.Should().BeFalse();

        void Move(MenuItem item, double offset = 0)
        {
            Point point = item.TranslatePoint(new Rect(item.Bounds.Size).Center, popup)!.Value;
            popup.MouseMove(new Point(point.X + offset, point.Y));
        }

        void AssertSelection(MenuItem expected)
        {
            fixture.Layout();
            menu.SelectedItem.Should().BeSameAs(expected);
            foreach (MenuItem item in menu.Items.OfType<MenuItem>())
            {
                bool selected = ReferenceEquals(item, expected);
                item.IsSelected.Should().Be(selected);
                Border border = item.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeSelectionBorder");
                border.IsVisible.Should().Be(selected, "the dropdown has only one active row");
            }
        }
    }

    [AvaloniaTest]
    public void Lateral_motion_on_another_row_should_leave_the_expanded_submenu_in_charge()
    {
        using MenuFixture fixture = new("light");
        MenuItem owner = new() { Header = "Options", Items = { new MenuItem { Header = "Child" } } };
        MenuItem command = new() { Header = "History" };
        SourceControls.ContextMenuStrip menu = new() { Items = { owner, command } };
        fixture.Window.ContextMenu = menu;
        menu.Open(fixture.Window);
        fixture.Layout();
        fixture.MovePointerToPopup(command);
        TopLevel popup = TopLevel.GetTopLevel(command)!;
        popup.PressKey(Key.Up, PhysicalKey.ArrowUp);
        owner.IsSubMenuOpen = true;
        fixture.Layout();
        owner.Focus(NavigationMethod.Pointer).Should().BeTrue();

        Point point = command.TranslatePoint(new Rect(command.Bounds.Size).Center, popup)!.Value;
        popup.MouseMove(new Point(point.X + 8, point.Y));
        fixture.Layout();
        command.IsPointerOver.Should().BeTrue();
        command.IsSelected.Should().BeFalse();
        owner.IsSelected.Should().BeTrue();
        owner.IsSubMenuOpen.Should().BeTrue();
        menu.Close();
    }

    [AvaloniaTest]
    public void Disabled_popup_tracking_should_follow_dynamic_rows_and_preserve_keyboard_selection()
    {
        using MenuFixture fixture = new("dark");
        fixture.ClickTitle();
        MenuItem loading = new() { Header = "Loading...", IsEnabled = false };
        fixture.Title.Items.Add(loading);
        fixture.Layout();
        fixture.MovePointerToPopup(loading);
        loading.IsSelected.Should().BeTrue();

        fixture.Title.Items.Remove(loading);
        fixture.Layout();
        loading.IsSelected.Should().BeFalse();
        fixture.Title.Items.Insert(0, loading);
        fixture.Layout();
        fixture.MovePointerToPopup(loading);
        loading.IsSelected.Should().BeTrue();
        fixture.MovePointerToPopup(fixture.PopupItem);
        fixture.PopupItem.IsSelected.Should().BeTrue();
        loading.IsSelected.Should().BeFalse();

        fixture.MovePointerToPopup(loading);
        loading.IsSelected.Should().BeTrue();
        fixture.Title.SelectedItem = fixture.PopupItem;
        fixture.PopupItem.Focus(NavigationMethod.Directional).Should().BeTrue();
        fixture.Window.MouseMove(new Point(300, 100));
        fixture.Layout();
        fixture.Title.SelectedItem.Should().BeSameAs(fixture.PopupItem);
        loading.IsSelected.Should().BeFalse();

        fixture.MovePointerToPopup(loading);
        loading.IsSelected.Should().BeTrue();
        fixture.Title.IsSubMenuOpen = false;
        fixture.Layout();
        loading.IsSelected.Should().BeFalse();
        fixture.Title.IsSubMenuOpen = true;
        fixture.Layout();
        fixture.MovePointerToPopup(loading);
        loading.IsSelected.Should().BeTrue();
        loading.IsEnabled = true;
        fixture.Layout();
        fixture.MovePointerToPopup(fixture.PopupItem);
        loading.IsSelected.Should().BeFalse();
        fixture.PopupItem.IsSelected.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase("light")]
    [TestCase("dark")]
    [TestCase("custom")]
    public void System_split_dropdown_should_keep_menu_owner_paint_when_pointer_leaves_for_the_popup(string theme)
    {
        using MenuFixture fixture = new(theme);
        NativeToolStripSplitButton button = fixture.Split;
        button.UseSystemVisualStyle = true;
        fixture.Layout();
        Rect allocation = button.Bounds;
        Point point = button.TranslatePoint(button.DropDownButtonBounds.Center, fixture.Window)
            ?? throw new AssertionException("The split button must have an actual owner input coordinate.");
        fixture.Window.MouseMove(point);
        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        fixture.Layout();

        fixture.SplitFlyout.IsOpen.Should().BeTrue();
        button.DropDownButtonPressed.Should().BeTrue();
        button.ButtonPressed.Should().BeFalse();
        fixture.MovePointerToPopup(fixture.SplitPopupItem);

        button.IsPointerOver.Should().BeFalse();
        fixture.SplitPopupItem.IsPointerOver.Should().BeTrue();
        button.DropDownButtonPressed.Should().BeTrue();
        button.ButtonSelected.Should().BeTrue();
        button.ButtonPressed.Should().BeFalse();
        GetColor(button.Background).Should().Be(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        GetColor(button.BorderBrush).Should().Be(fixture.ResourceColor("GitExtensionsMenuRenderedBorderBrush"));
        Button primary = button.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_PrimaryButton");
        Button secondary = button.GetVisualDescendants().OfType<Button>().Single(part => part.Name == "PART_SecondaryButton");
        ContentPresenter primaryChrome = primary.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_ContentPresenter");
        ContentPresenter secondaryChrome = secondary.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_ContentPresenter");
        GetColor(primaryChrome.Background).Should().Be(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        GetColor(secondaryChrome.Background).Should().Be(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        button.Bounds.Should().Be(allocation);
        Point origin = button.TranslatePoint(default, fixture.Window)
            ?? throw new AssertionException("The open split button must remain in its original visual owner.");
        using SKBitmap pixels = fixture.CaptureOwner();
        SKColor fill = ToSkColor(fixture.ResourceColor("GitExtensionsMenuRenderedBackgroundBrush"));
        pixels.GetPixel((int)origin.X + 2, (int)origin.Y + 1).Should().Be(fill);
        pixels.GetPixel((int)origin.X + (int)button.Bounds.Width - 2, (int)origin.Y + 1).Should().Be(fill);

        fixture.SplitFlyout.Hide();
        fixture.Layout();
        button.DropDownButtonPressed.Should().BeFalse();
        button.ButtonPressed.Should().BeFalse();
        button.Bounds.Should().Be(allocation);
    }

    [AvaloniaTest]
    public void Professional_split_open_painter_should_remain_independent_of_the_new_system_owner_chrome()
    {
        using MenuFixture fixture = new("custom");
        NativeToolStripSplitButton button = fixture.Split;
        button.UseSystemVisualStyle = false;
        button.ProfessionalOpenBrush = Brushes.Green;
        button.ProfessionalOpenBorderBrush = Brushes.Yellow;
        Point point = button.TranslatePoint(button.DropDownButtonBounds.Center, fixture.Window)
            ?? throw new AssertionException("The professional split button must have an actual input coordinate.");
        fixture.Window.MouseMove(point);
        fixture.Window.MouseDown(point, MouseButton.Left);
        fixture.Window.MouseUp(point, MouseButton.Left);
        fixture.Layout();
        fixture.MovePointerToPopup(fixture.SplitPopupItem);

        fixture.SplitFlyout.IsOpen.Should().BeTrue();
        button.DropDownButtonPressed.Should().BeTrue();
        button.IsPointerOver.Should().BeFalse();
        Point origin = button.TranslatePoint(default, fixture.Window)
            ?? throw new AssertionException("The open professional button must retain its original visual owner.");
        using SKBitmap pixels = fixture.CaptureOwner();
        pixels.GetPixel((int)origin.X + 2, (int)origin.Y + 1).Should().Be(SKColors.Green);
        pixels.GetPixel((int)origin.X + (int)button.Bounds.Width - 2, (int)origin.Y + 1).Should().Be(SKColors.Green);
        pixels.GetPixel((int)origin.X + 5, (int)origin.Y).Should().Be(SKColors.Yellow);
    }

    [AvaloniaTest]
    public async Task Branch_popup_should_fit_complete_literal_branch_captions_without_reserving_an_empty_shortcut_column()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        JoinableTaskContext? previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        using JoinableTaskContext context = new(Thread.CurrentThread, SynchronizationContext.Current);
        ThreadHelper.JoinableTaskContext = context;
        try
        {
            using MenuFixture palette = new("light");
            using ServiceContainer services = new();
            GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
            System.IO.Abstractions.FileSystem fileSystem = new();
            GitDirectoryResolver resolver = new(fileSystem);
            RepositoryDescriptionProvider descriptions = new(resolver);
            services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
            services.AddService<IGitDirectoryResolver>(resolver);
            services.AddService<IRepositoryDescriptionProvider>(descriptions);
            services.AddService<IAppTitleGenerator>(new AppTitleGenerator(descriptions));
            services.AddService<ILinkFactory>(new LinkFactory());
            GitCommands.ServiceContainerRegistry.RegisterServices(services);
            GitUI.ServiceContainerRegistry.RegisterServices(services);
            using GitModuleTestHelper repository = new(nameof(MainWindowMenuChromeTests));
            GitModule module = repository.Module;
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "--allow-empty", "-m", "branch-popup" }).Should().BeTrue();
            string[] names =
            [
                "backup/Avalonia_Port-pre-upstream-rebase-20260816",
                "backup/Avalonia_Port-pre-upstream-rebase-20260830",
                "backup/master-pre-Avalonia-merge-20261004",
            ];
            foreach (string name in names)
            {
                module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { name }).Should().BeTrue();
            }

            using FormBrowse form = new(new GitUICommands(services, module), new BrowseArguments()) { Width = 1280, Height = 800 };
            try
            {
                form.Show();
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                await form.JoinLoadOperationsForTestAsync(deadline.Token);
                IconSplitButton selector = form.FindControl<IconSplitButton>("branchSelect")
                    ?? throw new AssertionException("FormBrowse must expose its actual source branch selector.");
                selector.ShowDropDown();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                MenuFlyout flyout = (MenuFlyout)selector.Flyout!;
                flyout.IsOpen.Should().BeTrue();
                MenuItem checkout = flyout.Items.OfType<MenuItem>().First();
                checkout.InputGesture.Should().NotBeNull();
                ContentPresenter checkoutCaption = checkout.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(part => part.Name == "PART_HeaderPresenter");
                Grid.GetColumnSpan(checkoutCaption).Should().Be(1);
                checkout.GetVisualDescendants().OfType<TextBlock>()
                    .Single(part => part.Name == "PART_InputGestureText").Text.Should().NotBeNullOrWhiteSpace();

                foreach (string name in names)
                {
                    string header = name.Replace("_", "__", StringComparison.Ordinal);
                    MenuItem branch = flyout.Items.OfType<MenuItem>().Single(item => item.Header as string == header);
                    TopLevel.GetTopLevel(branch).Should().NotBeNull("the caption must belong to the actual opened popup");
                    branch.InputGesture.Should().BeNull();
                    branch.Width.Should().Be(checkout.Width, "source rows retain one measured popup width");
                    ContentPresenter caption = branch.GetVisualDescendants().OfType<ContentPresenter>()
                        .Single(part => part.Name == "PART_HeaderPresenter");
                    Grid.GetColumnSpan(caption).Should().Be(2,
                        "source branch text uses the empty shortcut column instead of clipping before it");
                    AccessText text = branch.GetVisualDescendants().OfType<AccessText>().Single();
                    text.Text.Should().Be(header);
                    text.Measure(Size.Infinity);
                    string renderedCaption = string.Concat(text.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                        .OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
                    renderedCaption.Should().Be(name, "the source branch caption must retain its literal underscores");
                    caption.Bounds.Width.Should().BeGreaterThanOrEqualTo(text.DesiredSize.Width,
                        "the full source branch caption {0} must fit its rendered popup allocation", name);
                    branch.GetVisualDescendants().OfType<TextBlock>()
                        .Single(part => part.Name == "PART_InputGestureText").Text.Should().BeNullOrEmpty();
                }
            }
            finally
            {
                form.Close();
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                await form.JoinLoadOperationsForTestAsync(deadline.Token);
                repository.Dispose();
                TestDirectory.Delete(repository.TemporaryPath);
            }
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = previousContext!;
        }
    }

    [AvaloniaTest]
    public void Popup_caption_should_fit_when_another_row_has_a_longer_shortcut()
    {
        using MenuFixture fixture = new("light");
        fixture.PopupItem.Header = "Git _command log";
        fixture.PopupItem.InputGesture = new KeyGesture(Key.F12);
        fixture.Title.Items.Add(new SourceControls.ToolStripMenuItem
        {
            Header = "Git _bash",
            InputGesture = new KeyGesture(Key.B, KeyModifiers.Control | KeyModifiers.Shift),
        });

        fixture.ClickTitle();

        ContentPresenter caption = fixture.PopupItem.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_HeaderPresenter");
        AccessText text = caption.GetVisualDescendants().OfType<AccessText>().Single();
        text.Measure(Size.Infinity);
        caption.Bounds.Width.Should().BeGreaterThanOrEqualTo(text.DesiredSize.Width);
    }

    private static IEnumerable<TestCaseData> TitlePaddingCases()
    {
        foreach (string theme in new[] { "light", "dark", "custom" })
        {
            foreach (string region in new[] { "left", "right", "top", "bottom", "text" })
            {
                yield return new TestCaseData(theme, region);
            }
        }
    }

    private static Color GetColor(IBrush? brush)
        => brush is ISolidColorBrush solid
            ? solid.Color
            : throw new AssertionException("The native menu chrome must resolve to an actual solid-color brush.");

    private static SKColor ToSkColor(Color color) => new(color.R, color.G, color.B, color.A);

    private sealed class MenuFixture : IDisposable
    {
        private readonly Application _application;
        private readonly ThemeSettings _originalSettings;
        private readonly Dictionary<ThemeVariant, IThemeVariantProvider?> _originalResources = [];

        public MenuFixture(string themeName, bool includeSiblingTitles = false, bool solidText = false)
        {
            _application = Application.Current
                ?? throw new AssertionException("The actual Avalonia test application must be initialized.");
            _originalSettings = ThemeModule.Settings;
            foreach (ThemeVariant variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                _application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? original);
                _originalResources.Add(variant, original);
                _application.Resources.ThemeDictionaries[variant] = new ResourceDictionary();
            }

            bool dark = themeName == "dark";
            Dictionary<AppColor, DrawingColor> appColors = new()
            {
                [AppColor.PanelBackground] = dark ? DrawingColor.FromArgb(32, 32, 32) : DrawingColor.White,
            };
            Dictionary<KnownColor, DrawingColor> systemColors = [];
            if (themeName == "custom")
            {
                appColors[AppColor.PanelBackground] = DrawingColor.FromArgb(246, 242, 222);
                systemColors[KnownColor.Window] = DrawingColor.FromArgb(246, 242, 222);
                systemColors[KnownColor.WindowText] = DrawingColor.FromArgb(39, 55, 24);
                systemColors[KnownColor.Highlight] = DrawingColor.FromArgb(34, 104, 55);
                systemColors[KnownColor.HighlightText] = DrawingColor.White;
            }

            Theme theme = new(appColors, systemColors, new ThemeId($"main-window-menu-{themeName}"));
            AvaloniaThemeResources.Apply(_application,
                new ThemeSettings(theme, Theme.Default, ThemeVariations.None, useSystemVisualStyle: true));
            PopupItem = new SourceControls.ToolStripMenuItem { Header = includeSiblingTitles ? "_Child" : "_Child command" };
            Title = new SourceControls.ToolStripMenuItem { Header = "_Commands", Items = { PopupItem } };
            SourceControls.MenuStripEx menu = new() { Items = { Title }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
            SiblingTitle = new SourceControls.ToolStripMenuItem
            {
                Header = "_Repository",
                Items = { new SourceControls.ToolStripMenuItem { Header = "_Sibling command" } },
            };
            DisabledTitle = new SourceControls.ToolStripMenuItem
            {
                Header = "_Disabled",
                IsEnabled = false,
                Items = { new SourceControls.ToolStripMenuItem { Header = "_Disabled command" } },
            };
            if (includeSiblingTitles)
            {
                menu.Items.Add(SiblingTitle);
                menu.Items.Add(DisabledTitle);
            }

            SplitPopupItem = new MenuItem { Header = "_Branch command" };
            SplitFlyout = new MenuFlyout { Items = { SplitPopupItem } };
            Split = new NativeToolStripSplitButton
            {
                UseNativeToolStripLayout = true,
                UseSystemVisualStyle = true,
                Width = 60,
                Height = 22,
                MinHeight = 0,
                Margin = default,
                Content = "Branch",
                Flyout = SplitFlyout,
            };
            Split.Classes.Add("gitextensions-toolbar-button");
            Canvas.SetTop(Split, 40);
            Window = new Window
            {
                Width = 500,
                Height = 200,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                Content = new Canvas { Background = Brushes.White, Children = { menu, Split } },
            };
            if (solidText)
            {
                // At 8.5 pt antialiasing can blend every stroke with the background. Set the mode
                // before the first frame so exact foreground pixels can be compared in every state.
                TextOptions.SetTextRenderingMode(Title, TextRenderingMode.Alias);
            }

            menu.Width = Window.Width;
            Window.Show();
            Layout();
        }

        public Window Window { get; }

        public SourceControls.ToolStripMenuItem Title { get; }

        public SourceControls.ToolStripMenuItem PopupItem { get; }

        public SourceControls.ToolStripMenuItem SiblingTitle { get; }

        public SourceControls.ToolStripMenuItem DisabledTitle { get; }

        public NativeToolStripSplitButton Split { get; }

        public MenuFlyout SplitFlyout { get; }

        public MenuItem SplitPopupItem { get; }

        public Point TitleCentre => Title.TranslatePoint(new Rect(Title.Bounds.Size).Center, Window)
            ?? throw new AssertionException("The main menu title must have an actual window input coordinate.");

        public Border TitleChrome => Title.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "PART_LayoutRoot");

        public Rect TitleCaptionBounds
        {
            get
            {
                ContentPresenter presenter = Title.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(part => part.Name == "PART_HeaderPresenter");
                Point point = presenter.TranslatePoint(default, Window)
                    ?? throw new AssertionException("The caption must retain its actual owner coordinate.");
                return new Rect(point, presenter.Bounds.Size);
            }
        }

        public Color ResourceColor(string key)
            => Window.TryFindResource(key, Window.ActualThemeVariant, out object? resource)
                ? GetColor(resource as IBrush)
                : throw new AssertionException($"The actual runtime palette must expose {key}.");

        public Point TitleInputPoint(MenuItem item, string region)
        {
            const double edgeInset = 0.5;
            Point origin = item.TranslatePoint(default, Window)
                ?? throw new AssertionException("The padded title must have an actual window input coordinate.");
            ContentPresenter caption = item.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(part => part.Name == "PART_HeaderPresenter");
            Point captionOrigin = caption.TranslatePoint(default, Window)
                ?? throw new AssertionException("The actual caption must belong to the title input owner.");
            Rect captionBounds = new(captionOrigin, caption.Bounds.Size);
            Point point = region switch
            {
                "left" => origin + new Point(edgeInset, item.Bounds.Height / 2),
                "right" => origin + new Point(item.Bounds.Width - edgeInset, item.Bounds.Height / 2),
                "top" => origin + new Point(item.Bounds.Width / 2, edgeInset),
                "bottom" => origin + new Point(item.Bounds.Width / 2, item.Bounds.Height - edgeInset),
                "text" => captionBounds.Center,
                _ => throw new AssertionException($"Unknown title input region {region}."),
            };
            new Rect(origin, item.Bounds.Size).Contains(point).Should().BeTrue("the pointer must remain inside the actual title allocation");
            captionBounds.Contains(point).Should().Be(region == "text", "the padding probes must not accidentally target the caption");
            return point;
        }

        public void AssertTitleHit(MenuItem item, Point point)
        {
            Visual? hit = Window.InputHitTest(point) as Visual;
            MenuItem? owner = hit?.GetSelfAndVisualAncestors().OfType<MenuItem>().FirstOrDefault();
            owner.Should().BeSameAs(item, "the actual input hit at {0} must belong to the complete padded menu title, not {1}", point, hit?.GetType().Name);
        }

        public Border GetTitleChrome(MenuItem item) => item.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "PART_LayoutRoot");

        public Rect PopupBounds(MenuItem item)
        {
            MenuItem command = item.Items.OfType<MenuItem>().Single();
            NativeToolStripMenuPopupBorder border = command.GetVisualAncestors().OfType<NativeToolStripMenuPopupBorder>().Single();
            Point origin = Window.PointToClient(border.PointToScreen(default));
            return new Rect(origin, border.Bounds.Size);
        }

        public void AssertHoveredTitleChrome(MenuItem item)
        {
            Border chrome = GetTitleChrome(item);
            GetColor(chrome.Background).Should().Be(ResourceColor("GitExtensionsNativeMenuSelectedBackgroundBrush"));
            GetColor(chrome.BorderBrush).Should().Be(ResourceColor("GitExtensionsNativeMenuSelectedBorderBrush"));
            chrome.BorderThickness.Should().Be(new Thickness(1));
        }

        public void AssertTitleText()
        {
            Color expected = ResourceColor("GitExtensionsWindowTextBrush");
            GetColor(Title.Foreground).Should().Be(expected);
            ContentPresenter presenter = Title.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(part => part.Name == "PART_HeaderPresenter");
            GetColor(presenter.Foreground).Should().Be(expected);
        }

        public void AssertOpenTitleChrome()
        {
            Window.TryFindResource("GitExtensionsNativeMenuOpenBackgroundBrush", Window.ActualThemeVariant, out object? background)
                .Should().BeTrue();
            TitleChrome.Background.Should().BeSameAs(background);
            GetColor(TitleChrome.BorderBrush).Should().Be(ResourceColor("GitExtensionsNativeMenuOpenBorderBrush"));
            TitleChrome.BorderThickness.Should().Be(new Thickness(1, 1, 1, 0));
        }

        public void ClickTitle()
        {
            Window.MouseMove(TitleCentre);
            Window.MouseDown(TitleCentre, MouseButton.Left);
            Window.MouseUp(TitleCentre, MouseButton.Left);
            Layout();
        }

        public void MovePointerToPopup(MenuItem item)
        {
            TopLevel popup = TopLevel.GetTopLevel(item)
                ?? throw new AssertionException("The source menu item must be attached to its real open popup.");
            Window.MouseMove(new Point(300, 100));
            Point point = item.TranslatePoint(new Rect(item.Bounds.Size).Center, popup)
                ?? throw new AssertionException("The source popup item must have a real popup input coordinate.");
            popup.MouseMove(point);
            Layout();
        }

        public void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public void RenderPointerFrame()
        {
            Layout();
            // A layout pass does not commit the headless renderer's hit-test scene.
            using WriteableBitmap frame = Window.CaptureRenderedFrame()
                ?? throw new AssertionException("Pointer probes require the actual initial rendered scene.");
        }

        public SKRectI CaptureTitleInkBounds()
        {
            using SKBitmap pixels = CaptureOwner();
            Point origin = Title.TranslatePoint(default, Window)
                ?? throw new AssertionException("The caption must render within its actual menu title.");
            SKColor foreground = ToSkColor(ResourceColor("GitExtensionsWindowTextBrush"));
            int left = pixels.Width;
            int top = pixels.Height;
            int right = 0;
            int bottom = 0;
            for (int y = (int)origin.Y + 1; y < (int)(origin.Y + Title.Bounds.Height) - 1; y++)
            {
                for (int x = (int)origin.X + 1; x < (int)(origin.X + Title.Bounds.Width) - 1; x++)
                {
                    if (pixels.GetPixel(x, y) == foreground)
                    {
                        left = Math.Min(left, x);
                        top = Math.Min(top, y);
                        right = Math.Max(right, x + 1);
                        bottom = Math.Max(bottom, y + 1);
                    }
                }
            }

            right.Should().BeGreaterThan(left, "the actual title frame must contain caption ink");
            return new SKRectI(left, top, right, bottom);
        }

        public SKBitmap CaptureOwner() => Capture(Window);

        public void RetainTitleHover(string theme, string region)
        {
            string? evidenceRoot = Environment.GetEnvironmentVariable("GITEXT_MENU_HOVER_EVIDENCE");
            if (string.IsNullOrWhiteSpace(evidenceRoot))
            {
                return;
            }

            string directory = Path.GetFullPath(evidenceRoot);
            Directory.CreateDirectory(directory);
            string fileName = string.Concat($"top-title-{theme}-{region}".Select(character =>
                char.IsAsciiLetterOrDigit(character) || character == '-' ? character : '_')) + ".png";
            using WriteableBitmap frame = Window.CaptureRenderedFrame()
                ?? throw new AssertionException("The actual padded-title pointer state must render before its assertions.");
            frame.Save(Path.Combine(directory, fileName), PngBitmapEncoderOptions.Default);
        }

        public SKBitmap Capture(TopLevel root)
        {
            using WriteableBitmap frame = root.CaptureRenderedFrame()
                ?? throw new AssertionException("The actual open menu owner must render a frame.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            return SKBitmap.Decode(stream)
                ?? throw new AssertionException("The actual menu owner frame must decode to pixels.");
        }

        public void Dispose()
        {
            Title.IsSubMenuOpen = false;
            SiblingTitle.IsSubMenuOpen = false;
            DisabledTitle.IsSubMenuOpen = false;
            SplitFlyout.Hide();
            Window.Close();
            foreach ((ThemeVariant variant, IThemeVariantProvider? resources) in _originalResources)
            {
                if (resources is null)
                {
                    _application.Resources.ThemeDictionaries.Remove(variant);
                }
                else
                {
                    _application.Resources.ThemeDictionaries[variant] = resources;
                }
            }

            ColorHelper.ThemeSettings = _originalSettings;
        }
    }
}
