using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Adapts ToolStrip command activation and mouse selection after keyboard navigation.
/// </summary>
internal abstract class ToolStripMenuInteractionHandler(bool isContextMenu) : DefaultMenuInteractionHandler(isContextMenu)
{
    private Avalonia.Point? _lastPosition;

    protected override void KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is WinFormsControls.ToolStripMenuItem { HasSubMenu: false })
        {
            // ToolStripItem.ProcessDialogKey compares the complete keyData to
            // Enter; a modified leaf Enter is not a source Click activation.
            if (e.KeyModifiers != KeyModifiers.None)
            {
                e.Handled = true;
                return;
            }

            // The framework still owns Enter's click/open and menu-close sequence.
            NativeRepositoryMenu.Activate(e.KeyModifiers, () => base.KeyDown(sender, e));
            return;
        }

        base.KeyDown(sender, e);
    }

    protected override void PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // ToolStrip reads ModifierKeys at Click, which follows release, not press.
        // The synchronous scope cannot retain a modifier on a different menu row.
        NativeRepositoryMenu.Activate(e.KeyModifiers, () => base.PointerReleased(sender, e));
    }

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
