using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SubmodulesDialog;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DialogInitialFocusTests
{
    [AvaloniaTest]
    public void OnOpened_should_compare_tab_indices_within_their_parent()
    {
        Button secondary = new() { TabIndex = 0 };
        Button primary = new() { TabIndex = 5 };
        using InitializedTestForm dialog = new()
        {
            Content = new StackPanel
            {
                Children =
                {
                    new StackPanel { TabIndex = 4, Children = { secondary } },
                    new StackPanel { TabIndex = 1, Children = { new Button { TabIndex = 1, IsEnabled = false }, primary } },
                },
            },
        };

        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        primary.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormSettings_should_start_in_find_with_a_neutral_enter_button()
    {
        using FormSettings dialog = new();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox search = dialog.GetLogicalDescendants().OfType<TextBox>().Single(edit => edit.Name == "textBoxFind");
        search.IsFocused.Should().BeTrue();
        AssertEnterButton(dialog, "buttonOk");
    }

    [AvaloniaTest]
    public void FormFixHome_should_keep_enter_without_painting_an_unfocused_default()
    {
        using FormFixHome dialog = new();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.FindControl<RadioButton>("defaultHome")!.Focus().Should().BeTrue();
        AssertEnterButton(dialog, "ok");
    }

    [AvaloniaTest]
    public void FormAddSubmodule_should_focus_the_editable_path_before_browse()
    {
        using FormAddSubmodule dialog = new();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.FindControl<ComboBox>("Directory")!.IsKeyboardFocusWithin.Should().BeTrue();
    }

    private static void AssertEnterButton(Window dialog, string name)
    {
        Button button = dialog.FindControl<Button>(name)!;
        button.IsDefault.Should().BeTrue();
        Border face = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_NativeButtonChrome");
        dialog.TryFindResource("GitExtensionsNativeButtonBorderBrush", dialog.ActualThemeVariant, out object? normal).Should().BeTrue();
        face.BorderBrush.Should().BeSameAs(normal);
        button.Focus(NavigationMethod.Tab).Should().BeTrue();
        dialog.TryFindResource("GitExtensionsNativeDefaultButtonBorderBrush", dialog.ActualThemeVariant, out object? focused).Should().BeTrue();
        face.BorderBrush.Should().BeSameAs(focused);
    }
}
