using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal sealed class NativeComboBoxInteraction : AvaloniaObject
{
    public static readonly AttachedProperty<bool> OpenOnPressProperty =
        AvaloniaProperty.RegisterAttached<NativeComboBoxInteraction, ComboBox, bool>("OpenOnPress");

    static NativeComboBoxInteraction()
    {
        InputElement.PointerPressedEvent.AddClassHandler<ComboBox>(OnPointerPressed, RoutingStrategies.Tunnel);
        InputElement.IsPointerOverProperty.Changed.AddClassHandler<ComboBoxItem>(OnItemPointerOverChanged);
        ItemsControl.ItemsSourceProperty.Changed.AddClassHandler<ComboBox>(OnItemsSourceChanged);
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((comboBox, _) =>
        {
            // Closing a native popup can detach the hovered item before it receives PointerExited.
            if (!comboBox.IsDropDownOpen)
            {
                comboBox.Classes.Remove("gitextensions-combo-row-hover");
            }
        });
    }

    public static bool GetOpenOnPress(ComboBox comboBox) => comboBox.GetValue(OpenOnPressProperty);

    public static void SetOpenOnPress(ComboBox comboBox, bool value) => comboBox.SetValue(OpenOnPressProperty, value);

    // WinForms raises Enter once. Avalonia routes GotFocus again when the popup focuses the selected
    // item and returns to the editor. Rebuilding ItemsSource on that handoff recursively restores focus.
    internal static void AddEnterHandler(ComboBox comboBox, EventHandler<FocusChangedEventArgs> handler)
    {
        comboBox.GotFocus += (_, e) =>
        {
            if (!OwnsFocusTarget(comboBox, e.OldFocusedElement))
            {
                handler(comboBox, e);
            }
        };
    }

    internal static void AddLeaveHandler(ComboBox comboBox, EventHandler<FocusChangedEventArgs> handler)
    {
        comboBox.LostFocus += (_, e) =>
        {
            if (!OwnsFocusTarget(comboBox, e.NewFocusedElement))
            {
                handler(comboBox, e);
            }
        };
    }

    // The edit belongs to the visual template. The list items have a separate popup root.
    internal static bool OwnsFocusTarget(ComboBox comboBox, IInputElement? target)
        => target is Visual visual && (visual == comboBox || comboBox.IsVisualAncestorOf(visual) || comboBox.IsLogicalAncestorOf(visual));

    private static void OnItemPointerOverChanged(ComboBoxItem item, AvaloniaPropertyChangedEventArgs change)
    {
        // Avalonia keeps the committed selection while the native list highlights only the hovered row.
        if (ItemsControl.ItemsControlFromItemContainer(item) is ComboBox comboBox && GetOpenOnPress(comboBox))
        {
            comboBox.Classes.Set("gitextensions-combo-row-hover", item.IsPointerOver);
        }
    }

    private static void OnItemsSourceChanged(ComboBox comboBox, AvaloniaPropertyChangedEventArgs change)
    {
        if (!comboBox.IsEditable || !comboBox.IsDropDownOpen || !GetOpenOnPress(comboBox))
        {
            return;
        }

        // Replacing an open list clears Avalonia's edit selection. The owner restores the text after assigning the items.
        Dispatcher.UIThread.Post(() =>
        {
            if (comboBox.IsDropDownOpen && comboBox.Text is { Length: > 0 } text && comboBox.Items.Contains(text))
            {
                comboBox.GetVisualDescendants().OfType<TextBox>()
                    .FirstOrDefault(editor => editor is { Name: "PART_EditableTextBox", IsFocused: true })?.SelectAll();
            }
        });
    }

    private static void OnPointerPressed(ComboBox comboBox, PointerPressedEventArgs args)
    {
        if (!GetOpenOnPress(comboBox) || !comboBox.IsEffectivelyEnabled || comboBox.IsDropDownOpen
            || args.GetCurrentPoint(comboBox).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || args.Source is not Visual source
            || (source != comboBox && !comboBox.IsVisualAncestorOf(source)))
        {
            return;
        }

        // The native edit selects its value on entry, then accepts caret placement and text selection.
        if (comboBox.IsEditable && source.FindAncestorOfType<TextBox>(includeSelf: true) is { Name: "PART_EditableTextBox" } editor)
        {
            if (!editor.IsFocused && editor.Focus(NavigationMethod.Pointer, args.KeyModifiers))
            {
                editor.SelectAll();
                args.Pointer.Capture(comboBox);
                args.Handled = true;
            }

            return;
        }

        // The WinForms list opens on mouse-down. Handling the press leaves Avalonia's release toggle idle.
        comboBox.Focus(NavigationMethod.Pointer, args.KeyModifiers);
        comboBox.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
        args.Handled = true;
    }
}
