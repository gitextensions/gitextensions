using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitUI;

/// <summary>
///  Makes Ctrl+Left/Right, Ctrl+Shift+Left/Right and double-click word selection treat
///  punctuation such as '/', ':', '.', '(' and ')' as word boundaries in plain text boxes
///  and editable combo boxes, matching the behavior of the commit message rich text box.
///  Triple-click selects the whole text.
/// </summary>
/// <remarks>
/// <para>
///  By default the Win32 edit control only breaks on whitespace, so Ctrl+Left/Right
///  jumps over whole paths or identifiers and double-click selects them whole.
/// </para>
/// <para>
///  '_', '+' and '-' are treated as word characters, matching <c>SpellCheckerHelper.IsSeparator</c>
///  used elsewhere for double-click word selection and autocomplete.
/// </para>
/// </remarks>
internal static class TextBoxWordBreakExtensions
{
    /// <summary>
    ///  Enables punctuation-aware word selection on every plain <see cref="TextBox"/>
    ///  (excluding rich text editors) and editable <see cref="ComboBox"/>.
    /// </summary>
    /// <remarks>
    ///  After calling this, Ctrl+Left/Right and Ctrl+Shift+Left/Right stop at punctuation
    ///  rather than only at whitespace, double-click selects the run between punctuation
    ///  boundaries, and triple-click selects the entire text. Called once by
    ///  <c>ApplicationForms</c> for all dialogs, including dynamically created controls.
    /// </remarks>
    internal static void EnableProperWordBoundaries()
    {
        // RichTextBox (such as the commit message editor) is intentionally excluded: the
        // WinForms RichEdit control already breaks on punctuation and selects a line on
        // triple-click, so it needs none of this and that behavior must not be overridden.
        // DropDownList combo boxes have no editable text, so they are excluded as well.
        // Avalonia registers class handlers once for both a form and a control it hosts
        // without handling the keystroke twice.
        InputElement.KeyDownEvent.AddClassHandler<TextBox>(HandleKeyDown, RoutingStrategies.Tunnel);

        // Select All from the context menu or code updates SelectionStart directly
        // without any key or mouse event, so no EM_SETSEL observer is needed.
        // A ComboBox's editable text lives in a child TextBox, so its double-click
        // reaches the same class handler as a standalone text box.
        InputElement.PointerPressedEvent.AddClassHandler<TextBox>(HandleMouseDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void HandleMouseDown(TextBox textBox, PointerPressedEventArgs e)
    {
        // Avalonia raises PointerPressed with ClickCount == 2 for the second click.
        // A triple-click selects the entire text natively.
        // Shift+click extends natively and keeps the fixed end of the previous selection.
        // Only the left button changes the word selection. Preserve an existing selection
        // the context menu is about to act on.
        if (e.ClickCount != 2 || e.GetCurrentPoint(textBox).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || !IsPlainTextBox(textBox) || textBox.Text is not { Length: > 0 } text
            || e.Pointer.Captured is not TextPresenter presenter)
        {
            return;
        }

        // The base class has already applied its default word selection,
        // so this replaces it with one that respects punctuation boundaries.
        int index = presenter.TextLayout.HitTestPoint(e.GetPosition(presenter)).CharacterHit.FirstCharacterIndex;
        SelectWordAt(textBox, text, Math.Min(index, text.Length - 1));
    }

    // The class handler also receives input from template children and rich-edit twins.
    private static bool IsPlainTextBox(TextBox textBox)
        => !IsMasked(textBox)
            && textBox is not TextboxHotkey
            && textBox.TemplatedParent is not (NumericUpDown or ComboBox { IsEditable: false })
            && !textBox.Classes.Contains("gitextensions-rich-edit");

    /// <summary>
    ///  Whether the input hides its text. Word-wise caret stops and selections would otherwise reveal
    ///  word and punctuation boundaries of the real text.
    /// </summary>
    private static bool IsMasked(Control control)
        => control is TextBox { PasswordChar: not '\0' };

    /// <summary>
    ///  Selects the punctuation-delimited word unless <paramref name="index"/> is out of range.
    /// </summary>
    private static void SelectWordAt(TextBox textBox, string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return;
        }

        (int start, int end) = GetWordAt(text, index);
        SetDirectionalSelection(textBox, start, end);
    }

    private static void HandleKeyDown(TextBox textBox, KeyEventArgs e)
    {
        // Avalonia keeps the fixed end when Shift+navigation starts a selection, including
        // Ctrl+Shift+Home/End, so later word navigation preserves its direction.
        // Ctrl+Shift+Left/Right must still reach the custom handler below.
        // Select All is handled natively: anchor at the start, active end (caret) at the end.
        if (e.Key is not (Key.Left or Key.Right)
            || (e.KeyModifiers & ~KeyModifiers.Shift) != textBox.GetPlatformSettings()?.HotkeyConfiguration.WholeWordTextActionModifiers
            || !IsPlainTextBox(textBox))
        {
            return;
        }

        bool left = e.Key == Key.Left;
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        string text = textBox.Text ?? string.Empty;

        // Without Shift the native control navigates from the selection end whatever its direction
        // and the pressed key, so the active end must not be used.
        int caret = extend ? textBox.SelectionEnd : Math.Max(textBox.SelectionStart, textBox.SelectionEnd);
        int target = left ? FindPreviousBoundary(text, caret) : FindNextBoundary(text, caret);
        e.Handled = true;

        // Suppressing the native key handling also suppressed its scrolling of the caret into view.
        SetDirectionalSelection(textBox, extend ? textBox.SelectionStart : target, target);
    }

    /// <summary>Finds the start of the word at or before <paramref name="position"/>.</summary>
    private static int FindPreviousBoundary(string text, int position)
    {
        for (int i = Math.Min(position, text.Length) - 1; i > 0; i--)
        {
            if (!IsInsideSurrogatePair(text, i) && IsWordStart(text, i))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>Finds the start of the next word after <paramref name="position"/>.</summary>
    private static int FindNextBoundary(string text, int position)
    {
        for (int i = position + 1; i < text.Length; i++)
        {
            if (!IsInsideSurrogatePair(text, i) && IsWordStart(text, i))
            {
                return i;
            }
        }

        return text.Length;
    }

    /// <summary>
    ///  Returns the <c>[Start, End)</c> range of the run of same-class characters
    ///  containing <paramref name="index"/> (the word, punctuation run or whitespace run).
    /// </summary>
    private static (int Start, int End) GetWordAt(string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return (index, index);
        }

        if (IsInsideSurrogatePair(text, index))
        {
            index--;
        }

        int type = GetCharType(text, index);

        int start = index;
        while (start > 0)
        {
            int previous = IsInsideSurrogatePair(text, start - 1) ? start - 2 : start - 1;
            if (GetCharType(text, previous) != type)
            {
                break;
            }

            start = previous;
        }

        int end = index + CodePointLength(text, index);
        while (end < text.Length && GetCharType(text, end) == type)
        {
            end += CodePointLength(text, end);
        }

        return (start, end);
    }

    /// <summary>
    ///  A boundary is a transition into a non-whitespace character class. This uses the same
    ///  structure as <c>ControlHotkeyExtensions.EnableRemoveWordHotkey</c> but classifies
    ///  <c>_</c>, <c>+</c> and <c>-</c> as word characters (see <see cref="GetCharType"/>), so that
    ///  navigation treats identifiers such as <c>foo_bar</c> as a single word.
    /// </summary>
    private static bool IsWordStart(string text, int index)
    {
        int current = GetCharType(text, index);
        int previousIndex = IsInsideSurrogatePair(text, index - 1) ? index - 2 : index - 1;
        return current != ' ' && current != GetCharType(text, previousIndex);
    }

    /// <summary>Whether <paramref name="index"/> addresses the low surrogate of a valid surrogate pair.</summary>
    private static bool IsInsideSurrogatePair(string text, int index)
        => index > 0 && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]);

    private static int CodePointLength(string text, int index)
        => char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;

    private static int GetCharType(string text, int index)
    {
        if (char.IsLetterOrDigit(text, index) || text[index] is '_' or '+' or '-')
        {
            return 'w';
        }

        if (char.IsWhiteSpace(text, index))
        {
            return ' ';
        }

        // Each distinct punctuation character is its own class so Ctrl+Left/Right stops
        // between e.g. ')' and ':' as well as at letters. A surrogate pair is one code point.
        return CodePointLength(text, index) == 2 ? char.ConvertToUtf32(text, index) : text[index];
    }

    /// <summary>
    ///  Selects from <paramref name="anchor"/> to <paramref name="caret"/> keeping the native active end
    ///  at <paramref name="caret"/>, so that a following plain Shift+Arrow extends from the right end.
    /// </summary>
    private static void SetDirectionalSelection(TextBox textBox, int anchor, int caret)
    {
        // Setting the Avalonia caret scrolls it into view and collapses the selection.
        textBox.SetCurrentValue(TextBox.CaretIndexProperty, caret);
        textBox.SetCurrentValue(TextBox.SelectionStartProperty, anchor);
        textBox.SetCurrentValue(TextBox.SelectionEndProperty, caret);
    }

#pragma warning disable S3218 // TestAccessor
    internal static class TestAccessor
    {
        public static int FindPreviousBoundary(string text, int position) =>
            TextBoxWordBreakExtensions.FindPreviousBoundary(text, position);

        public static int FindNextBoundary(string text, int position) =>
            TextBoxWordBreakExtensions.FindNextBoundary(text, position);

        public static (int Start, int End) GetWordAt(string text, int index) =>
            TextBoxWordBreakExtensions.GetWordAt(text, index);
    }
#pragma warning restore S3218
}
