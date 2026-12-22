using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.UserControls.RevisionGrid;
using Microsoft.VisualStudio.Threading;

namespace GitUI.LeftPanel;

internal abstract class BaseRefTree : BaseRevisionTree
{
    // Retains the list of currently loaded refs (branches/tags).
    // This is needed to apply filtering without reloading the data.
    protected IReadOnlyList<IGitRef>? _loadedRefs;

    protected readonly RefsFilter _refsFilter;

    protected BaseRefTree(TreeNode treeNode, IGitUICommandsSource uiCommands, ICheckRefs refsSource, RefsFilter filter)
        : base(treeNode, uiCommands, refsSource)
    {
        _refsFilter = filter;
    }

    protected override void OnAttached()
    {
        _loadedRefs = null;
        base.OnAttached();
    }

    private async Task<Nodes> LoadNodesAsync(Func<RefsFilter, IReadOnlyList<IGitRef>>? getRefs, CancellationToken token)
    {
        await TaskScheduler.Default;
        token.ThrowIfCancellationRequested();

        await PreloadAsync(token);
        token.ThrowIfCancellationRequested();

        if (_loadedRefs is null)
        {
            if (getRefs is null)
            {
                throw new InvalidOperationException("getRefs is required when refs have not been loaded yet.");
            }

            _loadedRefs = getRefs(_refsFilter);
            token.ThrowIfCancellationRequested();
        }

        return FillTree(_loadedRefs, token);
    }

    /// <summary>
    /// Optional async preload hook running on a background thread before refs are read.
    /// Used to fetch data like remotes without blocking the UI thread.
    /// </summary>
    protected virtual Task PreloadAsync(CancellationToken token) => Task.CompletedTask;

    protected abstract Nodes FillTree(IReadOnlyList<IGitRef> branches, CancellationToken token);

    /// <summary>
    /// Requests (from FormBrowse) to refresh the data tree and to apply filtering, if necessary.
    /// </summary>
    /// <param name="getRefs">Function to get refs.</param>
    internal void Refresh(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        if (!IsAttached)
        {
            return;
        }

        // Since the commits of some branches or tags could have been filtered or not been loaded,
        // we need to iterate over the list and rebind the tree.
        RefreshInternal(getRefs);
    }

    /// <summary>
    /// Requests to refresh the data tree and to apply filtering, if necessary.
    /// </summary>
    protected internal void RefreshInternal(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        // Break the local cache to ensure the data is requeried to reflect the required sort order.
        _loadedRefs = null;

        ReloadNodesDetached(LoadNodesAsync, getRefs);
    }

    internal override void UpdateVisibility()
    {
        if (!IsAttached)
        {
            return;
        }

        base.UpdateVisibility();
    }

    protected IEnumerable<IGitRef> PrioritizedBranches(IReadOnlyList<IGitRef> branches)
    {
        return OrderByPriority(branches, node => node.LocalName, AppSettings.PrioritizedBranchNames);
    }

    protected IEnumerable<RemoteRepoNode> PrioritizedRemotes(IReadOnlyList<RemoteRepoNode> remotes)
    {
        return OrderByPriority(remotes.OrderBy(node => node.FullPath).ToList(), node => node.FullPath, AppSettings.PrioritizedRemoteNames);
    }

    /// <summary>
    /// Order the items (e.g. refs, remotes) by the priorities according to the regexes
    /// </summary>
    /// <typeparam name="T">The type to prioritize, e.g. IGitRef.</typeparam>
    /// <param name="items">The items to prioritize.</param>
    /// <param name="keySelector">Function in T to get the sort key.</param>
    /// <param name="regexList">String with the priority regexes separated by semicolon.</param>
    /// <returns>The resorted items.</returns>
    private static IEnumerable<T> OrderByPriority<T>(IReadOnlyList<T> items, Func<T, string> keySelector, string regexList) where T : class
    {
        IReadOnlyDictionary<T, int> priorityByNode = items.GetPriorityMapping(keySelector, regexList);

        // Order by the sort match, with no match last as int.Max
        return items.OrderBy(node => priorityByNode.GetValueOrDefault(node, int.MaxValue));
    }
}
