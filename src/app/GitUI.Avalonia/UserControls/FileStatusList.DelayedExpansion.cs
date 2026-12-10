using Avalonia.Controls;
using Avalonia.Threading;

namespace GitUI;

partial class FileStatusList
{
    // Framework constraint: the expandable data node and the realized focus row are separate.
    private static void ExpandAll(object? node, TreeViewItem? focusedRow = null)
    {
        if (node is null)
        {
            return;
        }

        SetExpansion(node, expanded: true);
        focusedRow?.BringIntoView();
    }

    // Avalonia realizes the native row and restores popup focus on the dispatcher.
    private void FocusFileStatusRow(ItemsControl view, object? node, bool onlyIfViewFocused = false)
    {
        if (node is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (onlyIfViewFocused && (!view.IsFocused || !ReferenceEquals(node, GetSelectedFileStatusRow())))
            {
                return;
            }

            Control? row = view is TreeView tree ? tree.TreeContainerFromItem(node) : view.ContainerFromItem(node);
            if (row?.IsEffectivelyVisible == true)
            {
                row.BringIntoView();
                row.Focus();
            }
        }, DispatcherPriority.Input);
    }
}
