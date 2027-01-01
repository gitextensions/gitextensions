using GitUI.UserControls.RevisionGrid;

namespace GitUI.LeftPanel;

internal abstract class BaseRevisionTree : Tree
{
    private readonly ExclusiveTaskRunner _updateTaskRunner = ThreadHelper.CreateExclusiveTaskRunner();

    protected readonly ICheckRefs _refsSource;

    public BaseRevisionTree(TreeNode treeNode, IGitUICommandsSource uiCommands, ICheckRefs refsSource)
        : base(treeNode, uiCommands)
    {
        _refsSource = refsSource;
    }

    public override void Dispose()
    {
        _updateTaskRunner.Dispose();
        base.Dispose();
    }

    protected override void OnDetached()
    {
        _updateTaskRunner.CancelCurrent();
        base.OnDetached();
    }

    internal virtual void UpdateVisibility()
    {
        TreeView? treeView = TreeViewNode.TreeView;

        if (treeView is null || !IsAttached)
        {
            return;
        }

        _updateTaskRunner.RunDetached(async cancellationToken =>
        {
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
            await LoadingCompleted.Task;
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks

            await treeView.SwitchToMainThreadAsync(cancellationToken);

            // Check again after switch to main thread
            treeView = TreeViewNode.TreeView;

            if (treeView is null || !IsAttached)
            {
                return;
            }

            List<BaseRevisionNode> changedNodes = [];
            foreach (BaseRevisionNode node in Nodes.DepthEnumerator<BaseRevisionNode>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!node.ObjectId.IsZero && node.Visible != _refsSource.Contains(node.ObjectId))
                {
                    changedNodes.Add(node);
                }
            }

            // EndUpdate costs tens of milliseconds per tree even when no node changed, which is the usual case on a refresh.
            if (changedNodes.Count == 0)
            {
                return;
            }

            // Batch style updates to avoid per-node TreeView invalidation on large ref sets.
            treeView.BeginUpdate();
            try
            {
                foreach (BaseRevisionNode node in changedNodes)
                {
                    node.Visible = !node.Visible;
                    node.ApplyStyle();
                }
            }
            finally
            {
                treeView.EndUpdate();
            }
        });
    }
}
