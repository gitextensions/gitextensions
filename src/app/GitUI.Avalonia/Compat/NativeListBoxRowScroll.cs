using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitUI.Compat;

internal static class NativeListBoxRowScroll
{
    internal static void ScrollIntoView(ListBox list, object item)
    {
        list.ScrollIntoView(item);
        Dispatcher.UIThread.Post(AlignFirstRow, DispatcherPriority.Loaded);

        void AlignFirstRow()
        {
            if (list.ContainerFromItem(item) is not ListBoxItem row
                || row.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport
                || viewport.FindAncestorOfType<ScrollViewer>() is not { } scroll
                || row.TranslatePoint(default, viewport) is not Avalonia.Point position
                || row.Bounds.Height <= 0 || viewport.Bounds.Height < row.Bounds.Height)
            {
                return;
            }

            // WinForms keeps the first displayed row whole when revealing an item.
            // Use the realized row so the viewport follows the active font and scale.
            double rowHeight = row.Bounds.Height;
            double completeRowsAbove = Math.Floor((viewport.Bounds.Height - rowHeight) / rowHeight);
            double rowsAbove = Math.Clamp(Math.Ceiling((position.Y / rowHeight) - 0.000001), 0, completeRowsAbove);
            double offset = Math.Clamp(scroll.Offset.Y + position.Y - (rowsAbove * rowHeight), 0, scroll.ScrollBarMaximum.Y);
            scroll.Offset = new Vector(scroll.Offset.X, offset);
        }
    }
}
