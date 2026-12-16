using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.Compat;
using GitUI.Properties;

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
}
