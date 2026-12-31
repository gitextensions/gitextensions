using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using GitUI.Compat;
using TextChangedComboBox = GitUI.Compat.WinFormsEvents.ComboBox;
using ValidatingTextBox = GitUI.Compat.WinFormsEvents.TextBox;

namespace GitUI.Avalonia.Tests;

[TestFixture]
public sealed class WinFormsEventControlsTests
{
    [AvaloniaTest]
    public void WinForms_validating_text_box_should_cancel_the_real_pre_focus_transition()
    {
        ValidatingTextBox textBox = new();
        Button nextButton = new();
        bool cancel = true;
        int validationCount = 0;
        textBox.Validating += (_, e) =>
        {
            validationCount++;
            e.Cancel = cancel;
        };
        Window window = new()
        {
            Content = new StackPanel
            {
                Children =
                {
                    textBox,
                    nextButton,
                },
            },
        };
        try
        {
            window.Show();
            textBox.Focus();
            Dispatcher.UIThread.RunJobs();

            nextButton.Focus();
            Dispatcher.UIThread.RunJobs();

            validationCount.Should().Be(1);
            textBox.IsKeyboardFocusWithin.Should().BeTrue();
            nextButton.IsKeyboardFocusWithin.Should().BeFalse();

            cancel = false;
            nextButton.Focus();
            Dispatcher.UIThread.RunJobs();

            validationCount.Should().Be(2);
            nextButton.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void Editable_combo_box_should_prefer_the_exact_path_or_ref_when_only_case_differs(bool directory)
    {
        ComboBox combo = directory ? new DirectoryComboBox() : new ComboBox();
        combo.IsEditable = true;
        combo.ItemsSource = new[] { "Work", "work" };
        Window window = new() { Content = combo };
        try
        {
            window.Show();
            combo.SelectedIndex = 1;
            combo.Text.Should().Be("work");
            combo.SelectedItem.Should().Be("work");
            combo.SelectedIndex.Should().Be(1);
            combo.Text = "Work";
            combo.SelectedIndex.Should().Be(0);
            combo.Text = "work";
            combo.SelectedIndex.Should().Be(1);
            combo.Text = "unlisted";
            combo.SelectedIndex.Should().Be(-1);
            combo.Text.Should().Be("unlisted");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Editable_combo_box_should_enter_and_validate_only_at_the_boundary_of_the_edit_and_list()
    {
        TextChangedComboBox combo = new() { IsEditable = true, ItemsSource = new[] { "main", "origin" }, SelectedIndex = 0 };
        Button other = new() { Content = "Other" };
        Window host = new() { Width = 300, Height = 200, Content = new StackPanel { Children = { other, combo } } };
        try
        {
            host.Show();
            other.Focus().Should().BeTrue();
            int entries = 0;
            int leaves = 0;
            int validating = 0;
            int validated = 0;
            bool cancel = true;
            NativeComboBoxInteraction.AddEnterHandler(combo, (_, _) => entries++);
            NativeComboBoxInteraction.AddLeaveHandler(combo, (_, _) => leaves++);
            combo.Validating += (_, e) =>
            {
                validating++;
                e.Cancel = cancel;
            };
            combo.Validated += (_, _) => validated++;

            combo.Focus();
            Dispatcher.UIThread.RunJobs();
            combo.IsKeyboardFocusWithin.Should().BeTrue();
            entries.Should().Be(1);
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            Control selected = combo.ContainerFromIndex(0)!;
            selected.Should().BeOfType<ComboBoxItem>();
            NativeComboBoxInteraction.OwnsFocusTarget(combo, other).Should().BeFalse();
            NativeComboBoxInteraction.OwnsFocusTarget(combo, selected).Should().BeTrue();
            combo.ItemsSource = new[] { "main", "other" };
            combo.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            combo.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            entries.Should().Be(1);
            leaves.Should().Be(0);
            validating.Should().Be(0);
            validated.Should().Be(0);

            other.Focus();
            Dispatcher.UIThread.RunJobs();
            validating.Should().Be(1);
            combo.IsKeyboardFocusWithin.Should().BeTrue();
            leaves.Should().Be(0);
            validated.Should().Be(0);

            cancel = false;
            other.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            validating.Should().Be(2);
            leaves.Should().Be(1);
            validated.Should().Be(1);
            combo.Focus();
            Dispatcher.UIThread.RunJobs();
            entries.Should().Be(2);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Tab_events_should_ignore_list_selection_and_keep_the_native_routed_event()
    {
        ListBox list = new() { ItemsSource = new[] { "first", "second" } };
        GitUI.Compat.WinFormsEvents.TabControl tabs = new()
        {
            Items = { new TabItem { Header = "One", Content = list }, new TabItem { Header = "Two" } },
        };
        Window host = new() { Content = tabs };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            List<string> events = [];
            List<object?> sources = [];
            tabs.Selected += (_, _) => events.Add("Selected");
            tabs.SelectedIndexChanged += (_, _) => events.Add("SelectedIndexChanged");
            tabs.SelectionChanged += (_, e) => sources.Add(e.Source);

            list.SelectedIndex = 1;
            events.Should().BeEmpty();
            sources.Should().Equal(list);

            tabs.SelectedIndex = 1;
            events.Should().Equal("Selected", "SelectedIndexChanged");
            sources.Should().Equal(list, tabs);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void WinForms_text_box_should_notify_before_the_assignment_returns()
    {
        ValidatingTextBox box = new();
        List<string?> values = [];
        int deferred = 0;
        box.TextChanged += OnTextChanged;
        ((TextBox)box).TextChanged += (_, _) => deferred++;

        box.Text = "one";
        box.Text = "one";
        box.Text = "two";

        values.Should().Equal("one", "two");
        deferred.Should().Be(0);
        Dispatcher.UIThread.RunJobs();
        deferred.Should().BeGreaterThan(0);
        box.TextChanged -= OnTextChanged;
        box.Text = "three";
        Dispatcher.UIThread.RunJobs();
        values.Should().Equal("one", "two");

        void OnTextChanged(object? sender, EventArgs e) => values.Add(box.Text);
    }

    [AvaloniaTest]
    public void Editable_combo_should_notify_text_then_the_matching_index_only_on_programmatic_assignment()
    {
        TextChangedComboBox combo = new() { IsEditable = true, ItemsSource = new[] { "parent", "other" } };
        List<(string Event, int Index)> events = [];
        Window host = new() { Width = 300, Height = 100, Content = combo };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            combo.TextChanged += (_, _) => events.Add(("Text", combo.SelectedIndex));
            combo.SelectedIndexChanged += (_, _) => events.Add(("Index", combo.SelectedIndex));

            combo.Text = "parent";
            combo.Text = "parent";
            Dispatcher.UIThread.RunJobs();
            events.Should().Equal(("Text", -1), ("Text", 0), ("Index", 0));

            events.Clear();
            combo.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            events.Should().ContainSingle(entry => entry.Event == "Text");
            events.Clear();
            combo.Text = "custom";
            Dispatcher.UIThread.RunJobs();
            events.Should().ContainSingle(entry => entry.Event == "Text");

            TextBox editor = combo.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            events.Clear();
            host.KeyTextInput("parent");
            Dispatcher.UIThread.RunJobs();
            combo.Text.Should().Be("parent");
            events.Should().ContainSingle(entry => entry.Event == "Text");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void WinForms_text_changed_combo_box_should_raise_only_for_effective_text_changes()
    {
        TextChangedComboBox comboBox = new() { IsEditable = true };
        List<string?> values = [];
        comboBox.TextChanged += (_, _) => values.Add(comboBox.Text);

        comboBox.Text = "upstream";
        comboBox.Text = "upstream";
        comboBox.Text = "parent";

        values.Should().Equal("upstream", "parent");
    }
}
