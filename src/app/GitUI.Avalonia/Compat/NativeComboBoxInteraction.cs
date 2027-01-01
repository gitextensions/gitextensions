using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.UserControls;

namespace GitUI.Compat;

internal sealed class NativeComboBoxInteraction : AvaloniaObject
{
    public static readonly AttachedProperty<bool> OpenOnPressProperty =
        AvaloniaProperty.RegisterAttached<NativeComboBoxInteraction, ComboBox, bool>("OpenOnPress");

    static NativeComboBoxInteraction()
    {
        InputElement.PointerPressedEvent.AddClassHandler<ComboBox>(OnPointerPressed, RoutingStrategies.Tunnel);
        InputElement.PointerReleasedEvent.AddClassHandler<ComboBox>(OnPointerReleased, RoutingStrategies.Tunnel);
        InputElement.IsPointerOverProperty.Changed.AddClassHandler<ComboBoxItem>(OnItemPointerOverChanged);
        ItemsControl.ItemsSourceProperty.Changed.AddClassHandler<ComboBox>(OnItemsSourceChanged);
        ComboBox.TextProperty.Changed.AddClassHandler<ComboBox>(OnTextChanged);
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((comboBox, _) =>
        {
            // Closing a native popup can detach the hovered item before it receives PointerExited.
            if (!comboBox.IsDropDownOpen)
            {
                comboBox.Classes.Remove("gitextensions-combo-row-hover");

                // Closing a nested dropdown can send focus past the flyout to its opener.
                if (!comboBox.IsEditable && GetOpenOnPress(comboBox) && comboBox.FindLogicalAncestorOfType<Popup>() is { } host)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (host.IsOpen && !comboBox.IsDropDownOpen && host.PlacementTarget is { IsFocused: true })
                        {
                            comboBox.Focus();
                        }
                    });
                }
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

    internal static bool HasOpenEditableDropDown(Window owner)
        => owner.GetVisualDescendants().OfType<ComboBox>().Any(comboBox => comboBox is { IsEditable: true, IsDropDownOpen: true });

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

    private static void OnTextChanged(ComboBox comboBox, AvaloniaPropertyChangedEventArgs change)
    {
        // Avalonia rematches edits to the first case-insensitive item, even after selecting an exact Git ref or Unix path.
        // CaseSensitiveComboBox corrects the index on validation so it can select the completed text.
        if (comboBox is { IsEditable: true, Text: string text, SelectedItem: string selected } and not CaseSensitiveComboBox && selected != text)
        {
            int exact = comboBox.Items.IndexOf(text);
            if (exact >= 0)
            {
                comboBox.SetCurrentValue(ComboBox.SelectedIndexProperty, exact);
            }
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
        if (comboBox.IsDropDownOpen && args.Pointer.Type == PointerType.Mouse)
        {
            GetSystemEditor(comboBox)?.SelectAll();
        }

        args.Handled = true;
    }

    private static void OnPointerReleased(ComboBox comboBox, PointerReleasedEventArgs args)
    {
        // Only the first edit press captures the combo. The native system edit keeps the initial
        // selection while held, places its caret on release and selects the value again on opening.
        if (args.Pointer.Captured != comboBox || args.InitialPressMouseButton != MouseButton.Left
            || args.Pointer.Type != PointerType.Mouse || !GetOpenOnPress(comboBox) || comboBox.IsDropDownOpen
            || GetSystemEditor(comboBox) is not { IsFocused: true, IsEffectivelyEnabled: true } editor
            || !new Rect(editor.Bounds.Size).Contains(args.GetPosition(editor)))
        {
            return;
        }

        if (editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault(part => part.Name == "PART_TextPresenter") is { } presenter)
        {
            int position = presenter.TextLayout.HitTestPoint(args.GetPosition(presenter)).TextPosition;
            editor.SetCurrentValue(TextBox.CaretIndexProperty, position);
            editor.SetCurrentValue(TextBox.SelectionStartProperty, position);
            editor.SetCurrentValue(TextBox.SelectionEndProperty, position);
        }
    }

    private static TextBox? GetSystemEditor(ComboBox comboBox)
        => comboBox.IsEditable && comboBox.Classes.Contains("gitextensions-system-combo")
            ? comboBox.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(editor => editor.Name == "PART_EditableTextBox")
            : null;
}
