using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUI.UserControls.RevisionGrid;
using TreeNode = Avalonia.Controls.TreeViewItem;

namespace GitUI.LeftPanel;

internal sealed class LocalBranchTree : BaseRefTree
{
    private readonly IAheadBehindDataProvider? _aheadBehindDataProvider;
    private readonly IRevisionGridInfo _revisionGridInfo;

    private static readonly IReadOnlyDictionary<string, GitWorktree> EmptyWorktreeByBranch = new Dictionary<string, GitWorktree>();

    // The worktrees by the branch checked out in them, as last loaded by the Worktrees tree.
    private IReadOnlyDictionary<string, GitWorktree> _worktreeByBranch = EmptyWorktreeByBranch;

    public LocalBranchTree(TreeNode treeNode, IGitUICommandsSource uiCommands, IAheadBehindDataProvider? aheadBehindDataProvider, ICheckRefs refsSource, IRevisionGridInfo revisionGridInfo)
        : base(treeNode, uiCommands, refsSource, RefsFilter.Heads)
    {
        _aheadBehindDataProvider = aheadBehindDataProvider;
        _revisionGridInfo = revisionGridInfo;

        // The worktrees of the previous repository must not mark the branches of the next one.
        uiCommands.UICommandsChanged += (_, _) => _worktreeByBranch = EmptyWorktreeByBranch;
    }

    /// <summary>
    ///  Marks the branches checked out in a worktree other than the current one, without running git.
    /// </summary>
    /// <param name="worktreeByBranch">The worktrees by the branch checked out in them.</param>
    internal void SetWorktrees(IReadOnlyDictionary<string, GitWorktree> worktreeByBranch)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _worktreeByBranch = worktreeByBranch;
        ApplyWorktrees();
    }

    protected override void OnAttached()
    {
        base.OnAttached();

        // The tree is shown again with the branches loaded before it was hidden, without a reload.
        ApplyWorktrees();
    }

    private void ApplyWorktrees()
    {
        // Styling a hidden branch would dim it, as its node is not in the tree view.
        if (!IsAttached)
        {
            return;
        }

        foreach (LocalBranchNode node in DepthEnumerator<LocalBranchNode>())
        {
            node.UpdateWorktree(_worktreeByBranch.GetValueOrDefault(node.FullPath));
        }
    }

    protected override Nodes FillTree(IReadOnlyList<IGitRef> branches, CancellationToken token)
    {
        #region example

        // (input)
        // a-branch
        // develop/crazy-branch
        // develop/features/feat-next
        // develop/features/feat-next2
        // develop/issues/iss444
        // develop/wild-branch
        // issues/iss111
        // master
        //
        // ->
        // (output)
        // 0 a-branch
        // 0 develop/
        // 1   features/
        // 2      feat-next
        // 2      feat-next2
        // 1   issues/
        // 2      iss444
        // 1   wild-branch
        // 1   wilds/
        // 2      card
        // 0 issues/
        // 1     iss111
        // 0 master

        #endregion

        Nodes nodes = new(this);
        IReadOnlyDictionary<string, AheadBehindData>? aheadBehindData = _aheadBehindDataProvider?.GetData();
        string currentBranch = _revisionGridInfo.GetCurrentBranch();
        Dictionary<string, BaseRevisionNode> pathToNode = [];
        foreach (IGitRef branch in PrioritizedBranches(branches))
        {
            token.ThrowIfCancellationRequested();

            if (branch.ObjectId.IsZero)
            {
                throw new InvalidOperationException($"Branch '{branch.Name}' has no ObjectId.");
            }

            LocalBranchNode localBranchNode = new(this, branch.ObjectId, branch.Name, branch.Name == currentBranch, visible: true) { GitRef = branch };

            if (aheadBehindData?.TryGetValue(localBranchNode.FullPath, out AheadBehindData aheadBehind) is true)
            {
                localBranchNode.UpdateAheadBehind(aheadBehind.ToDisplay(), aheadBehind.RemoteRef);
            }

            BaseRevisionNode? parent = localBranchNode.CreateRootNode(pathToNode, (tree, parentPath) => new BranchPathNode(tree, parentPath));
            if (parent is not null)
            {
                nodes.AddNode(parent);
            }
        }

        return nodes;
    }

    protected override void PostFillTreeViewNode(bool firstTime)
    {
        // Whichever of the two trees is loaded last, the branches get the worktrees.
        ApplyWorktrees();

        if (firstTime)
        {
            TreeViewNode.IsExpanded = true;
        }

        // Skip hidden node
        if (!IsEnabled)
        {
            return;
        }

        if (OwnerControl.SelectedNode is not null)
        {
            // If there's a selected treenode, don't stomp over it
            return;
        }

        LocalBranchNode? currentBranch = Nodes.DepthEnumerator<LocalBranchNode>().FirstOrDefault(b => b.IsCurrent);
        if (currentBranch is not null)
        {
            OwnerControl.SelectTreeViewItem(currentBranch.TreeViewNode);
        }
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor(LocalBranchTree tree)
    {
        /// <summary>
        ///  Replaces the nodes like a reload does once the branches are loaded.
        /// </summary>
        public void FillTree(IReadOnlyList<IGitRef> branches, bool firstTime = true)
            => tree.GetTreeTestAccessor().ReplaceNodes(tree.FillTree(branches, CancellationToken.None), firstTime);
    }
}
