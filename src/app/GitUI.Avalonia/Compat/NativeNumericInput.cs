using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GitUI.Compat;

internal sealed class NativeNumericInput : AvaloniaObject
{
    public static readonly AttachedProperty<bool> FilterTypedTextProperty =
        AvaloniaProperty.RegisterAttached<NativeNumericInput, NumericUpDown, bool>("FilterTypedText");

    static NativeNumericInput()
    {
        InputElement.TextInputEvent.AddClassHandler<NumericUpDown>(OnTextInput, RoutingStrategies.Tunnel);
        InputElement.GotFocusEvent.AddClassHandler<NumericUpDown>(OnGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public static bool GetFilterTypedText(NumericUpDown control) => control.GetValue(FilterTypedTextProperty);

    public static void SetFilterTypedText(NumericUpDown control, bool value) => control.SetValue(FilterTypedTextProperty, value);

    private static void OnGotFocus(NumericUpDown control, FocusChangedEventArgs args)
    {
        // NumericUpDown selects all on entry. UpDownBase leaves a caret and lets the dialog request selection.
        if (GetFilterTypedText(control)
            && TopLevel.GetTopLevel(control)?.FocusManager?.GetFocusedElement() is TextBox { Name: "PART_TextBox" } edit
            && edit.TemplatedParent == control && edit.SelectionStart == 0 && edit.SelectionEnd == edit.Text?.Length)
        {
            int caret = args.NavigationMethod == NavigationMethod.Tab ? edit.SelectionEnd : 0;
            edit.SelectionStart = edit.SelectionEnd = caret;
        }
    }

    private static void OnTextInput(NumericUpDown control, TextInputEventArgs args)
    {
        if (!GetFilterTypedText(control) || control.TextConverter is not null || args.Text is not { Length: > 0 } text
            || args.Source is not TextBox { Name: "PART_TextBox" })
        {
            return;
        }

        // WinForms filters typed characters and validates the complete value when the edit finishes.
        NumberFormatInfo format = control.NumberFormat ?? CultureInfo.CurrentCulture.NumberFormat;
        string[] symbols = [format.NumberDecimalSeparator, format.NumberGroupSeparator, format.NegativeSign];
        int index = 0;
        while (index < text.Length)
        {
            if (char.IsDigit(text[index]))
            {
                index++;
                continue;
            }

            int length = 0;
            foreach (string symbol in symbols)
            {
                if (symbol.Length > length && text.AsSpan(index).StartsWith(symbol, StringComparison.Ordinal))
                {
                    length = symbol.Length;
                }
            }

            if (length == 0)
            {
                args.Handled = true;
                return;
            }

            index += length;
        }
    }
}
