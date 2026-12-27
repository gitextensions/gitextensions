using Avalonia.Controls;
using Avalonia.Threading;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations.Xliff;
using GitUI.Compat;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using TreeNode = Avalonia.Controls.TreeViewItem;

namespace GitUI.LeftPanel;

internal enum RepoTreeKind
{
    Branches,
    Remotes,
    Worktrees,
    Tags,
    Submodules,
    Stashes,
}

[LocalizableProperties]
internal abstract class Tree : NodeBase, IDisposable
{
    // Long enough for the revision grid to be painted first, short enough not to wait for the revision details,
    // the diff and the file list, which can keep the UI thread from being idle for seconds after a refresh.
    private static readonly TimeSpan _maxWaitForIdle = TimeSpan.FromMilliseconds(300);

    private readonly IGitUICommandsSource _uiCommandsSource;

    // The previewer constructs repository trees without the runtime ThreadHelper bootstrap.
    private readonly ExclusiveTaskRunner _reloadTaskRunner = Design.IsDesignMode
        ? new ExclusiveTaskRunner(new TaskManager(new JoinableTaskContext()))
        : ThreadHelper.CreateExclusiveTaskRunner();
    private bool _firstReloadNodesSinceModuleChanged = true;
    protected TaskCompletionSource LoadingCompleted = new();

    protected Tree(TreeNode treeNode, IGitUICommandsSource uiCommands)
        : base(treeNode)
    {
        _uiCommandsSource = uiCommands;

        uiCommands.UICommandsChanged += (a, e) =>
        {
            // When GitModule has changed, clear selected node
            // Framework constraint: RepoObjectsTree clears the selection of every tree inside its
            // selection-notification boundary, which Avalonia raises on the owning TreeView.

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

    public RepoTreeKind Kind => this switch
    {
        LocalBranchTree => RepoTreeKind.Branches,
        RemoteBranchTree => RepoTreeKind.Remotes,
        WorktreeTree => RepoTreeKind.Worktrees,
        TagTree => RepoTreeKind.Tags,
        SubmoduleTree => RepoTreeKind.Submodules,
        StashTree => RepoTreeKind.Stashes,
        _ => throw new NotSupportedException(GetType().Name),
    };

    internal RepoObjectsTree OwnerControl { get; init; } = null!;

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

    public int PositionIndex
    {
        get => Owner.GetTreePosition(Kind);
        set => Owner.SetTreePosition(Kind, value);
    }

    public bool IsEnabled
    {
        get => Owner.GetTreeVisibility(Kind);
        set => Owner.SetTreeVisibility(Kind, value);
    }

    public void Attached()
    {
        if (!IsAttached)
        {
            IsAttached = true;
            OnAttached();
        }
    }

    protected virtual void OnAttached()
    {
    }

    public void Detached()
    {
        if (IsAttached)
        {
            _reloadTaskRunner.CancelCurrent();
            IsAttached = false;
            OnDetached();
        }
    }

    protected virtual void OnDetached()
    {
    }

    public void ClearTree()
    {
        Nodes.Clear();
        TreeViewNode.Items.Clear();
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
    protected JoinableTask ReloadNodesDetached(
        Func<Func<RefsFilter, IReadOnlyList<IGitRef>>?, CancellationToken, Task<Nodes>> loadNodesTask,
        Func<RefsFilter, IReadOnlyList<IGitRef>>? getRefs)
        => _reloadTaskRunner.RunDetached(async cancellationToken =>
        {
            if (!IsAttached)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // A cancelled native reload can finish after its replacement starts.
            TaskCompletionSource loadingCompleted = new();
            LoadingCompleted = loadingCompleted;
            try
            {
                IGitModule module = Module;

                // Module is invalid in Dashboard
                Nodes newNodes = module.IsValidGitWorkingDir()
                    ? await loadNodesTask(getRefs, cancellationToken)
                    : new Nodes(tree: null);

                // The nodes are added to the tree view in one go, which can take seconds for thousands of refs.
                // Posted messages, like the continuation of this task, are handled before painting, so wait for
                // the UI thread to be idle (for a short while at most) to let the rest of the window
                // (e.g. the revision grid) be painted first.
                await WaitForIdleAsync(cancellationToken);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Check again after switch to main thread
                    if (!IsAttached || !ReferenceEquals(LoadingCompleted, loadingCompleted) || !ReferenceEquals(Module, module))
                    {
                        return;
                    }

                    // Avalonia routes selection changes through the owning tree;
                    // preserve the native IgnoreSelectionChangedEvent rebuild boundary.
                    OwnerControl.UpdateNodes(() =>
                    {
                        OnNodesReplacing();

                        // remember multi-selected nodes
                        TreeSelectionState selected = OwnerControl.CaptureSelectionState(this);
                        Nodes.Clear();
                        Nodes.AddNodes(newNodes);
                        FillTreeViewNode(originalSelectedNodeFullNamePath: null, _firstReloadNodesSinceModuleChanged);

                        // re-apply multi-selection
                        OwnerControl.RestoreSelectionState(this, selected);
                        ExpandPathToSelectedNode();
                        _firstReloadNodesSinceModuleChanged = false;
                    });
                });
            }
            finally
            {
                loadingCompleted.TrySetResult();
            }
        });

    /// <summary>
    ///  Completes when the UI thread has no more messages to handle, i.e. after the pending painting is done,
    ///  or after <see cref="_maxWaitForIdle"/> at most.
    /// </summary>
    /// <param name="cancellationToken">The token to cancel waiting.</param>
    private static async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        // The idle priority is not processed without a message loop, like in unit tests.
        if (Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
        {
            return;
        }

        // Cancel the pending Avalonia idle callback when the timeout wins.
        using CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(_maxWaitForIdle);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, idle.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The grid has had its opportunity to paint.
        }
    }

    private void FillTreeViewNode(string? originalSelectedNodeFullNamePath, bool firstTime)
    {
        _ = originalSelectedNodeFullNamePath;
        Nodes.FillTreeViewNode(TreeViewNode);
        OwnerControl.ApplyRoots();

        PostFillTreeViewNode(firstTime);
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
        if (TreeViewNode.Items.Count == 0)
        {
            return;
        }

        // If no selected node, just make sure that the first node is visible
        TreeView treeView = OwnerControl.treeMain;
        TreeNode? node = treeView.SelectedItem as TreeNode ?? treeView.Items.OfType<TreeNode>().FirstOrDefault();
        if (node is not null)
        {
            OwnerControl.EnsureVerticallyVisible(node);
        }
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
            Tree owner = tree;
            owner.OwnerControl.UpdateNodes(() =>
            {
                owner.OnNodesReplacing();
                TreeSelectionState selected = owner.OwnerControl.CaptureSelectionState(owner);
                owner.Nodes.Clear();
                owner.Nodes.AddNodes(newNodes);
                owner.FillTreeViewNode(originalSelectedNodeFullNamePath: null, firstTime);
                owner.OwnerControl.RestoreSelectionState(owner, selected);
            });
        }
    }
}
