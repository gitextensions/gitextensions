using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Returns dropdown selection to the mouse when it moves within the same row after keyboard navigation.
/// </summary>
internal abstract class ToolStripMenuInteractionHandler(bool isContextMenu) : DefaultMenuInteractionHandler(isContextMenu)
{
    private Avalonia.Point? _lastPosition;

    protected override void PointerMoved(object? sender, PointerEventArgs e)
    {
        base.PointerMoved(sender, e);
        if (e.Pointer.Type != PointerType.Mouse)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(null);
        if (_lastPosition == point.Position)
        {
            return;
        }

        _lastPosition = point.Position;
        if (!point.Properties.IsLeftButtonPressed
            && (e.Source as Visual)?.FindAncestorOfType<MenuItem>(includeSelf: true) is
                { IsTopLevel: false, IsPointerOver: true, IsEffectivelyEnabled: true, IsSelected: false } item
            && item.Parent is SelectingItemsControl { SelectedItem: MenuItem { IsFocused: true, IsSubMenuOpen: false } })
        {
            // Avalonia selects only on entry. Reuse its ancestor selection and submenu delay
            // when the pointer never left this row. Disabled rows have separate hot tracking.
            PointerEntered(sender, new RoutedEventArgs { Source = item });
        }
    }
}
