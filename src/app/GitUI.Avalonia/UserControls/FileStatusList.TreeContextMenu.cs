using Avalonia.Controls;
using Avalonia.VisualTree;
using GitUI.Compat;
using GitUI.Properties;
using ToolStripItemCollection = System.Collections.IList;

namespace GitUI;

partial class FileStatusList
{
    private MenuItem _collapseAll = CreateMenuItem("C_ollapse all", Images.CollapseAll);
    private MenuItem _collapseRootFolders = CreateMenuItem("Collap_se root folders", Images.TreeCollapseAll);
    private MenuItem _expandAll = CreateMenuItem("E_xpand all", Images.ExpandAll);
    private MenuItem _selectAll = CreateMenuItem("S_elect all", Images.FileTree);
    private Separator _treeContextMenuSeparator = new() { Name = nameof(_treeContextMenuSeparator) };
    private FileTreeNode? _fileTreeContextCaret;

    private void CreateTreeContextMenuItems()
    {
        _selectAll.Click += SelectAll_Click;
        _collapseAll.Click += CollapseAll_Click;
        _expandAll.Click += ExpandAll_Click;
        _collapseRootFolders.Click += CollapseRootFolders_Click;
        ItemContextMenu.Closed += (_, _) => _fileTreeContextCaret = null;
    }

    private void InsertTreeContextMenuItems(ToolStripItemCollection items, int index)
    {
        if (items.Contains(_treeContextMenuSeparator))
        {
            return;
        }

        items.Insert(index++, _selectAll);
        items.Insert(index++, _collapseAll);
        items.Insert(index++, _expandAll);
        items.Insert(index++, _treeContextMenuSeparator);
        items.Add(_collapseRootFolders);
    }

    // Framework constraint: Avalonia assigns the header and icon separately.
    private static MenuItem CreateMenuItem(string header, Avalonia.Media.IImage image)
        => new()
        {
            Header = header,
            Icon = new Image
            {
                Width = 16,
                Height = 16,
                Source = image,
            },
        };

    private void UpdateStatusOfTreeContextMenuItems()
    {
        bool hasSubnodes = GetSelectedTreeNodes().Any(HasChildren);

        _collapseAll.IsVisible = hasSubnodes;
        _expandAll.IsVisible = hasSubnodes;
        _selectAll.IsVisible = hasSubnodes;
        _treeContextMenuSeparator.IsVisible = hasSubnodes;

        _collapseRootFolders.IsVisible = _isFileTreeMode && tvFiles.Items.Cast<FileTreeNode>().Any(node => node.IsExpanded);

        // Avalonia transfers focus to the context menu after Opening, so keep the tree's actual caret.
        Control? focused = _isFileTreeMode && tvFiles.IsKeyboardFocusWithin
            ? TopLevel.GetTopLevel(tvFiles)?.FindFocusedControl()
            : null;
        _fileTreeContextCaret = focused?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as FileTreeNode;
    }

    private void CollapseAll_Click(object? sender, EventArgs e)
    {
        foreach (object node in GetSelectedTreeNodes())
        {
            SetExpansion(node, expanded: false);
        }
    }

    private void CollapseRootFolders_Click(object? sender, EventArgs e)
    {
        FileTreeNode? caret = _fileTreeContextCaret ?? tvFiles.SelectedItem as FileTreeNode;
        if (caret?.Parent is FileTreeNode root)
        {
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            if (tvFiles.Items.Contains(root))
            {
                tvFiles.SelectedItem = root;
                FocusFileStatusRow(tvFiles, root);
            }
        }

        foreach (FileTreeNode node in tvFiles.Items.Cast<FileTreeNode>())
        {
            node.IsExpanded = false;
        }
    }

    private void ExpandAll_Click(object? sender, EventArgs e)
    {
        TreeView tree = _isFileTreeMode ? tvFiles : tvDiffFiles;
        IEnumerable<object> selectedNodes = GetSelectedTreeNodes();
        foreach (object node in selectedNodes)
        {
            ExpandAll(node);
        }

        FocusFileStatusRow(tree, selectedNodes.LastOrDefault());
    }

    private void SelectAll_Click(object? sender, EventArgs e)
    {
        TreeView tree = _isFileTreeMode ? tvFiles : tvDiffFiles;
        IEnumerable<object> selectedNodes = GetSelectedTreeNodes();
        HashSet<object> selectedItems = [];
        foreach (object node in selectedNodes)
        {
            ExpandAll(node);
            foreach (object leaf in DescendantsAndSelf(node).Where(IsFileNode))
            {
                selectedItems.Add(leaf);
            }
        }

        tree.SelectedItems?.Clear();
        foreach (object item in selectedItems)
        {
            tree.SelectedItems?.Add(item);
        }

        FocusFileStatusRow(tree, selectedNodes.LastOrDefault());
    }

    // Unlike MultiSelectTreeView's replaced set, Avalonia mutates SelectedItems in place
    // when a collapsed branch becomes the selection during a bulk operation.
    private IEnumerable<object> GetSelectedTreeNodes()
        => _isFileTreeMode
            ? [.. tvFiles.SelectedItems.Cast<object>()]
            : ShowDiffTree
                ? [.. tvDiffFiles.SelectedItems.Cast<object>()]
                : [];

    private static bool HasChildren(object node)
        => node switch
        {
            FileTreeNode fileNode => fileNode.Children.Count > 0,
            DiffTreeNode diffNode => diffNode.Children.Count > 0,
            _ => false
        };

    private static bool IsFileNode(object node)
        => node switch
        {
            FileTreeNode fileNode => fileNode.Item is not null,
            DiffTreeNode diffNode => diffNode.Item is not null,
            _ => false
        };

    private static IEnumerable<TNode> DescendantsAndSelf<TNode>(TNode node)
        where TNode : class
    {
        yield return node;
        IEnumerable<object> children = node switch
        {
            FileTreeNode fileNode => fileNode.Children,
            DiffTreeNode diffNode => diffNode.Children,
            _ => []
        };
        foreach (TNode child in children)
        {
            foreach (TNode descendant in DescendantsAndSelf(child))
            {
                yield return descendant;
            }
        }
    }

    private static void SetExpansion(object node, bool expanded)
    {
        switch (node)
        {
            case FileTreeNode fileNode:
                if (fileNode.Children.Count > 0)
                {
                    fileNode.IsExpanded = expanded;
                }

                foreach (FileTreeNode child in fileNode.Children)
                {
                    SetExpansion(child, expanded);
                }

                break;

            case DiffTreeNode diffNode:
                if (diffNode.Children.Count > 0)
                {
                    diffNode.IsExpanded = expanded;
                }

                foreach (DiffTreeNode child in diffNode.Children)
                {
                    SetExpansion(child, expanded);
                }

                break;
        }
    }
}
