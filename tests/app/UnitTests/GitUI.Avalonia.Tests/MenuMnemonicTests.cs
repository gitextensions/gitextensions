using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.Compat;
using GitUI.Compat.WinFormsControls;

namespace GitExtensionsTests;

[TestFixture]
public sealed class MenuMnemonicTests
{
    [AvaloniaTest]
    public void Menu_automation_name_should_follow_the_visible_plugin_header_unless_explicit()
    {
        ToolStripMenuItem item = new() { Header = "(Repository hosts)" };
        InputAccessibility.Apply(item);
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(item)!;
        item.Header = "Git_Hub";
        peer.GetName().Should().Be("GitHub");
        AutomationProperties.SetName(item, "Custom name");
        item.Header = "New host";
        peer.GetName().Should().Be("Custom name");
    }

    [AvaloniaTest]
    [TestCase("context", true)]
    [TestCase("strip", true)]
    [TestCase("flyout", true)]
    [TestCase("directedFlyout", true)]
    [TestCase("context", false)]
    [TestCase("strip", false)]
    [TestCase("flyout", false)]
    [TestCase("directedFlyout", false)]
    public void Menu_mnemonics_should_open_submenus_check_and_click_once_then_close(string kind, bool marked)
    {
        int clicks = 0;
        MenuItem leaf = new() { Header = marked ? "_1: entry" : "1: entry", ToggleType = MenuItemToggleType.CheckBox };
        leaf.Click += (_, _) =>
        {
            leaf.IsChecked.Should().BeTrue("native activation checks the item before Click");
            clicks++;
        };
        MenuItem submenu = new() { Header = marked ? "_Open" : "Open", ItemsSource = new[] { leaf } };
        Button owner = new() { Content = "Open menu", Width = 140, Height = 32 };
        MenuBase? menu = null;
        MenuItem? tools = null;
        MenuFlyout? flyout = null;
        Control content = owner;
        switch (kind)
        {
            case "context":
                owner.ContextMenu = new ContextMenuStrip { ItemsSource = new[] { submenu } };
                menu = owner.ContextMenu;
                break;
            case "strip":
                tools = new MenuItem { Header = "_Tools", ItemsSource = new[] { submenu } };
                menu = new MenuStrip { ItemsSource = new[] { tools } };
                content = new StackPanel { Children = { menu, owner } };
                break;
            default:
                flyout = kind == "flyout" ? new WinFormsMenuFlyout() : new NativeToolStripDropDownMenuFlyout();
                flyout.Items.Add(submenu);
                owner.Flyout = flyout;
                break;
        }

        Window window = new() { Width = 360, Height = 240, Content = content };
        window.Show();
        try
        {
            Control trigger = tools ?? (Control)owner;
            Point point = trigger.TranslatePoint(new Point(trigger.Bounds.Width / 2, trigger.Bounds.Height / 2), window)!.Value;
            MouseButton button = kind == "context" ? MouseButton.Right : MouseButton.Left;
            window.MouseMove(point);
            window.MouseDown(point, button);
            window.MouseUp(point, button);
            Dispatcher.UIThread.RunJobs();
            MenuBase actualMenu = menu ?? submenu.GetLogicalAncestors().OfType<MenuBase>().Single();
            (flyout?.IsOpen ?? actualMenu.IsOpen).Should().BeTrue();
            if (tools is not null)
            {
                tools.IsSubMenuOpen.Should().BeTrue("the real pointer must open the menu strip's dropdown first");
            }

            Type(window, Key.O, PhysicalKey.O, "o");

            submenu.IsSubMenuOpen.Should().BeTrue("a unique mnemonic opens without Enter");
            clicks.Should().Be(0);
            Type(window, Key.D1, PhysicalKey.Digit1, "1");

            clicks.Should().Be(1);
            leaf.IsChecked.Should().BeTrue();
            (flyout?.IsOpen ?? actualMenu.IsOpen).Should().BeFalse("native leaf activation dismisses the owning menu");
        }
        finally
        {
            menu?.Close();
            flyout?.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void Context_mnemonics_should_cycle_duplicates_and_ignore_escaped_hidden_and_disabled_items(bool marked)
    {
        MenuItem first = new() { Header = marked ? "_Export" : "Export" };
        MenuItem second = new() { Header = marked ? "_Edit" : "Edit" };
        MenuItem disabled = new() { Header = marked ? "_Erase" : "Erase", IsEnabled = false };
        MenuItem hidden = new() { Header = marked ? "_Empty" : "Empty", IsVisible = false };
        MenuItem escaped = new() { Header = "__External" };
        MenuItem other = new() { Header = marked ? "Extra" : "_Zebra" };
        MenuItem empty = new() { Header = string.Empty };
        MenuItem[] matches = [first, second];
        List<MenuItem> clicks = [];
        foreach (MenuItem item in new[] { first, second, disabled, hidden, escaped, other, empty })
        {
            item.Click += (_, _) => clicks.Add(item);
        }

        ContextMenuStrip menu = new() { ItemsSource = new[] { first, second, disabled, hidden, escaped, other, empty } };
        Button owner = new() { Content = "Open menu", ContextMenu = menu };
        Window window = new() { Width = 360, Height = 240, Content = owner };
        window.Show();
        try
        {
            Point point = owner.TranslatePoint(new Point(owner.Bounds.Width / 2, owner.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            menu.IsOpen.Should().BeTrue();
            int selected = Array.IndexOf(matches, menu.SelectedItem as MenuItem);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                Type(window, Key.E, PhysicalKey.E, "e");
                menu.SelectedItem.Should().BeSameAs(matches[(selected + attempt) % matches.Length]);
                clicks.Should().BeEmpty("duplicate mnemonics select until Enter confirms one");
                menu.IsOpen.Should().BeTrue();
            }

            MenuItem expected = (MenuItem)menu.SelectedItem!;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            clicks.Should().ContainSingle().Which.Should().BeSameAs(expected);
            menu.IsOpen.Should().BeFalse();
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Alt_press_should_dismiss_the_popup_before_the_next_mnemonic(bool toolbar)
    {
        MenuItem choice = new() { Header = "_Choice", ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true };
        MenuItem title = new() { Header = "_Catalog", Items = { new MenuItem { Header = "Entry" } } };
        MenuStrip main = new() { Items = { title } };
        Button owner = new() { Content = "Focus target" };
        DropDownButton button = new() { Content = "Options" };
        ContextMenuStrip context = new();
        WinFormsMenuFlyout menu = new();
        if (toolbar)
        {
            menu.Items.Add(choice);
            button.Flyout = menu;
            WinFormsToolStripMenuSizer.ConfigureToolbarDropDown(menu, button);
        }
        else
        {
            context.Items.Add(choice);
            owner.ContextMenu = context;
        }

        Window window = new() { Width = 400, Height = 240, Content = new StackPanel { Children = { main, owner, button } } };
        InputAccessibility.Apply(window);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            owner.Focus().Should().BeTrue();
            if (toolbar)
            {
                menu.ShowAt(button);
            }
            else
            {
                Point point = owner.TranslatePoint(new Point(owner.Bounds.Width / 2, owner.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
            }

            Dispatcher.UIThread.RunJobs();
            (toolbar ? menu.IsOpen : context.IsOpen).Should().BeTrue();
            if (!toolbar)
            {
                context.IsFocused.Should().BeTrue();
            }

            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            Dispatcher.UIThread.RunJobs();
            (toolbar ? menu.IsOpen : context.IsOpen).Should().BeFalse();
            title.IsSubMenuOpen.Should().BeFalse();

            Type(window, Key.C, PhysicalKey.C, "c", RawInputModifiers.Alt);
            window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
            Dispatcher.UIThread.RunJobs();
            title.IsSubMenuOpen.Should().BeTrue();
            choice.IsChecked.Should().BeFalse();
        }
        finally
        {
            main.Close();
            context.Close();
            menu.Hide();
            WinFormsToolStripMenuSizer.ClearToolbarDropDown(menu);
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Transient_toolbar_mnemonics_should_use_the_open_popup_with_owner_focus(bool modified)
    {
        int clicks = 0;
        MenuItem choice = new() { Header = "_Choice", ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true };
        choice.Click += (_, _) => clicks++;
        MenuItem title = new() { Header = "_Catalog", Items = { new MenuItem { Header = "Entry" } } };
        MenuStrip main = new() { Items = { title } };
        Button owner = new() { Content = "Focus target" };
        TextBox editor = new() { Text = string.Empty };
        WinFormsMenuFlyout menu = new() { Items = { choice } };
        DropDownButton button = new() { Content = "Options", Flyout = menu };
        WinFormsToolStripMenuSizer.ConfigureToolbarDropDown(menu, button);
        Window window = new() { Width = 400, Height = 240, Content = new StackPanel { Children = { main, owner, editor, button } } };
        InputAccessibility.Apply(window);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            RawInputModifiers modifiers = modified ? RawInputModifiers.Alt : RawInputModifiers.None;
            for (int opening = 0; opening < 2; opening++)
            {
                owner.Focus().Should().BeTrue();
                menu.ShowAt(button);
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeTrue();
                owner.IsFocused.Should().BeTrue();

                window.KeyPress(Key.C, modifiers, PhysicalKey.C, "c");
                clicks.Should().Be((2 * opening) + (modified ? 1 : 0));
                window.KeyTextInput("c");
                window.KeyRelease(Key.C, RawInputModifiers.None, PhysicalKey.C, "c");
                clicks.Should().Be((2 * opening) + 1);
                choice.IsChecked.Should().BeTrue();
                menu.IsOpen.Should().BeTrue();
                owner.IsFocused.Should().BeTrue();
                title.IsSubMenuOpen.Should().BeFalse();

                Type(window, Key.C, PhysicalKey.C, "c", modifiers);
                clicks.Should().Be((2 * opening) + 2);
                choice.IsChecked.Should().BeFalse();
                Type(window, Key.C, PhysicalKey.C, "c", RawInputModifiers.Control);
                clicks.Should().Be((2 * opening) + 2);
                Type(window, Key.Z, PhysicalKey.Z, "z");
                clicks.Should().Be((2 * opening) + 2);
                menu.IsOpen.Should().BeTrue();
                menu.Hide();
            }

            editor.Focus().Should().BeTrue();
            menu.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            editor.IsFocused.Should().BeTrue();
            Type(window, Key.C, PhysicalKey.C, "c", modifiers);
            clicks.Should().Be(5);
            choice.IsChecked.Should().BeTrue();
            editor.IsFocused.Should().BeTrue();
            editor.Text.Should().BeEmpty();
            title.IsSubMenuOpen.Should().BeFalse();
            Type(window, Key.Z, PhysicalKey.Z, "z");
            clicks.Should().Be(5);
            editor.Text.Should().BeEmpty("the transient menu retains unmatched character input");
            menu.IsOpen.Should().BeTrue();
            menu.Hide();
            Type(window, Key.C, PhysicalKey.C, "c");
            editor.Text.Should().Be("c");
            clicks.Should().Be(5);

            owner.Focus();
            Type(window, Key.C, PhysicalKey.C, "c", RawInputModifiers.Alt);
            title.IsSubMenuOpen.Should().BeTrue("the closed popup must no longer receive owner input");
            clicks.Should().Be(5);
        }
        finally
        {
            main.Close();
            menu.Hide();
            WinFormsToolStripMenuSizer.ClearToolbarDropDown(menu);
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Alt_mnemonics_should_check_and_click_once_when_the_menu_stays_open()
    {
        MenuItem choice = new() { Header = "_Choice", ToggleType = MenuItemToggleType.CheckBox, StaysOpenOnClick = true };
        int clicks = 0;
        choice.Click += (_, _) => clicks++;
        ContextMenuStrip menu = new() { ItemsSource = new[] { choice } };
        Button owner = new() { Content = "Open menu", ContextMenu = menu };
        Window window = new() { Width = 360, Height = 240, Content = owner };
        window.Show();
        try
        {
            Point point = owner.TranslatePoint(new Point(owner.Bounds.Width / 2, owner.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            menu.IsOpen.Should().BeTrue();

            Type(window, Key.C, PhysicalKey.C, "c", RawInputModifiers.Alt);

            clicks.Should().Be(1, "KeyDown and TextInput describe one Alt mnemonic activation");
            choice.IsChecked.Should().BeTrue();
            menu.IsOpen.Should().BeTrue();
            Type(window, Key.C, PhysicalKey.C, "c");
            clicks.Should().Be(2);
            choice.IsChecked.Should().BeFalse();
            menu.IsOpen.Should().BeTrue();
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Escape_should_dismiss_only_the_pointer_opened_submenu(bool focusChild)
    {
        MenuItem leaf = new() { Header = "Child" };
        MenuItem submenu = new() { Header = "Submenu", Items = { leaf } };
        WinFormsMenuFlyout menu = new() { Items = { submenu } };
        Button owner = new() { Content = "Open menu", Flyout = menu };
        Window window = new() { Width = 360, Height = 240, Content = owner };
        window.Show();
        try
        {
            Point point = owner.TranslatePoint(new Point(owner.Bounds.Width / 2, owner.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            menu.IsOpen.Should().BeTrue();

            // Pointer expansion opens the submenu without moving focus to a child.
            submenu.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem focused = focusChild ? leaf : submenu;
            focused.Focus(NavigationMethod.Pointer).Should().BeTrue();

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            submenu.IsSubMenuOpen.Should().BeFalse();
            menu.IsOpen.Should().BeTrue();
            submenu.IsFocused.Should().BeTrue();

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            menu.IsOpen.Should().BeFalse();
        }
        finally
        {
            menu.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Submenu_with_separate_check_and_image_margins_should_keep_the_full_caption()
    {
        ToolStripMenuItem longest = new() { Header = "Fetch and prune all" };
        ToolStripMenuItem icon = new()
        {
            Header = "Pull - merge",
            Icon = new Border { Width = 16, Height = 16 },
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = true,
        };
        ToolStripMenuItem submenu = new() { Header = "Set default", Items = { longest, icon } };

        WinFormsToolStripMenuSizer.Apply(submenu);
        double ordinaryWidth = longest.Width;
        submenu.ShowCheckMargin = true;

        WinFormsToolStripMenuSizer.Apply(submenu);

        longest.Width.Should().Be(ordinaryWidth + 22);
        icon.Width.Should().Be(longest.Width);
        longest.Classes.Should().Contain("gitextensions-separate-check-margin");
    }

    private static void Type(Window window, Key key, PhysicalKey physicalKey, string text, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, text);
        window.KeyTextInput(text);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, text);
    }
}
