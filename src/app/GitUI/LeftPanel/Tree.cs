using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;

namespace GitUI.LeftPanel;

internal abstract class Tree : NodeBase, IDisposable
{
    // Long enough for the revision grid to be painted first, short enough not to wait for the revision details,
    // the diff and the file list, which can keep the UI thread from being idle for seconds after a refresh.
    private static readonly TimeSpan _maxWaitForIdle = TimeSpan.FromMilliseconds(300);

    private readonly IGitUICommandsSource _uiCommandsSource;
    private readonly ExclusiveTaskRunner _reloadTaskRunner = ThreadHelper.CreateExclusiveTaskRunner();
    private bool _firstReloadNodesSinceModuleChanged = true;
    protected TaskCompletionSource LoadingCompleted = new();

    protected Tree(TreeNode treeNode, IGitUICommandsSource uiCommands)
        : base(treeNode)
    {
        _uiCommandsSource = uiCommands;

        uiCommands.UICommandsChanged += (a, e) =>
        {
            // When GitModule has changed, clear selected node
            if (TreeViewNode?.TreeView is not null)
            {
                TreeViewNode.TreeView.SelectedNode = null;
            }

            // Certain operations need to happen the first time after we change modules. For example,
            // we don't want to use the expanded/collapsed state of existing nodes in the tree, but at
            // the same time, we don't want to remove them from the tree as this is visible to the user,
            // as well as less efficient.
            _firstReloadNodesSinceModuleChanged = true;
        };
    }

    public virtual void Dispose()
    {
        Detached();
        _reloadTaskRunner.Dispose();
    }

    public IGitUICommands UICommands => _uiCommandsSource.UICommands;

    /// <summary>
    /// A flag to indicate that node SelectionChanged event is not user-originated and
    /// must not trigger the event handling sequence.
    /// </summary>
    public bool IgnoreSelectionChangedEvent { get; set; }
    protected IGitModule Module => UICommands.Module;

    /// <summary>
    /// Flag if this tree is enabled or invisible.
    /// </summary>
    protected bool IsAttached { get; private set; }

    public void Attached()
    {
        IsAttached = true;
        OnAttached();
    }

    protected virtual void OnAttached()
    {
    }

    public void Detached()
    {
        _reloadTaskRunner.CancelCurrent();
        IsAttached = false;
        OnDetached();
    }

    protected virtual void OnDetached()
    {
    }

    /// <summary>
    ///  Removes the displayed nodes before switching repositories.
    /// </summary>
    public virtual void ClearTree()
    {
        TreeViewNode.Nodes.Clear();
    }

    public IEnumerable<TNode> DepthEnumerator<TNode>() where TNode : NodeBase
        => Nodes.DepthEnumerator<TNode>();

    internal IEnumerable<NodeBase> GetNodesAndSelf()
        => DepthEnumerator<NodeBase>().Prepend(this);

    internal IEnumerable<NodeBase> GetSelectedNodes()
        => GetNodesAndSelf().Where(node => node.IsSelected);

    // Invoke from child class to reload nodes for the current Tree. Clears Nodes, invokes
    // input async function that should populate Nodes, then fills the tree view with its contents,
    // making sure to disable/enable the control.
    protected JoinableTask ReloadNodesDetached(Func<Func<RefsFilter, IReadOnlyList<IGitRef>>?, CancellationToken, Task<Nodes>> loadNodesTask, Func<RefsFilter, IReadOnlyList<IGitRef>>? getRefs)
    {
        TreeView? treeView = TreeViewNode.TreeView;

        return _reloadTaskRunner.RunDetached(async cancellationToken =>
        {
            if (treeView is null || !IsAttached)
            {
                return;
            }

            try
            {
                LoadingCompleted = new();

                // Module is invalid in Dashboard
                Nodes newNodes = Module.IsValidGitWorkingDir() ? await loadNodesTask(getRefs, cancellationToken) : new(tree: null);

                await treeView.SwitchToMainThreadAsync(cancellationToken);

                // The nodes are added to the tree view in one go, which can take seconds for thousands of refs.
                // Posted messages, like the continuation of this task, are handled before painting, so wait for
                // the UI thread to be idle (for a short while at most) to let the rest of the window
                // (e.g. the revision grid) be painted first.
                await WaitForIdleAsync(cancellationToken);

                // Check again after switch to main thread
                treeView = TreeViewNode.TreeView;

                if (treeView is null || !IsAttached)
                {
                    return;
                }

                OnNodesReplacing();

                // remember multi-selected nodes
                HashSet<int> multiSelected = [.. GetSelectedNodes().Select(node => node.GetHashCode())];

                Nodes.Clear();
                Nodes.AddNodes(newNodes);

                // re-apply multi-selection
                if (multiSelected.Count > 0)
                {
                    foreach (NodeBase node in GetNodesAndSelf().Where(node => multiSelected.Contains(node.GetHashCode())))
                    {
                        node.IsSelected = true;
                    }
                }

                try
                {
                    string? originalSelectedNodeFullNamePath = treeView.SelectedNode?.GetFullNamePath();

                    treeView.BeginUpdate();
                    IgnoreSelectionChangedEvent = true;
                    FillTreeViewNode(originalSelectedNodeFullNamePath, _firstReloadNodesSinceModuleChanged);
                }
                finally
                {
                    IgnoreSelectionChangedEvent = false;
                    treeView.EndUpdate();
                    ExpandPathToSelectedNode();
                    _firstReloadNodesSinceModuleChanged = false;
                }
            }
            finally
            {
                LoadingCompleted.TrySetResult();
            }
        });
    }

    /// <summary>
    ///  Completes when the UI thread has no more messages to handle, i.e. after the pending painting is done,
    ///  or after <see cref="_maxWaitForIdle"/> at most.
    /// </summary>
    /// <param name="cancellationToken">The token to cancel waiting.</param>
    private static async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        // Application.Idle is not raised without a message loop, like in unit tests.
        if (!Application.MessageLoop)
        {
            return;
        }

        TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Application.Idle += OnIdle;

        try
        {
            using (cancellationToken.Register(() => idle.TrySetCanceled(cancellationToken)))
            {
                await Task.WhenAny(idle.Task, Task.Delay(_maxWaitForIdle, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            Application.Idle -= OnIdle;
        }

        return;

        void OnIdle(object? sender, EventArgs e) => idle.TrySetResult();
    }

    private void FillTreeViewNode(string? originalSelectedNodeFullNamePath, bool firstTime)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        HashSet<string> expandedNodesState = firstTime ? [] : TreeViewNode.GetExpandedNodesState();
        Nodes.FillTreeViewNode(TreeViewNode);

        TreeNode? selectedNode = TreeViewNode.TreeView!.SelectedNode;

        if (originalSelectedNodeFullNamePath != selectedNode?.GetFullNamePath()
            && TreeViewNode.GetNodeFromPath(originalSelectedNodeFullNamePath) is { } node)
        {
            TreeViewNode.TreeView.SelectedNode = node.Tag is not BaseRevisionNode branchNode || branchNode.Visible
                ? node
                : null;
        }

        PostFillTreeViewNode(firstTime);

        TreeViewNode.RestoreExpandedNodesState(expandedNodesState);
    }

    // Called on the UI thread when the reloaded nodes are about to replace Nodes, while the TreeView still shows the old ones.
    // A good place to remember state of the old nodes that PostFillTreeViewNode restores.
    protected virtual void OnNodesReplacing()
    {
    }

    // Called after the TreeView has been populated from Nodes. A good place to update properties
    // of the TreeViewNode, such as it's name (TreeViewNode.Text), Expand/Collapse state, and
    // to set selected node (TreeViewNode.TreeView.SelectedNode).
    protected virtual void PostFillTreeViewNode(bool firstTime)
    {
    }

    private void ExpandPathToSelectedNode()
    {
        if (TreeViewNode.TreeView!.Nodes.Count == 0)
        {
            return;
        }

        // If no selected node, just make sure that the first node is visible
        TreeNode node = TreeViewNode.TreeView.SelectedNode ?? TreeViewNode.TreeView.Nodes[0];
        node.EnsureVerticallyVisible();
    }

    // Not named GetTestAccessor, which derived trees use for their own.
    internal TreeTestAccessor GetTreeTestAccessor()
        => new(this);

    internal readonly struct TreeTestAccessor(Tree tree)
    {
        /// <summary>
        ///  Replaces the nodes like <see cref="ReloadNodesDetached"/> does once they are loaded.
        /// </summary>
        public void ReplaceNodes(Nodes newNodes, bool firstTime)
        {
            tree.OnNodesReplacing();
            tree.Nodes.Clear();
            tree.Nodes.AddNodes(newNodes);
            tree.FillTreeViewNode(tree.TreeViewNode.TreeView?.SelectedNode?.GetFullNamePath(), firstTime);
        }
    }
}
