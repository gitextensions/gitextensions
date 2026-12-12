using System.ComponentModel;
using System.Runtime.CompilerServices;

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
public static class TextBoxWordBreakExtensions
{
    /// <summary>
    ///  Walks the descendants of <paramref name="control"/> and enables punctuation-aware
    ///  word selection on every plain <see cref="TextBoxBase"/> (excluding
    ///  <see cref="RichTextBox"/>) and editable <see cref="ComboBox"/> found.
    /// </summary>
    /// <remarks>
    ///  After calling this, Ctrl+Left/Right and Ctrl+Shift+Left/Right stop at punctuation
    ///  rather than only at whitespace, double-click selects the run between punctuation
    ///  boundaries, and triple-click selects the entire text. Safe to call more than once
    ///  for the same control (handlers are detached before being re-attached). Called from
    ///  shared form bases such as <c>GitExtensionsFormBase</c>; individual dialogs only need
    ///  to call it themselves when they do not inherit from one.
    /// </remarks>
    public static void EnableProperWordBoundaries(this Control control)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (LicenseManager.UsageMode == LicenseUsageMode.Designtime)
        {
            return;
        }

        // RichTextBox (such as the commit message editor) is intentionally excluded: the
        // underlying RichEdit control already breaks on punctuation and selects a line on
        // triple-click, so it needs none of this and that behavior must not be overridden.
        // DropDownList combo boxes have no editable text, so they are excluded as well.
        foreach (Control textInput in control.FindDescendants()
            .Where(c => (c is ComboBox { DropDownStyle: not ComboBoxStyle.DropDownList } || c is TextBoxBase and not RichTextBox) && !IsMasked(c)))
        {
            // Detach first so it is safe to call this for both a form and a control it hosts
            // without handling the keystroke twice.
            textInput.KeyDown -= HandleKeyDown;
            textInput.MouseDown -= HandleMouseDown;
            textInput.MouseUp -= HandleMouseUp;
            textInput.Disposed -= HandleDisposed;

            textInput.KeyDown += HandleKeyDown;
            textInput.MouseDown += HandleMouseDown;
            textInput.MouseUp += HandleMouseUp;
            textInput.Disposed += HandleDisposed;

            if (textInput is TextBoxBase textBox)
            {
                // Select All from the context menu or code reaches the edit control as EM_SETSEL
                // without any key or mouse event, so observe it to keep the anchor accurate.
                HookTextBoxSelection(textBox);
            }

            if (textInput is ComboBox comboBox)
            {
                // A ComboBox's editable text lives in a separate child Win32 edit control,
                // so it needs its own double-click handling (see HookComboBoxEditControl).
                HookComboBoxEditControl(comboBox);
            }
        }
    }

    /// <summary>
    ///  Per-control state: the selection anchor (for Ctrl+Shift+Left/Right), the last double-click
    ///  time and location (for triple-click detection), and the pending selection reasserted on
    ///  mouse-up. See <see cref="WordSelectionState"/>.
    /// </summary>
    private static readonly ConditionalWeakTable<Control, WordSelectionState> _state = new();

    /// <summary>Keeps the native subclass of each editable ComboBox's child edit control alive.</summary>
    private static readonly ConditionalWeakTable<ComboBox, ComboBoxEditWindow> _comboBoxEditWindows = new();

    private static readonly ConditionalWeakTable<TextBoxBase, SelectionObserverWindow> _textBoxSelectionWindows = new();

    private sealed class WordSelectionState
    {
        public int Anchor { get; set; } = -1;
        public long LastDoubleClickTicks { get; set; }
        public Point LastDoubleClickLocation { get; set; }

        /// <summary>
        ///  The selection the current click gesture intends (caret for a single click, word for a
        ///  double-click, whole text for a triple-click), reasserted on the following mouse-up so it
        ///  wins over the native edit control's drag-extend (see <see cref="HandleMouseUp"/>).
        ///  <c>-1</c> when there is nothing to reassert.
        /// </summary>
        public int PendingStart { get; set; } = -1;
        public int PendingLength { get; set; }

        /// <summary>Mouse-down location of the pending gesture, to tell a stationary click from a drag.</summary>
        public Point PendingDownLocation { get; set; }
    }

    private static void HandleDisposed(object? sender, EventArgs e)
    {
        Control control = sender as Control ?? throw new InvalidOperationException($"{nameof(sender)} is not a Control");

        control.Disposed -= HandleDisposed;
        control.KeyDown -= HandleKeyDown;
        control.MouseDown -= HandleMouseDown;
        control.MouseUp -= HandleMouseUp;
        _state.Remove(control);

        if (control is TextBoxBase textBox)
        {
            textBox.HandleCreated -= HandleTextBoxHandleCreated;
            if (_textBoxSelectionWindows.TryGetValue(textBox, out SelectionObserverWindow? observer))
            {
                observer.ReleaseHandle();
                _textBoxSelectionWindows.Remove(textBox);
            }

            return;
        }

        if (control is not ComboBox comboBox)
        {
            return;
        }

        comboBox.HandleCreated -= HandleComboBoxHandleCreated;
        if (_comboBoxEditWindows.TryGetValue(comboBox, out ComboBoxEditWindow? editWindow))
        {
            editWindow.ReleaseHandle();
            _comboBoxEditWindows.Remove(comboBox);
        }
    }

    private static void HookTextBoxSelection(TextBoxBase textBox)
    {
        textBox.HandleCreated -= HandleTextBoxHandleCreated;
        textBox.HandleCreated += HandleTextBoxHandleCreated;

        if (textBox.IsHandleCreated)
        {
            AttachTextBoxSelectionWindow(textBox);
        }
    }

    private static void HandleTextBoxHandleCreated(object? sender, EventArgs e)
        => AttachTextBoxSelectionWindow(sender as TextBoxBase ?? throw new InvalidOperationException($"{nameof(sender)} is not a TextBoxBase"));

    private static void AttachTextBoxSelectionWindow(TextBoxBase textBox)
    {
        if (_textBoxSelectionWindows.TryGetValue(textBox, out SelectionObserverWindow? observer))
        {
            if (observer.Handle != textBox.Handle)
            {
                if (observer.Handle != IntPtr.Zero)
                {
                    observer.ReleaseHandle();
                }

                observer.AssignHandle(textBox.Handle);
            }
        }
        else
        {
            _textBoxSelectionWindows.Add(textBox, new SelectionObserverWindow(textBox, textBox.Handle));
        }
    }

    /// <summary>
    ///  The native anchor of a selection set by <c>EM_SETSEL</c> is its first parameter.
    /// </summary>
    private static void RecordSelectionAnchor(Control control, IntPtr selectionStartParameter)
    {
        int anchor = unchecked((int)(long)selectionStartParameter);
        if (anchor >= 0)
        {
            SetAnchor(control, anchor);
        }
    }

    private static void HookComboBoxEditControl(ComboBox comboBox)
    {
        comboBox.HandleCreated -= HandleComboBoxHandleCreated;
        comboBox.HandleCreated += HandleComboBoxHandleCreated;

        if (comboBox.IsHandleCreated)
        {
            AttachComboBoxEditWindow(comboBox);
        }
    }

    private static void HandleComboBoxHandleCreated(object? sender, EventArgs e)
        => AttachComboBoxEditWindow(sender as ComboBox ?? throw new InvalidOperationException($"{nameof(sender)} is not a ComboBox"));

    private static void AttachComboBoxEditWindow(ComboBox comboBox)
    {
        if (comboBox.DropDownStyle == ComboBoxStyle.DropDownList)
        {
            return;
        }

        NativeMethods.COMBOBOXINFO info = new() { cbSize = (uint)Unsafe.SizeOf<NativeMethods.COMBOBOXINFO>() };
        if (NativeMethods.GetComboBoxInfo(comboBox.Handle, ref info) != Interop.BOOL.TRUE || info.hwndEdit == IntPtr.Zero)
        {
            return;
        }

        if (_comboBoxEditWindows.TryGetValue(comboBox, out ComboBoxEditWindow? editWindow))
        {
            // The ComboBox's handle (and therefore its child edit handle) can be recreated
            // by WinForms; rebind the subclass to the new edit window when that happens.
            if (editWindow.Handle != info.hwndEdit)
            {
                if (editWindow.Handle != IntPtr.Zero)
                {
                    editWindow.ReleaseHandle();
                }

                editWindow.AssignHandle(info.hwndEdit);
            }
        }
        else
        {
            _comboBoxEditWindows.Add(comboBox, new ComboBoxEditWindow(comboBox, info.hwndEdit));
        }
    }

    private static void HandleMouseDown(object? sender, MouseEventArgs e)
    {
        // TextBoxBase suppresses the MouseDoubleClick event (StandardDoubleClick style is off),
        // but MouseDown still fires with Clicks == 2 for the second click. ComboBox is handled
        // separately via its child edit control (see ComboBoxEditWindow).
        if (sender is not TextBoxBase textBox || IsMasked(textBox))
        {
            return;
        }

        // Only the left button
        // queue a pending selection, or mouse-up would collapse an existing selection (e.g. the one
        // the context menu is about to act on).
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (e.Clicks == 2)
        {
            // The base class has already applied its default whitespace-only word selection,
            // so this replaces it with one that respects punctuation boundaries.
            (int Start, int Length) word = SelectWordAt(textBox, textBox.Text, textBox.GetCharIndexFromPosition(e.Location));
            SetPendingSelection(textBox, word.Start, word.Length, e.Location);
            RecordDoubleClick(textBox, e.Location);
        }
        else if (e.Clicks == 1 && IsTripleClick(textBox, e.Location))
        {
            textBox.SelectAll();
            SetAnchor(textBox, 0);
            SetPendingSelection(textBox, 0, textBox.TextLength, e.Location);
        }
        else if (e.Clicks == 1 && (Control.ModifierKeys & Keys.Shift) == 0)
        {
            // Plain click: remember the caret target so a native drag-extend from a stale anchor
            // (e.g. one left at 0 by a prior Select All) can be collapsed back on mouse-up.
            // Shift+click is skipped: the native control extends the selection to the click, and a
            // zero-length pending caret would collapse it back on mouse-up.
            SetPendingSelection(textBox, GetNativeCaretOrHitTest(textBox, textBox.GetCharIndexFromPosition(e.Location)), 0, e.Location);
        }
        else if (e.Clicks == 1)
        {
            // Shift+click extends natively and keeps the fixed end of the previous selection.
            SetAnchor(textBox, ResolveAnchorAfterShiftClick(textBox, textBox.GetCharIndexFromPosition(e.Location)));
        }
    }

    /// <summary>
    ///  Whether the input hides its text. Word-wise caret stops and selections would otherwise reveal
    ///  word and punctuation boundaries of the real text.
    /// </summary>
    private static bool IsMasked(Control control)
        => control is TextBox { UseSystemPasswordChar: true } or TextBox { PasswordChar: not '\0' };

    /// <summary>
    ///  By the time the managed event runs, the native control has extended the selection to the click.
    ///  The fixed end is the endpoint that is not the click position: the cached anchor when it is
    ///  still an endpoint, otherwise the endpoint farther from the hit-test index.
    /// </summary>
    private static int ResolveAnchorAfterShiftClick(Control control, int hitTestIndex)
    {
        int start = GetSelectionStart(control);
        int end = start + GetSelectionLength(control);
        int stored = GetAnchor(control);
        if (stored == start || stored == end)
        {
            return stored;
        }

        return Math.Abs(hitTestIndex - start) <= Math.Abs(hitTestIndex - end) ? end : start;
    }

    /// <summary>
    ///  The native control has already placed the caret for a plain click by the time the managed
    ///  event runs. Its hit-test index is not equivalent: it clamps to the last character when the
    ///  click is beyond the text.
    /// </summary>
    private static int GetNativeCaretOrHitTest(Control control, int hitTestIndex)
        => GetSelectionLength(control) == 0 ? GetSelectionStart(control) : hitTestIndex;

    /// <summary>
    ///  Selects the punctuation-delimited word
    ///  applied <c>[Start, Length]</c>, or <c>(-1, 0)</c> if <paramref name="index"/> is out of range.
    /// </summary>
    private static (int Start, int Length) SelectWordAt(Control control, string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return (-1, 0);
        }

        (int start, int end) = GetWordAt(text, index);
        SetSelectionStart(control, start);
        SetSelectionLength(control, end - start);
        SetAnchor(control, start);
        return (start, end - start);
    }

    private static void HandleMouseUp(object? sender, MouseEventArgs e)
    {
        // ComboBox mouse handling lives in ComboBoxEditWindow (its edit area raises no usable
        // mouse events); only plain TextBoxBase controls are handled here.
        if (sender is not TextBoxBase textBox || IsMasked(textBox))
        {
            return;
        }

        // While the button
        // anchor on any WM_MOUSEMOVE: after a double-click that grows it back to the whole
        // whitespace-delimited run, and after a Select All (anchor left at 0) it grows it to
        // [0, cursor]. Reasserting the gesture's intended selection here, on its final event,
        // makes our selection win regardless of that or any event-ordering race.
        if (TryReapplyPendingSelection(textBox, e.Location))
        {
            return;
        }

        // A click collapses the selection; the anchor is wherever the caret landed.
        if (GetSelectionLength(textBox) == 0)
        {
            SetAnchor(textBox, GetSelectionStart(textBox));
        }
    }

    private static void SetPendingSelection(Control control, int start, int length, Point downLocation)
    {
        if (start < 0)
        {
            return;
        }

        WordSelectionState state = _state.GetOrCreateValue(control);
        state.PendingStart = start;
        state.PendingLength = length;
        state.PendingDownLocation = downLocation;
    }

    /// <summary>
    ///  Reasserts the selection the current click gesture intended (unless the pointer moved far
    ///  enough since mouse-down to be a genuine drag) and consumes it. Returns whether a pending
    ///  selection was present.
    /// </summary>
    /// <remarks>
    ///  <paramref name="upLocation"/> is the mouse-up position, in the same coordinate space as the
    ///  recorded mouse-down. Beyond the drag threshold the user is drag-selecting, so the native
    ///  selection is left untouched. A plain click that placed a collapsed caret is likewise left
    ///  alone; only a selection the native drag-extend actually corrupted is restored.
    /// </remarks>
    private static bool TryReapplyPendingSelection(Control control, Point upLocation)
    {
        if (!_state.TryGetValue(control, out WordSelectionState? state) || state.PendingStart < 0)
        {
            return false;
        }

        int start = state.PendingStart;
        int length = state.PendingLength;
        Point down = state.PendingDownLocation;
        state.PendingStart = -1;

        // The pointer moved beyond the drag rectangle (centered on the mouse-down point), so the
        // user is drag-selecting; leave the native selection alone. The mouse-down point is the
        // drag anchor, so record it: a right-to-left drag would otherwise leave the anchor at its
        // default 0 and send the next Ctrl+Shift+Left/Right to the wrong end of the selection.
        if (!CenteredRectangle(down, SystemInformation.DragSize).Contains(upLocation))
        {
            SetAnchor(control, start);
            return true;
        }

        int currentStart = GetSelectionStart(control);
        int currentLength = GetSelectionLength(control);

        // A plain click intends a collapsed caret; leave the native caret where it landed (only
        // its selection would be reasserted, and there is none), just record the anchor there.
        if (length == 0 && currentLength == 0)
        {
            SetAnchor(control, currentStart);
            return true;
        }

        if (currentStart != start || currentLength != length)
        {
            SetSelectionStart(control, start);
            SetSelectionLength(control, length);
        }

        SetAnchor(control, start);
        return true;
    }

    private static void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        Control control = sender as Control ?? throw new InvalidOperationException($"{nameof(sender)} is not a Control");
        if (control is ComboBox { DropDownStyle: ComboBoxStyle.DropDownList } || IsMasked(control))
        {
            return;
        }

        // Capture the fixed end before Shift+navigation starts a selection, including
        // Ctrl+Shift+Home/End, so later word navigation preserves its direction.
        // Ctrl+Shift+Left/Right must still reach the custom handler below.
        if (e.Shift && !e.Alt && IsSelectionAnchorKey(e.KeyCode) && GetSelectionLength(control) == 0)
        {
            SetAnchor(control, GetSelectionStart(control));
        }

        if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.A)
        {
            // Select All is handled natively: anchor at the start, active end (caret) at the end.
            SetAnchor(control, 0);
            return;
        }

        if (!e.Control || e.Alt || (e.KeyCode != Keys.Left && e.KeyCode != Keys.Right))
        {
            return;
        }

        bool left = e.KeyCode == Keys.Left;
        bool extend = e.Shift;
        string text = control.Text;
        int selectionStart = GetSelectionStart(control);
        int selectionLength = GetSelectionLength(control);

        // Without Shift the native control navigates from the selection end whatever its direction
        // and the pressed key, so the active end must not be used.
        (int anchor, int caret) = extend
            ? ResolveAnchorAndCaret(control, selectionStart, selectionLength, left)
            : (selectionStart, selectionStart + selectionLength);
        int target = left ? FindPreviousBoundary(text, caret) : FindNextBoundary(text, caret);

        e.Handled = true;
        e.SuppressKeyPress = true;

        if (extend)
        {
            SetDirectionalSelection(control, anchor, target);
            SetAnchor(control, anchor);
        }
        else
        {
            SetSelectionStart(control, target);
            SetSelectionLength(control, 0);
            SetAnchor(control, target);
        }

        // Suppressing the native key handling also suppressed its scrolling of the caret into view.
        ScrollToCaret(control);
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
    ///  structure as <see cref="ControlHotkeyExtensions.EnableRemoveWordHotkey"/> but classifies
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
    ///  Works out which end of the current selection the caret sits on, so Ctrl+Shift+Arrow can
    ///  extend from the correct side. WinForms does not expose this directly.
    /// </summary>
    private static (int Anchor, int Caret) ResolveAnchorAndCaret(Control control, int selectionStart, int selectionLength, bool left)
    {
        if (selectionLength == 0)
        {
            return (selectionStart, selectionStart);
        }

        int selectionEnd = selectionStart + selectionLength;
        int stored = GetAnchor(control);
        if (stored == selectionStart)
        {
            return (selectionStart, selectionEnd);
        }

        if (stored == selectionEnd)
        {
            return (selectionEnd, selectionStart);
        }

        // No reliable anchor (e.g. a selection that did not start from a collapsed caret, such as
        // one made by Shift+click or Select All): grow outward in the direction pressed.
        return left
            ? (selectionEnd, selectionStart)
            : (selectionStart, selectionEnd);
    }

    /// <summary>
    ///  The navigation keys whose Shift+variant starts or extends a selection, so the anchor can be
    ///  captured as such a selection begins (see <see cref="HandleKeyDown"/>).
    /// </summary>
    private static bool IsSelectionAnchorKey(Keys keyCode)
        => keyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down
            or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown;

    private static int GetAnchor(Control control)
        => _state.TryGetValue(control, out WordSelectionState? state) ? state.Anchor : -1;

    private static void SetAnchor(Control control, int value)
        => _state.GetOrCreateValue(control).Anchor = value;

    private static void RecordDoubleClick(Control control, Point location)
    {
        WordSelectionState state = _state.GetOrCreateValue(control);
        state.LastDoubleClickTicks = Environment.TickCount64;
        state.LastDoubleClickLocation = location;
    }

    /// <summary>
    ///  Windows has no triple-click message, so a click that lands shortly after a double-click
    ///  and near the same spot is treated as the third click. The recorded double-click is
    ///  consumed so a further click does not re-trigger.
    /// </summary>
    private static bool IsTripleClick(Control control, Point location)
    {
        if (!_state.TryGetValue(control, out WordSelectionState? state) || state.LastDoubleClickTicks == 0)
        {
            return false;
        }

        long elapsed = Environment.TickCount64 - state.LastDoubleClickTicks;
        bool isTripleClick = elapsed >= 0
            && elapsed <= SystemInformation.DoubleClickTime
            && CenteredRectangle(state.LastDoubleClickLocation, SystemInformation.DoubleClickSize).Contains(location);

        if (isTripleClick)
        {
            state.LastDoubleClickTicks = 0;
        }

        return isTripleClick;
    }

    /// <summary>
    ///  Builds a <paramref name="size"/>-sized rectangle centered on <paramref name="center"/>, matching
    ///  the standard WinForms drag/double-click hit test (the system sizes are the full rectangle, with
    ///  the reference point at its center).
    /// </summary>
    private static Rectangle CenteredRectangle(Point center, Size size)
        => new(center.X - (size.Width / 2), center.Y - (size.Height / 2), size.Width, size.Height);

    /// <summary>
    ///  Selects from <paramref name="anchor"/> to <paramref name="caret"/> keeping the native active end
    ///  at <paramref name="caret"/>, so that a following plain Shift+Arrow extends from the right end.
    /// </summary>
    private static void SetDirectionalSelection(Control control, int anchor, int caret)
    {
        IntPtr handle = GetEditHandle(control);

        if (handle == IntPtr.Zero)
        {
            SetSelectionStart(control, Math.Min(anchor, caret));
            SetSelectionLength(control, Math.Abs(caret - anchor));
            return;
        }

        NativeMethods.SendMessageW(handle, NativeMethods.EM_SETSEL, (IntPtr)anchor, (IntPtr)caret);
    }

    private static IntPtr GetEditHandle(Control control)
        => control switch
        {
            TextBoxBase { IsHandleCreated: true } t => t.Handle,
            ComboBox cb when _comboBoxEditWindows.TryGetValue(cb, out ComboBoxEditWindow? editWindow) => editWindow.Handle,
            _ => IntPtr.Zero
        };

    private static void ScrollToCaret(Control control)
    {
        IntPtr handle = GetEditHandle(control);
        if (handle != IntPtr.Zero)
        {
            NativeMethods.SendMessageW(handle, NativeMethods.EM_SCROLLCARET);
        }
    }

    private static int GetSelectionStart(Control control)
        => control switch
        {
            TextBoxBase t => t.SelectionStart,
            ComboBox cb => cb.SelectionStart,
            _ => throw new NotSupportedException()
        };

    private static void SetSelectionStart(Control control, int value)
    {
        switch (control)
        {
            case TextBoxBase t:
                t.SelectionStart = value;
                break;
            case ComboBox cb:
                cb.SelectionStart = value;
                break;
            default:
                throw new NotSupportedException();
        }
    }

    private static int GetSelectionLength(Control control)
        => control switch
        {
            TextBoxBase t => t.SelectionLength,
            ComboBox cb => cb.SelectionLength,
            _ => throw new NotSupportedException()
        };

    private static void SetSelectionLength(Control control, int value)
    {
        switch (control)
        {
            case TextBoxBase t:
                t.SelectionLength = value;
                break;
            case ComboBox cb:
                cb.SelectionLength = value;
                break;
            default:
                throw new NotSupportedException();
        }
    }

    /// <summary>
    ///  Subclasses the child edit control of an editable <see cref="ComboBox"/> to apply
    ///  punctuation-aware word selection on double-click, which the ComboBox itself does not
    ///  surface (it has no <c>GetCharIndexFromPosition</c> and raises no usable mouse events
    ///  for its edit area).
    /// </summary>
    private sealed class ComboBoxEditWindow : NativeWindow
    {
        private readonly ComboBox _comboBox;

        public ComboBoxEditWindow(ComboBox comboBox, IntPtr editHandle)
        {
            _comboBox = comboBox;
            AssignHandle(editHandle);
        }

        protected override void WndProc(ref Message m)
        {
            // Let the edit control apply its default selection first, then refine it.
            base.WndProc(ref m);

            switch (m.Msg)
            {
                case NativeMethods.EM_SETSEL:
                {
                    RecordSelectionAnchor(_comboBox, m.WParam);
                    break;
                }

                case NativeMethods.WM_LBUTTONDBLCLK:
                {
                    (int Start, int Length) word = SelectWordAt(_comboBox, _comboBox.Text, CharIndexFromPosition(m.LParam));
                    SetPendingSelection(_comboBox, word.Start, word.Length, m.LParam.ToPoint());
                    RecordDoubleClick(_comboBox, m.LParam.ToPoint());
                    break;
                }

                case NativeMethods.WM_LBUTTONUP:
                {
                    // Reassert the click gesture's selection over the edit control's drag-extend
                    // (see HandleMouseUp).
                    TryReapplyPendingSelection(_comboBox, m.LParam.ToPoint());
                    break;
                }

                case NativeMethods.WM_LBUTTONDOWN when IsTripleClick(_comboBox, m.LParam.ToPoint()):
                {
                    _comboBox.SelectAll();
                    SetAnchor(_comboBox, 0);
                    SetPendingSelection(_comboBox, 0, _comboBox.Text.Length, m.LParam.ToPoint());
                    break;
                }

                case NativeMethods.WM_LBUTTONDOWN when (Control.ModifierKeys & Keys.Shift) == 0:
                {
                    // Plain click: remember the caret target so a native drag-extend from a stale
                    // anchor (e.g. one left at 0 by a prior Select All) is collapsed back on mouse-up.
                    // Shift+click is skipped: the edit control extends the selection to the click, and
                    // a zero-length pending caret would collapse it back on mouse-up.
                    SetPendingSelection(_comboBox, GetNativeCaretOrHitTest(_comboBox, CharIndexFromPosition(m.LParam)), 0, m.LParam.ToPoint());
                    break;
                }

                case NativeMethods.WM_LBUTTONDOWN:
                {
                    // Shift+click extends natively and keeps the fixed end of the previous selection.
                    SetAnchor(_comboBox, ResolveAnchorAfterShiftClick(_comboBox, CharIndexFromPosition(m.LParam)));
                    break;
                }
            }
        }

        /// <summary>
        ///  Maps a packed click position (an <c>m.LParam</c>, in edit-control client coordinates) to a
        ///  character index, or <c>-1</c> when the point is not over any character.
        /// </summary>
        private int CharIndexFromPosition(IntPtr packedPosition)
        {
            // Truncate without a checked conversion: the 32-bit result may arrive zero- or sign-extended.
            int result = unchecked((int)(long)NativeMethods.SendMessageW(Handle, NativeMethods.EM_CHARFROMPOS, IntPtr.Zero, packedPosition));

            // The character index is the unsigned LOWORD (0..65535); the HIWORD is the line. A whole
            // result of -1 means no character, which callers treat as "out of range". It must be
            // checked before masking, which would turn it into index 65535.
            return result == -1 ? -1 : result & 0xFFFF;
        }
    }

    /// <summary>
    ///  Observes <c>EM_SETSEL</c> sent to a text box so selections made outside the tracked key and
    ///  mouse paths (Select All from the context menu, programmatic selection) refresh the anchor.
    /// </summary>
    private sealed class SelectionObserverWindow : NativeWindow
    {
        private readonly TextBoxBase _textBox;

        public SelectionObserverWindow(TextBoxBase textBox, IntPtr handle)
        {
            _textBox = textBox;
            AssignHandle(handle);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg == NativeMethods.EM_SETSEL)
            {
                RecordSelectionAnchor(_textBox, m.WParam);
            }
        }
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

        public static void HandleKeyDown(Control control, KeyEventArgs e) =>
            TextBoxWordBreakExtensions.HandleKeyDown(control, e);
    }
#pragma warning restore S3218
}
