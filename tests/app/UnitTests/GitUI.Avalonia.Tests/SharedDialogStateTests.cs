using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Properties;
using GitUI.UserControls;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SharedDialogStateTests
{
    [AvaloniaTest]
    public void First_show_should_focus_the_first_enabled_tab_stop()
    {
        Button disabled = new() { IsEnabled = false };
        TextBox filter = new() { Text = "." };
        Button action = new() { IsDefault = true };
        StackPanel panel = new() { Children = { disabled, filter, action } };
        using InitializedTestForm form = new() { Content = panel };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        filter.IsFocused.Should().BeTrue();
        filter.SelectedText.Should().Be(".");
        action.IsDefault.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Initial_edit_selection_should_not_show_keyboard_cues_on_pointer_focus()
    {
        TextBox name = new() { Text = "v1" };
        CheckBox push = new() { Content = "Push tag" };
        using InitializedTestForm form = new() { Content = new StackPanel { Children = { name, push } } };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        name.SelectedText.Should().Be("v1");
        push.Focus(NavigationMethod.Pointer).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        ContentPresenter caption = push.GetVisualDescendants().OfType<ContentPresenter>().Single(item => item.Name == "PART_ToggleCaption");
        AdornerLayer.GetAdorner(caption).Should().BeOfType<WinFormsFocusAdorner>().Which.IsVisible.Should().BeFalse();

        name.Focus(NavigationMethod.Tab).Should().BeTrue();
        push.Focus(NavigationMethod.Pointer).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        AdornerLayer.GetAdorner(caption).Should().BeOfType<WinFormsFocusAdorner>().Which.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Dark_dialog_should_outline_the_focused_action_without_assigning_an_accept_button()
    {
        TextBox edit = new();
        Button button = new() { Content = "Browse", Classes = { "gitextensions-native-dialog-action" } };
        using InitializedTestForm form = new()
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark,
            Content = new StackPanel { Children = { edit, button } },
        };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Border inner = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonInnerBorder");
        inner.BorderBrush.Should().BeNull();
        button.Focus(NavigationMethod.Pointer).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        form.TryFindResource("GitExtensionsNativeButtonInnerBorderBrush", form.ActualThemeVariant, out object? outline).Should().BeTrue();
        inner.BorderBrush.Should().BeSameAs(outline);
        ((ISolidColorBrush)inner.BorderBrush!).Color.Should().Be(Color.FromRgb(160, 160, 160));
        button.IsDefault.Should().BeFalse();
        form.AcceptButton.Should().BeNull();

        Point target = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), form)!.Value;
        form.MouseMove(target);
        Dispatcher.UIThread.RunJobs();
        inner.BorderBrush.Should().BeSameAs(outline);
        Border chrome = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
        ((ISolidColorBrush)chrome.BorderBrush!).Color.Should().Be(Color.FromRgb(155, 155, 155));

        edit.Focus(NavigationMethod.Tab).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        inner.BorderBrush.Should().BeNull();
        form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
        clicks.Should().Be(0);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void First_show_should_include_the_editable_combo_unless_its_tab_stop_is_disabled(bool skip)
    {
        Button action = new() { TabIndex = 2 };
        ComboBox edit = new() { IsEditable = true, TabIndex = 1, Width = 120 };
        if (skip)
        {
            Avalonia.Input.KeyboardNavigation.SetIsTabStop(edit, false);
        }

        using InitializedTestForm form = new() { Content = new StackPanel { Children = { action, edit } } };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        edit.IsKeyboardFocusWithin.Should().Be(!skip);
        action.IsFocused.Should().Be(skip);
    }

    [AvaloniaTest]
    public void First_show_should_keep_user_control_tab_indices_local()
    {
        TextBox name = new() { TabIndex = 1 };
        TextBox revision = new() { TabIndex = 0 };
        UserControl picker = new() { TabIndex = 3, Content = revision };
        using InitializedTestForm form = new() { Content = new StackPanel { Children = { name, picker } } };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        name.IsFocused.Should().BeTrue();
        revision.IsFocused.Should().BeFalse();
    }

    [AvaloniaTest]
    public void First_show_should_include_nested_tab_stops_before_the_footer()
    {
        Button action = new() { TabIndex = 3 };
        RadioButton mode = new() { TabIndex = 0, IsChecked = true, Content = "Branch" };
        HeaderedContentControl group = new() { Classes = { "gitextensions-group-box" }, Content = mode };
        TextBox path = new() { TabIndex = 2 };
        DockPanel client = new() { Children = { action, new StackPanel { Children = { group, path } } } };
        DockPanel.SetDock(action, Dock.Bottom);
        using InitializedTestForm form = new() { Content = client };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        mode.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void First_show_should_select_programmatically_focused_text_and_preserve_explicit_selections()
    {
        foreach (bool partial in new[] { false, true })
        {
            TextBox name = new() { Text = "main" };
            using InitializedTestForm form = new() { Content = new StackPanel { Children = { new Button(), name } } };
            form.Opened += (_, _) =>
            {
                name.Focus();
                if (partial)
                {
                    name.SelectionStart = 1;
                    name.SelectionEnd = 3;
                }
            };
            form.Show();
            Dispatcher.UIThread.RunJobs();

            name.SelectedText.Should().Be(partial ? "ai" : "main");
        }
    }

    [AvaloniaTest]
    public void First_show_should_keep_the_explicit_active_control()
    {
        Button first = new();
        Button second = new();
        StackPanel panel = new() { Children = { first, second } };
        using InitializedTestForm form = new() { Content = panel, ActiveControl = second };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        second.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void First_show_should_preserve_focus_assigned_by_an_opened_handler()
    {
        Button first = new();
        Button second = new();
        using InitializedTestForm form = new() { Content = new StackPanel { Children = { first, second } } };
        form.Opened += (_, _) => second.Focus();
        form.Show();
        Dispatcher.UIThread.RunJobs();

        second.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Narrow_list_headers_should_signal_truncation()
    {
        ContentControl header = new() { Classes = { "gitextensions-list-header-cell" }, Content = "Private", Width = 45 };
        TextBlock caption = new() { Text = "Name" };
        Border explicitHeader = new() { Classes = { "gitextensions-list-header-cell" }, Child = caption, Width = 30 };
        using InitializedTestForm form = new() { Content = new StackPanel { Children = { header, explicitHeader } } };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        TextBlock generated = header.GetVisualDescendants().OfType<TextBlock>().Single();
        generated.TextTrimming.Should().Be(TextTrimming.CharacterEllipsis);
        caption.TextTrimming.Should().Be(TextTrimming.CharacterEllipsis);
        generated.Text.Should().Be("Private");
    }

    [AvaloniaTest]
    public void Disabled_group_labels_and_direct_button_images_should_follow_their_owner()
    {
        TextBlock label = new() { Text = "Author" };
        HeaderedContentControl group = new() { Classes = { "gitextensions-group-box" }, Content = label };
        Image image = new() { Source = Images.SelectRevision };
        Button button = new() { Classes = { "gitextensions-icon-only" }, Content = image };
        using InitializedTestForm form = new() { Content = new StackPanel { Children = { group, button } } };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        IBrush? original = label.Foreground;
        group.IsEnabled = button.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();

        NativeMenuImage.GetUseDisabledRendering(image).Should().BeTrue();
        image.Source.Should().NotBeSameAs(Images.SelectRevision);
        Avalonia.Application.Current!.TryGetResource("GitExtensionsDisabledForegroundBrush", form.ActualThemeVariant, out object? disabled).Should().BeTrue();
        label.Foreground.Should().BeSameAs(disabled);

        group.IsEnabled = button.IsEnabled = true;
        Dispatcher.UIThread.RunJobs();
        image.Source.Should().BeSameAs(Images.SelectRevision);
        label.Foreground.Should().BeSameAs(original);
    }

    [AvaloniaTest]
    public void Archive_revision_buttons_should_use_native_hover_pressed_and_disabled_chrome()
    {
        using FormArchive form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Button pick = form.FindControl<Button>("btnChooseRevision")!;
        Button compare = form.FindControl<Button>("btnDiffChooseRevision")!;
        AssertLeftImage(form.FindControl<Button>("buttonArchiveRevision")!);
        pick.Bounds.Size.Should().Be(new Size(25, 24));
        compare.Bounds.Size.Should().Be(pick.Bounds.Size);
        compare.IsEffectivelyEnabled.Should().BeFalse();
        AssertChrome(compare, "Disabled");

        Point target = pick.TranslatePoint(new Point(pick.Bounds.Width / 2, pick.Bounds.Height / 2), form)!.Value;
        form.MouseMove(target);
        Dispatcher.UIThread.RunJobs();
        AssertChrome(pick, "PointerOver");
        form.MouseDown(target, MouseButton.Left);
        try
        {
            Dispatcher.UIThread.RunJobs();
            AssertChrome(pick, "Pressed");
            pick.Bounds.Size.Should().Be(compare.Bounds.Size);
        }
        finally
        {
            // Release outside the command to leave the revision chooser closed.
            form.MouseMove(new Point(1, 1), RawInputModifiers.LeftMouseButton);
            form.MouseUp(new Point(1, 1), MouseButton.Left);
        }

        void AssertChrome(Button button, string state)
        {
            Border chrome = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
            form.TryFindResource($"GitExtensionsNativeButton{state}BackgroundBrush", form.ActualThemeVariant, out object? fill).Should().BeTrue();
            form.TryFindResource($"GitExtensionsNativeButton{state}BorderBrush", form.ActualThemeVariant, out object? edge).Should().BeTrue();
            chrome.Background.Should().BeSameAs(fill);
            chrome.BorderBrush.Should().BeSameAs(edge);
        }
    }

    [AvaloniaTest]
    [TestCase(1, 4)]
    [TestCase(1.25, 9)]
    [TestCase(1.5, 10)]
    public void Shared_commit_and_folder_pickers_should_keep_their_native_image_layouts(double scale, double insetPixels)
    {
        FolderBrowserButton folder = new();
        CommitPickerSmallControl picker = new();
        Button choose = picker.FindControl<Button>("buttonPickCommit")!;
        Button browse = folder.FindControl<Button>("buttonBrowse")!;
        using InitializedTestForm form = new()
        {
            Width = 300,
            Height = 120,
            Content = new StackPanel { Children = { folder, picker } },
            ActiveControl = browse,
        };
        form.SetRenderScaling(scale);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        AssertLeftImage(browse, scale, insetPixels);
        choose.GetVisualDescendants().OfType<Border>().Should().ContainSingle(border => border.Name == "PART_NativeButtonChrome");
        Image icon = choose.GetVisualDescendants().OfType<Image>().Single();
        icon.Bounds.Size.Should().Be(new Size(16, 16));
        icon.Source.Should().BeSameAs(Images.SelectRevision);
        choose.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        icon.Source.Should().NotBeSameAs(Images.SelectRevision);
        choose.IsEnabled = true;
        Dispatcher.UIThread.RunJobs();
        icon.Source.Should().BeSameAs(Images.SelectRevision);
    }

    private static void AssertLeftImage(Button button, double scale = 1, double insetPixels = 4)
    {
        Image icon = button.GetVisualDescendants().OfType<Image>().Single();
        AccessText caption = button.GetVisualDescendants().OfType<AccessText>().Single();
        double x = icon.TranslatePoint(default, button)!.Value.X;
        double captionX = caption.TranslatePoint(default, button)!.Value.X;
        (x * scale).Should().BeApproximately(insetPixels, 1);
        (x + icon.Bounds.Width).Should().BeLessThanOrEqualTo(captionX);
        (captionX + (caption.Bounds.Width / 2)).Should().BeApproximately(button.Bounds.Width / 2, 1);
    }
}
