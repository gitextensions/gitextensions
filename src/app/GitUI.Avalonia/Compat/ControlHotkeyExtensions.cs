using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitUI;

internal static class ControlHotkeyExtensions
{
    /// <summary>
    /// Properly handle Ctrl + Backspace by removing the last word before the cursor.
    /// </summary>
    /// <remarks>
    /// By default Avalonia treats adjacent punctuation as a single word.
    /// </remarks>
    public static void EnableRemoveWordHotkey(this Control control)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (Design.IsDesignMode)
        {
            return;
        }

        // Template editors such as the editable ComboBox's TextBox do not exist at initialization.
        control.AddHandler(InputElement.KeyDownEvent, HandleKeyDown, RoutingStrategies.Tunnel);
    }

    private static void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && e.Source is TextBox { IsReadOnly: false } textBox
            && e.KeyModifiers == textBox.GetPlatformSettings()?.HotkeyConfiguration.WholeWordTextActionModifiers
            && textBox is not TextboxHotkey
            && textBox.TemplatedParent is not (NumericUpDown or ComboBox { IsEditable: false })
            && textBox.SelectionStart == textBox.SelectionEnd)
        {
            int selectionStart = textBox.SelectionStart;
            int previousBreak = FindPreviousBreak(textBox.Text ?? string.Empty, selectionStart);
            if (previousBreak >= 0)
            {
                // Avalonia deletes the selected range in the same key event, preserving undo and redo.
                textBox.SetCurrentValue(TextBox.SelectionStartProperty, previousBreak);
                textBox.SetCurrentValue(TextBox.SelectionEndProperty, selectionStart);
            }
        }

        static int FindPreviousBreak(string value, int position)
        {
            for (int i = position - 1; i >= 0; i--)
            {
                if (i == 0)
                {
                    return i;
                }

                // The Avalonia edit must keep both halves of a supplementary character together.
                if (char.IsSurrogatePair(value, i - 1))
                {
                    continue;
                }

                int previousType = GetCharType(i > 1 && char.IsSurrogatePair(value, i - 2) ? i - 2 : i - 1);
                int currentType = GetCharType(i);
                if (previousType != currentType && currentType != ' ')
                {
                    return i;
                }
            }

            return -1;

            int GetCharType(int index)
            {
                if (char.IsLetterOrDigit(value, index))
                {
                    return 'w';
                }

                if (char.IsWhiteSpace(value, index))
                {
                    return ' ';
                }

                return char.IsSurrogatePair(value, index) ? char.ConvertToUtf32(value, index) : value[index];
            }
        }
    }
}
