using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Converters;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Platform;
using GitUI.Compat;
using ContextMenuStrip = GitUI.Compat.WinFormsControls.ContextMenuStrip;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SharedMenuCaptionLayoutTests
{
    [AvaloniaTest]
    public void ContextMenuStrip_should_share_one_column_for_icons_and_checks()
    {
        MenuItem iconItem = new() { Header = "Copy", Icon = new Border { Width = 16, Height = 16 } };
        MenuItem checkedItem = new() { Header = "Word wrap", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
        ContextMenuStrip menu = new()
        {
            Classes = { "gitextensions-toolstrip-context-menu" },
            Items = { iconItem, checkedItem },
        };
        Button target = new() { Content = "Editor", ContextMenu = menu };
        Window window = new() { Content = target, Width = 400, Height = 250 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Point location = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(location, MouseButton.Right);
            window.MouseUp(location, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            menu.IsOpen.Should().BeTrue();

            ContentControl icon = iconItem.GetVisualDescendants().OfType<ContentControl>().Single(control => control.Name == "PART_IconPresenter");
            ContentControl check = checkedItem.GetVisualDescendants().OfType<ContentControl>().Single(control => control.Name == "PART_ToggleIconPresenter");
            icon.IsVisible.Should().BeTrue();
            check.IsVisible.Should().BeTrue();
            check.Bounds.X.Should().Be(icon.Bounds.X);
            Grid.GetColumn(check).Should().Be(Grid.GetColumn(icon));

            Border checkBackground = checkedItem.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PART_NativeCheckBackground");
            checkBackground.IsVisible.Should().BeTrue();
            checkBackground.Background.Should().NotBeNull();
            checkBackground.Bounds.Center.Should().Be(check.Bounds.Center);
            checkedItem.IsChecked = false;
            checkBackground.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void ContextMenuStrip_should_preserve_the_OEM_shortcut_caption_on_hover_and_reassignment()
    {
        KeyGesture increase = new(Key.OemPlus, KeyModifiers.Control);
        MenuItem item = new() { Header = "Increase the number of lines of context", InputGesture = increase };
        ContextMenuStrip menu = new()
        {
            Classes = { "gitextensions-toolstrip-context-menu" },
            Items = { item },
        };
        Button target = new() { Content = "Editor", ContextMenu = menu };
        Window window = new() { Content = target, Width = 800, Height = 300 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Point location = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(location, MouseButton.Right);
            window.MouseUp(location, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            menu.IsOpen.Should().BeTrue();

            TextBlock shortcut = item.GetVisualDescendants().OfType<TextBlock>().Single(part => part.Name == "PART_InputGestureText");
            AssertShortcut(increase, "Ctrl+Oemplus");
            TopLevel popup = TopLevel.GetTopLevel(item)!;
            popup.MouseMove(item.TranslatePoint(new Rect(item.Bounds.Size).Center, popup)!.Value);
            Dispatcher.UIThread.RunJobs();
            item.IsPointerOver.Should().BeTrue();
            AssertShortcut(increase, "Ctrl+Oemplus");

            KeyGesture decrease = new(Key.OemMinus, KeyModifiers.Control);
            item.InputGesture = decrease;
            AssertShortcut(decrease, "Ctrl+OemMinus");
            KeyGesture custom = new(Key.OemMinus, KeyModifiers.Shift | KeyModifiers.Alt);
            item.InputGesture = custom;
            AssertShortcut(custom, "Shift+Alt+OemMinus");

            KeyGesture meta = new(Key.OemPlus, KeyModifiers.Meta);
            item.InputGesture = meta;
            shortcut.Text.Should().Be(PlatformKeyGestureConverter.ToPlatformString(meta));
            item.InputGesture = null;
            shortcut.Text.Should().BeNullOrEmpty();

            item.InputGesture = increase;
            WinFormsToolStripMenuSizer.SetShortcutDisplayString(item, "Ctrl+Oemplus, Alt+F2");
            WinFormsToolStripMenuSizer.Apply(menu);
            shortcut.Text.Should().Be("Ctrl+Oemplus, Alt+F2");
            NativeToolStripDropDownLayout.Group.GetShortcut(item).Should().Be(shortcut.Text);
            item.InputGesture.Should().Be(increase);

            void AssertShortcut(KeyGesture gesture, string source)
            {
                item.InputGesture.Should().Be(gesture);
                shortcut.Text.Should().Be(AppPlatform.IsWindows ? source : PlatformKeyGestureConverter.ToPlatformString(gesture));
                NativeToolStripDropDownLayout.Group.GetShortcut(item).Should().Be(AppPlatform.IsWindows ? source : gesture.ToString());
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void ToolStrip_flyout_should_align_captions_and_use_the_source_menu_renderer(bool systemRenderer)
    {
        MenuItem checkedItem = new() { Header = "Close after commit", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
        MenuItem uncheckedItem = new() { Header = "Refresh on focus", ToggleType = MenuItemToggleType.CheckBox };
        Separator separator = new();
        TextBox editor = new() { Height = 23 };
        Border body = new()
        {
            Classes = { "gitextensions-toolstrip-flyout-body" },
            Child = new StackPanel { Children = { checkedItem, uncheckedItem, separator, editor } },
        };
        Flyout flyout = new()
        {
            FlyoutPresenterClasses = { "gitextensions-toolstrip-flyout" },
            Content = body,
        };
        Button target = new() { Content = "Options" };
        Window window = new() { Content = target, Width = 400, Height = 250 };
        window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = systemRenderer;
        SolidColorBrush systemBackground = new(Color.Parse("#314253"));
        SolidColorBrush professionalBackground = new(Color.Parse("#425364"));
        window.Resources["GitExtensionsMenuBackgroundBrush"] = systemBackground;
        window.Resources["GitExtensionsMenuRenderedBackgroundBrush"] = professionalBackground;
        try
        {
            window.Show();
            window.UpdateLayout();
            flyout.ShowAt(target);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ContentPresenter checkedCaption = checkedItem.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_HeaderPresenter");
            ContentPresenter uncheckedCaption = uncheckedItem.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_HeaderPresenter");
            double captionOrigin = checkedCaption.TranslatePoint(default, body)!.Value.X;
            captionOrigin.Should().Be(uncheckedCaption.TranslatePoint(default, body)!.Value.X);
            Border checkBackground = checkedItem.GetVisualDescendants().OfType<Border>()
                .Single(control => control.Name == "PART_NativeCheckBackground");
            checkBackground.IsVisible.Should().Be(!systemRenderer);
            body.Background.Should().BeSameAs(systemRenderer ? systemBackground : professionalBackground);
            NativeMenuSeparatorChrome separatorChrome = separator.GetVisualDescendants().OfType<NativeMenuSeparatorChrome>().Single();
            separatorChrome.Margin.Left.Should().Be(systemRenderer ? 2 : 28);
            ((Border)separatorChrome.GetVisualParent()!).Background.Should().BeSameAs(systemRenderer ? systemBackground : professionalBackground);
            editor.GetVisualDescendants().OfType<ScrollViewer>().Single().VerticalScrollBarVisibility.Should().Be(ScrollBarVisibility.Disabled);
            checkedItem.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            checkBackground.IsVisible.Should().BeFalse();
            checkedCaption.TranslatePoint(default, body)!.Value.X.Should().Be(captionOrigin);
        }
        finally
        {
            flyout.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Menu_should_leave_room_between_the_full_caption_and_shortcut(double scale)
    {
        const string Header = "Open this revision _with... (temp file)";
        const string DisplayedHeader = "Open this revision with... (temp file)";
        MenuItem item = new() { Header = Header, InputGesture = new KeyGesture(Key.F3, KeyModifiers.Control | KeyModifiers.Shift) };
        ContextMenuStrip menu = new()
        {
            Items =
            {
                new MenuItem { Header = "Open working directory file with...", InputGesture = new KeyGesture(Key.F4, KeyModifiers.Control | KeyModifiers.Shift) },
                item,
                new MenuItem { Header = "Copy AI prompt with selected diffs to clipboard (_Q)" },
            },
        };
        Button target = new() { Content = "Diff list", ContextMenu = menu, Width = 160, Height = 32 };
        Window window = new() { Content = target, Width = 1000, Height = 300 };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            Point location = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(location, MouseButton.Right);
            window.MouseUp(location, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            menu.IsOpen.Should().BeTrue();

            ContentPresenter caption = item.GetVisualDescendants().OfType<ContentPresenter>().Single(control => control.Name == "PART_HeaderPresenter");
            AccessText text = caption.GetVisualDescendants().OfType<AccessText>().Single();
            TextBlock gesture = item.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "PART_InputGestureText");
            FormattedText fullCaption = new(DisplayedHeader, CultureInfo.CurrentUICulture, text.FlowDirection,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, foreground: null);
            double textLeft = text.TranslatePoint(default, item)!.Value.X;
            double gestureLeft = gesture.TranslatePoint(default, item)!.Value.X;

            (gestureLeft - textLeft - fullCaption.Width).Should().BeGreaterThanOrEqualTo(2,
                "the full source caption and shortcut need a visible gap");
        }
        finally
        {
            window.Close();
        }
    }
}
