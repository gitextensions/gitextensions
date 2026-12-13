using Avalonia.Controls;

namespace GitUI.LeftPanel;

partial class RepoObjectsTree
{
    /// <summary>
    /// We assume tree to position indices are 0-based and sequential. In case this
    /// is no longer true, because for e.g. user has reverted to an earlier version,
    /// this function will fix the indices, attempting to maintain the existing order.
    /// </summary>
    private void FixInvalidTreeToPositionIndices()
    {
        // Sort by index, then force assign 0-based sequential indices
        RepoTreeKind[] kinds = Enum.GetValues<RepoTreeKind>();
        RepoTreeKind[] orderedKinds =
        [
            .. kinds
                .OrderBy(GetTreePosition)
                .ThenBy(kind => kind),
        ];
        for (int i = 0; i < orderedKinds.Length; i++)
        {
            SetTreePosition(orderedKinds[i], i);
        }
    }

    private Dictionary<Tree, int> GetTreeToPositionIndex()
    {
        return _rootNodes.Where(tree => tree is not BisectTree).ToDictionary(tree => tree, tree => tree.PositionIndex);
    }

    private void SaveTreeToPositionIndex(Dictionary<Tree, int> treeToPositionIndex)
    {
        foreach ((Tree tree, int position) in treeToPositionIndex)
        {
            tree.PositionIndex = position;
        }
    }

    private void ReorderTreeNode(TreeViewItem node, bool up)
    {
        // The Bisect tree is always the first one and cannot be moved, nor can another tree be moved above it.
        if (node.Tag is not Tree tree || tree is BisectTree)
        {
            return;
        }

        Dictionary<Tree, int> treeToIndex = GetTreeToPositionIndex();
        Dictionary<int, Tree> indexToTree = treeToIndex.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);

        int currIndex = treeToIndex[tree];

        // Find next visible tree to swap with, if any
        int swapIndex = currIndex;
        do
        {
            swapIndex = up ? swapIndex - 1 : swapIndex + 1;

            // If there are no visible nodes to swap with, we're done
            if (swapIndex < 0 || swapIndex >= treeToIndex.Count)
            {
                return;
            }
        }
        while (!indexToTree[swapIndex].IsEnabled);

        Tree swapWithTree = indexToTree[swapIndex];

        // Swap indices
        treeToIndex[tree] = treeToIndex[swapWithTree];
        treeToIndex[swapWithTree] = currIndex;

        // Save new indices
        SaveTreeToPositionIndex(treeToIndex);

        // Remove all trees, then show enabled ones at new indices
        ShowEnabledTrees();
        SelectTreeViewItem(tree.TreeViewNode);
    }

    public void ClearTrees()
    {
        _branchesTree?.ClearTree();
        _remotesTree?.ClearTree();
        _worktreeTree?.ClearTree();
        _tagTree?.ClearTree();
        _submoduleTree?.ClearTree();
        _stashTree?.ClearTree();
        _bisectTree?.ClearTree();
    }

    private void ShowEnabledTrees()
    {
        ApplyRoots();
    }

    private void tsbShowBranches_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Branches, tsbShowBranches.IsChecked == true);

    private void tsbShowRemotes_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Remotes, tsbShowRemotes.IsChecked == true);

    private void tsbShowWorktrees_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Worktrees, tsbShowWorktrees.IsChecked == true);

    private void tsbShowTags_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Tags, tsbShowTags.IsChecked == true);

    private void tsbShowSubmodules_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Submodules, tsbShowSubmodules.IsChecked == true);

    private void tsbShowStashes_Click(object? sender, EventArgs e)
        => ToggleTree(RepoTreeKind.Stashes, tsbShowStashes.IsChecked == true);
}
