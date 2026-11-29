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
    private static void FocusTreeNode(TreeView tree, object? node)
    {
        if (node is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (tree.TreeContainerFromItem(node) is TreeViewItem { IsEffectivelyVisible: true } row)
            {
                row.BringIntoView();
                row.Focus();
            }
        }, DispatcherPriority.Input);
    }
}
