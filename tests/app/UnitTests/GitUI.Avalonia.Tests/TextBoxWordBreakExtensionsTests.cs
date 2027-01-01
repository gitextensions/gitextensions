using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI;
using GitUI.CommandsDialogs.BrowseDialog;

namespace GitExtensionsTests;

[TestFixture]
public sealed class TextBoxWordBreakExtensionsTests
{
    // Path-like text: '/' and '.' are boundaries, '-' keeps a word together.
    [TestCase("src/app/Foo-bar.cs", 0, 3)]
    [TestCase("src/app/Foo-bar.cs", 3, 4)]
    [TestCase("src/app/Foo-bar.cs", 4, 7)]
    [TestCase("src/app/Foo-bar.cs", 8, 15)] // jumps over "Foo-bar" as a single word
    [TestCase("src/app/Foo-bar.cs", 16, 18)] // last word -> end of text
    // Consecutive punctuation: each character is its own stop.
    [TestCase("a/.b", 0, 1)]
    [TestCase("a/.b", 1, 2)]
    [TestCase("a/.b", 2, 3)]
    // Whitespace runs are skipped.
    [TestCase("foo  bar", 0, 5)]
    [TestCase("foo  bar", 5, 8)]
    // Parentheses are boundaries.
    [TestCase("(foo)", 0, 1)]
    [TestCase("(foo)", 1, 4)]
    // '_', '+' and '-' are word characters.
    [TestCase("a_b+c-d", 0, 7)]
    // At or past the end of the text.
    [TestCase("abc", 3, 3)]
    [TestCase("", 0, 0)]
    public void FindNextBoundary_returns_start_of_next_word(string text, int position, int expected)
    {
        TextBoxWordBreakExtensions.TestAccessor.FindNextBoundary(text, position).Should().Be(expected);
    }

    [TestCase("src/app/Foo-bar.cs", 18, 16)]
    [TestCase("src/app/Foo-bar.cs", 16, 15)]
    [TestCase("src/app/Foo-bar.cs", 7, 4)]
    [TestCase("src/app/Foo-bar.cs", 3, 0)]
    [TestCase("a/.b", 4, 3)]
    [TestCase("a/.b", 3, 2)]
    [TestCase("a/.b", 1, 0)]
    [TestCase("foo  bar", 8, 5)]
    [TestCase("foo  bar", 5, 0)]
    [TestCase("(foo)", 5, 4)]
    [TestCase("(foo)", 4, 1)]
    [TestCase("(foo)", 1, 0)]
    [TestCase("a_b+c-d", 7, 0)]
    [TestCase("abc", 0, 0)]
    [TestCase("", 0, 0)]
    public void FindPreviousBoundary_returns_start_of_current_or_previous_word(string text, int position, int expected)
    {
        TextBoxWordBreakExtensions.TestAccessor.FindPreviousBoundary(text, position).Should().Be(expected);
    }

    [TestCase("a\U0001F600b", 0, 1)]
    [TestCase("a\U0001F600b", 1, 3)]
    [TestCase("a\U0001F600b", 2, 3)]
    [TestCase("\U0001F600b", 0, 2)]
    public void FindNextBoundary_does_not_split_surrogate_pairs(string text, int position, int expected)
    {
        TextBoxWordBreakExtensions.TestAccessor.FindNextBoundary(text, position).Should().Be(expected);
    }

    [TestCase("a\U0001F600b", 4, 3)]
    [TestCase("a\U0001F600b", 3, 1)]
    [TestCase("a\U0001F600b", 2, 1)]
    [TestCase("a\U0001F600b", 1, 0)]
    public void FindPreviousBoundary_does_not_split_surrogate_pairs(string text, int position, int expected)
    {
        TextBoxWordBreakExtensions.TestAccessor.FindPreviousBoundary(text, position).Should().Be(expected);
    }

    [TestCase("a\U0001F600b", 1, 1, 3)]
    [TestCase("a\U0001F600b", 2, 1, 3)]
    [TestCase("a\U0001F600\U0001F600b", 3, 1, 5)]
    [TestCase("\U0001F600", 1, 0, 2)]
    public void GetWordAt_does_not_split_surrogate_pairs(string text, int index, int expectedStart, int expectedEnd)
    {
        TextBoxWordBreakExtensions.TestAccessor.GetWordAt(text, index).Should().Be((expectedStart, expectedEnd));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void SelectAll_then_CtrlShiftLeft_should_shrink_the_selection_and_retain_its_anchor(bool editableCombo)
    {
        Window window = new() { Width = 300, Height = 40 };
        try
        {
            TextBox editor = ShowEditor(window, editableCombo);
            editor.SelectAll();
            window.KeyPress(Key.Left, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowLeft, keySymbol: null);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((0, 4));
            window.KeyPress(Key.Right, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowRight, keySymbol: null);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((0, 11));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(Key.Left, 4)]
    [TestCase(Key.Right, 8)]
    public void CtrlArrow_without_shift_navigates_from_the_end_of_a_backward_selection(Key key, int expectedCaret)
    {
        Window window = new() { Width = 300, Height = 40 };
        try
        {
            TextBox editor = ShowEditor(window, editableCombo: false);
            editor.Text = "foo bar baz";
            editor.CaretIndex = 7;
            window.KeyPress(Key.Left, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowLeft, keySymbol: null);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((7, 4));
            window.KeyPress(key, RawInputModifiers.Control, key == Key.Left ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight, keySymbol: null);
            (editor.SelectionStart, editor.SelectionEnd, editor.CaretIndex).Should().Be((expectedCaret, expectedCaret, expectedCaret));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, "src./", 5, "src.", 4)]
    [TestCase(true, "src./", 5, "src.", 4)]
    [TestCase(false, "src/Foo-bar", 11, "src/Foo-", 8)]
    [TestCase(false, "src_Foo+bar  ", 13, "src_Foo+", 8)]
    [TestCase(false, "src_Foo", 7, "src_", 4)]
    [TestCase(false, "src.///", 7, "src.", 4)]
    [TestCase(false, "foo bar baz", 7, "foo  baz", 4)]
    [TestCase(false, "a\U0001F600b", 3, "ab", 1)]
    [TestCase(false, "foo", 0, "foo", 0)]
    public void CtrlBackspace_should_delete_one_punctuation_or_word_run(bool editableCombo, string text, int caret, string expected, int expectedCaret)
    {
        using InitializedTestForm window = new() { Width = 300, Height = 40 };
        try
        {
            TextBox editor = ShowEditor(window, editableCombo);
            editor.SelectAll();
            window.KeyTextInput(text);
            Dispatcher.UIThread.RunJobs();
            editor.Text.Should().Be(text);
            editor.CaretIndex = caret;
            editor.ClearSelection();
            window.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, keySymbol: null);
            editor.Text.Should().Be(expected);
            (editor.SelectionStart, editor.SelectionEnd, editor.CaretIndex).Should().Be((expectedCaret, expectedCaret, expectedCaret));
            if (editableCombo)
            {
                Dispatcher.UIThread.RunJobs();
                ((ComboBox)window.Content!).Text.Should().Be(expected);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void CtrlBackspace_should_respect_read_only_and_delete_only_a_backward_selection_with_undo()
    {
        using InitializedTestForm window = new() { Width = 300, Height = 40 };
        try
        {
            TextBox editor = ShowEditor(window, editableCombo: false);
            editor.CaretIndex = 11;
            editor.IsReadOnly = true;
            window.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, keySymbol: null);
            editor.Text.Should().Be("src/Foo-bar");
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((11, 11));

            editor.IsReadOnly = false;
            window.KeyPress(Key.Left, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowLeft, keySymbol: null);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((11, 4));
            window.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, keySymbol: null);
            editor.Text.Should().Be("src/");
            editor.CaretIndex.Should().Be(4);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, keySymbol: "z");
            editor.Text.Should().Be("src/Foo-bar");
            editor.CaretIndex = 11;
            editor.ClearSelection();
            window.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, keySymbol: null);
            editor.Text.Should().Be("src/Foo-");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, keySymbol: "z");
            editor.Text.Should().Be("src/Foo-bar");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Double_click_should_select_a_path_segment_and_triple_click_the_whole_text(bool editableCombo)
    {
        Window window = new() { Width = 300, Height = 40 };
        try
        {
            TextBox editor = ShowEditor(window, editableCombo);
            TextPresenter presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            Rect glyph = presenter.TextLayout.HitTestTextPosition(7);
            Point point = presenter.TranslatePoint(glyph.Center, window)!.Value;
            using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
            editor.SelectAll();
            Click(1);
            editor.SelectionStart.Should().Be(editor.SelectionEnd);
            Click(2);
            editor.SelectedText.Should().Be("Foo-bar");
            Click(3);
            editor.SelectedText.Should().Be(editor.Text);
            return;

            void Click(int clickCount)
            {
                IInputElement hit = window.InputHitTest(point) ?? throw new InvalidOperationException("The editor is not hit-testable.");
                PointerPointProperties pressed = new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                PointerPointProperties released = new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                ulong timestamp = (ulong)clickCount * 70;
                pointer.Capture(hit);
                hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, window, point, timestamp, pressed, KeyModifiers.None, clickCount));
                IInputElement source = pointer.Captured ?? hit;
                source.RaiseEvent(new PointerReleasedEventArgs(source, pointer, window, point, timestamp + 10, released, KeyModifiers.None, MouseButton.Left));
                pointer.Capture(null);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void CtrlArrow_should_leave_masked_and_rich_edit_controls_to_their_native_handlers()
    {
        using FormChangeLog form = new();
        TextBox richEdit = form.FindControl<TextBox>("ChangeLog")!;
        TextBox password = new() { PasswordChar = '*' };
        TextBox plain = new();
        Window window = new() { Content = new StackPanel { Children = { password, plain } } };
        try
        {
            window.Show();
            form.Show();
            CheckNavigation(plain, KeyModifiers.Control, expectedCaret: 3);
            CheckNavigation(plain, KeyModifiers.Control | KeyModifiers.Alt, expectedCaret: 0);
            CheckNavigation(password, KeyModifiers.Control, expectedCaret: 0);
            CheckNavigation(richEdit, KeyModifiers.Control, expectedCaret: 0);
        }
        finally
        {
            window.Close();
        }

        return;

        static void CheckNavigation(TextBox input, KeyModifiers modifiers, int expectedCaret)
        {
            input.Text = "foo/bar";
            input.CaretIndex = 0;
            input.ClearSelection();
            bool? intercepted = null;
            input.AddHandler(InputElement.KeyDownEvent, ObserveNavigation, RoutingStrategies.Tunnel, handledEventsToo: true);
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right, KeyModifiers = modifiers });
            input.RemoveHandler(InputElement.KeyDownEvent, ObserveNavigation);
            intercepted.Should().Be(expectedCaret != 0);
            input.CaretIndex.Should().Be(expectedCaret);
            return;

            void ObserveNavigation(object? sender, KeyEventArgs e)
            {
                intercepted = e.Handled;
                e.Handled = true;
            }
        }
    }

    private static TextBox ShowEditor(Window window, bool editableCombo)
    {
        window.Show();
        window.Content = editableCombo ? new ComboBox { IsEditable = true } : new TextBox();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        TextBox editor = window.GetVisualDescendants().OfType<TextBox>().Single();
        editor.Focus().Should().BeTrue();
        editor.Text = "src/Foo-bar";
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return editor;
    }

    [Test]
    public void FindNextBoundary_clamps_position_past_end_of_text()
    {
        TextBoxWordBreakExtensions.TestAccessor.FindNextBoundary("abc", 999).Should().Be(3);
    }

    [Test]
    public void FindPreviousBoundary_clamps_position_past_end_of_text()
    {
        TextBoxWordBreakExtensions.TestAccessor.FindPreviousBoundary("abc", 999).Should().Be(0);
    }

    // Path-like text. Clicking anywhere in a segment selects just that segment,
    // and "Foo-bar" stays whole because '-' is a word character.
    [TestCase("src/app/Foo-bar.cs", 0, 0, 3)] // "src"
    [TestCase("src/app/Foo-bar.cs", 2, 0, 3)]
    [TestCase("src/app/Foo-bar.cs", 3, 3, 4)] // "/"
    [TestCase("src/app/Foo-bar.cs", 5, 4, 7)] // "app"
    [TestCase("src/app/Foo-bar.cs", 8, 8, 15)] // "Foo-bar"
    [TestCase("src/app/Foo-bar.cs", 11, 8, 15)] // clicking the '-' still selects "Foo-bar"
    [TestCase("src/app/Foo-bar.cs", 15, 15, 16)] // "."
    [TestCase("src/app/Foo-bar.cs", 17, 16, 18)] // "cs"
    // Consecutive punctuation: each character is its own run.
    [TestCase("a/.b", 1, 1, 2)] // "/"
    [TestCase("a/.b", 2, 2, 3)] // "."
    // Whitespace runs select as a unit.
    [TestCase("foo  bar", 1, 0, 3)] // "foo"
    [TestCase("foo  bar", 3, 3, 5)] // "  "
    [TestCase("foo  bar", 6, 5, 8)] // "bar"
    // Out of range returns an empty range at the index.
    [TestCase("abc", 3, 3, 3)]
    [TestCase("abc", -1, -1, -1)]
    [TestCase("", 0, 0, 0)]
    public void GetWordAt_selects_the_run_containing_the_index(string text, int index, int expectedStart, int expectedEnd)
    {
        TextBoxWordBreakExtensions.TestAccessor.GetWordAt(text, index).Should().Be((expectedStart, expectedEnd));
    }
}
