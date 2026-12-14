using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal sealed class NativeComboBoxInteraction : AvaloniaObject
{
    public static readonly AttachedProperty<bool> OpenOnPressProperty =
        AvaloniaProperty.RegisterAttached<NativeComboBoxInteraction, ComboBox, bool>("OpenOnPress");

    static NativeComboBoxInteraction()
    {
        InputElement.PointerPressedEvent.AddClassHandler<ComboBox>(OnPointerPressed, RoutingStrategies.Tunnel);
    }

    public static bool GetOpenOnPress(ComboBox comboBox) => comboBox.GetValue(OpenOnPressProperty);

    public static void SetOpenOnPress(ComboBox comboBox, bool value) => comboBox.SetValue(OpenOnPressProperty, value);

    private static void OnPointerPressed(ComboBox comboBox, PointerPressedEventArgs args)
    {
        if (!GetOpenOnPress(comboBox) || !comboBox.IsEffectivelyEnabled || comboBox.IsDropDownOpen
            || args.GetCurrentPoint(comboBox).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || args.Source is not Visual source
            || (source != comboBox && !comboBox.IsVisualAncestorOf(source)))
        {
            return;
        }

        // The native edit remains available for caret placement and text selection.
        if (comboBox.IsEditable && source.FindAncestorOfType<TextBox>(includeSelf: true) is { Name: "PART_EditableTextBox" })
        {
            return;
        }

        // The WinForms list opens on mouse-down. Handling the press leaves Avalonia's release toggle idle.
        comboBox.Focus(NavigationMethod.Pointer, args.KeyModifiers);
        comboBox.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
        args.Handled = true;
    }
}
