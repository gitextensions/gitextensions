using System.Buffers;
using System.Collections;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;

namespace GitUI.LeftPanel;

internal sealed class WorktreeTree(TreeNode treeNode, IGitUICommandsSource uiCommands) : Tree(treeNode, uiCommands)
{
    // Whether each folder was expanded before the reload, by directory.
    private (string MainWorktreePath, Dictionary<string, bool> Folders)? _foldersBeforeReload;

    // The worktree or folder selected before the reload, by path.
    private (bool IsFolder, string Path)? _selectedBeforeReload;

    /// <summary>
    ///  Reloads the worktree nodes.
    /// </summary>
    /// <param name="worktreesTask">
    ///  An already started fetch of the worktrees to display, shared with the revision refresh so that
    ///  <c>git worktree list</c> does not run twice; <see langword="null"/> to fetch the worktrees here.
    /// </param>
    internal void Refresh(Task<IReadOnlyList<GitWorktree>>? worktreesTask = null)
    {
        if (!IsAttached)
        {
            return;
        }

        ReloadWorktrees(worktreesTask);
    }

    // The worktrees are not loaded from refs, so there are no refs to get.
    // The shared fetch runs on the thread pool and does not need the UI thread to complete.
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
    private JoinableTask ReloadWorktrees(Task<IReadOnlyList<GitWorktree>>? worktreesTask = null)
        => ReloadNodesDetached((_, cancellationToken) => LoadNodesAsync(worktreesTask, cancellationToken), getRefs: _ => []);
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks

    public override void ClearTree()
    {
        // A worktree switch clears the displayed nodes before the next reload can read their state.
        RememberFolders();
        base.ClearTree();
    }

    protected override void OnNodesReplacing()
    {
        RememberFolders();
        _selectedBeforeReload = TreeViewNode.TreeView?.SelectedNode?.Tag switch
        {
            WorktreeNode worktree => (IsFolder: false, worktree.Worktree.Path),
            WorktreeFolderNode folder => (IsFolder: true, folder.Directory),
            _ => null
        };
    }

    /// <summary>
    ///  Remembers the folders by their path on disk, which stays the same when a refresh splits or compacts
    ///  a folder chain or changes the common prefix of the displayed paths.
    /// </summary>
    private void RememberFolders()
    {
        if (TreeViewNode.Nodes.Count > 0)
        {
            Dictionary<string, bool> folders = [];
            foreach (WorktreeFolderNode folder in DepthEnumerator<WorktreeFolderNode>())
            {
                folders[folder.Directory] = folder.TreeViewNode.IsExpanded;
            }

            _foldersBeforeReload = (GetMainWorktreePath(), folders);
        }
    }

    private void RestoreFolders()
    {
        var previous = _foldersBeforeReload;
        _foldersBeforeReload = null;

        if (previous is not { } state || Nodes.Count == 0 || state.MainWorktreePath != GetMainWorktreePath())
        {
            return;
        }

        foreach (WorktreeFolderNode folder in DepthEnumerator<WorktreeFolderNode>())
        {
            // A folder split out of an expanded chain stays expanded.
            bool expand = state.Folders.TryGetValue(folder.Directory, out bool wasExpanded)
                ? wasExpanded
                : state.Folders.Any(pair => pair.Value && IsInDirectory(pair.Key, folder.Directory));

            if (expand)
            {
                folder.TreeViewNode.Expand();
            }
            else
            {
                folder.TreeViewNode.Collapse(ignoreChildren: true);
            }
        }

        static bool IsInDirectory(string path, string directory)
            => path.Length > directory.Length
                && path[directory.Length] == Path.DirectorySeparatorChar
                && path.StartsWith(directory, StringComparison.Ordinal);
    }

    private void RestoreSelection()
    {
        if (_selectedBeforeReload is not (bool isFolder, string path) || TreeViewNode.TreeView is not { } treeView)
        {
            return;
        }

        _selectedBeforeReload = null;

        // Where the node is gone, e.g. a deleted worktree, the base tree's choice stays.
        NodeBase? node = isFolder
            ? DepthEnumerator<WorktreeFolderNode>().FirstOrDefault(folder => folder.Directory == path)
            : DepthEnumerator<WorktreeNode>().FirstOrDefault(worktree => worktree.Worktree.Path == path);
        if (node is not null && treeView.SelectedNode != node.TreeViewNode)
        {
            treeView.SelectedNode = node.TreeViewNode;
        }
    }

    private async Task<Nodes> LoadNodesAsync(Task<IReadOnlyList<GitWorktree>>? worktreesTask, CancellationToken token)
    {
        await TaskScheduler.Default;
        token.ThrowIfCancellationRequested();

        // Fetched off the UI thread so the (potentially slow) git call never blocks the UI.
        // A superseded reload must not wait for a slow shared fetch, so the await observes the token.
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
        IReadOnlyList<GitWorktree> worktrees = worktreesTask is null
            ? Module.GetWorktrees()
            : await worktreesTask.WithCancellation(token);
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks
        return FillWorktreeTree(worktrees, Module.WorkingDir, token);
    }

    private Nodes FillWorktreeTree(IReadOnlyList<GitWorktree> worktrees, string workingDir, CancellationToken token)
    {
        Nodes nodes = new(this);
        string currentWorkingDir = workingDir.TrimEnd(Path.DirectorySeparatorChar);

        // Use the main worktree's parent as the reference for relative paths.
        // Git always lists the main worktree first. Using the main worktree's parent
        // ensures linked worktrees in a sibling directory produce paths like
        // "repo.worktrees/feature-a" rather than flat names with no directory component.
        string mainWorktreePath = worktrees.Count > 0
            ? worktrees[0].Path.TrimEnd(Path.DirectorySeparatorChar)
            : currentWorkingDir;
        string parentDir = Path.GetDirectoryName(mainWorktreePath) ?? mainWorktreePath;

        List<(GitWorktree Worktree, bool IsCurrent, string RelativePath)> worktreeInfos = [];

        foreach (GitWorktree worktree in worktrees)
        {
            token.ThrowIfCancellationRequested();

            bool isCurrent = string.Equals(
                worktree.Path.TrimEnd(Path.DirectorySeparatorChar),
                currentWorkingDir,
                StringComparison.Ordinal);

            string relativePath;
            try
            {
                relativePath = Path.GetRelativePath(parentDir, worktree.Path);
            }
            catch
            {
                relativePath = worktree.Path;
            }

            worktreeInfos.Add((worktree, isCurrent, relativePath));
        }

        // Strip the common directory prefix from non-main worktrees to reduce visual noise.
        // The first worktree is always the main worktree and is excluded from prefix calculation.
        string commonPrefix = GetCommonPrefix(
            worktreeInfos.Skip(1).Select(w => w.RelativePath));

        // The remaining directories become folders, like branch folders. Folder paths use '/', the separator of BasePathNode.
        List<string[]> worktreeSegments = [];
        Dictionary<string, HashSet<string>> folderChildren = [];

        // Read once, and only where a worktree outside the common root is shown with its full path.
        Lazy<IReadOnlyList<(string Name, string Folder)>> folderVariables = new(
            () => GetFolderVariables(Environment.GetEnvironmentVariables()),
            LazyThreadSafetyMode.None);

        for (int i = 0; i < worktreeInfos.Count; i++)
        {
            (GitWorktree worktree, _, string relativePath) = worktreeInfos[i];

            // The main worktree always stays first and at the top level.
            string[] segments = i == 0 ? [relativePath] : GetPathSegments(relativePath, commonPrefix, worktree.Path, folderVariables);
            worktreeSegments.Add(segments);

            string folderPath = "";
            for (int s = 0; s < segments.Length - 1; s++)
            {
                folderPath = s == 0 ? segments[s] : $"{folderPath}/{segments[s]}";
                if (!folderChildren.TryGetValue(folderPath, out HashSet<string>? children))
                {
                    folderChildren.Add(folderPath, children = []);
                }

                // Tell folders from worktrees with the same name.
                children.Add(s < segments.Length - 2 ? $"{segments[s + 1]}/" : segments[s + 1]);
            }
        }

        Dictionary<string, WorktreeFolderNode> folders = [];

        for (int i = 0; i < worktreeInfos.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            (GitWorktree worktree, bool isCurrent, _) = worktreeInfos[i];
            string[] segments = worktreeSegments[i];

            Nodes parentNodes = nodes;
            string folderPath = "";
            string folderName = "";
            for (int s = 0; s < segments.Length - 1; s++)
            {
                folderPath = s == 0 ? segments[s] : $"{folderPath}/{segments[s]}";
                folderName = folderName.Length == 0 ? segments[s] : $"{folderName}/{segments[s]}";

                // Compact a chain of single-child folders into one folder "a/b/c", as in the Submodules tree.
                if (folderChildren[folderPath] is { Count: 1 } children && children.First().EndsWith('/'))
                {
                    continue;
                }

                if (!folders.TryGetValue(folderPath, out WorktreeFolderNode? folder))
                {
                    // The segments are the last directories of the worktree path.
                    folder = new WorktreeFolderNode(this, folderPath, folderName, GetAncestorDirectory(worktree.Path, levels: segments.Length - 1 - s));
                    folders.Add(folderPath, folder);
                    parentNodes.AddNode(folder);
                }

                parentNodes = folder.Nodes;
                folderName = "";
            }

            parentNodes.AddNode(new WorktreeNode(this, worktree, isCurrent, segments[^1]));
        }

        return nodes;
    }

    private static string GetAncestorDirectory(string path, int levels)
    {
        string directory = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = 0; i < levels; i++)
        {
            directory = Path.GetDirectoryName(directory) ?? directory;
        }

        return directory;
    }

    /// <summary>
    ///  Splits the relative path of a linked worktree, without the common prefix, into its folders and the worktree's own name.
    /// </summary>
    /// <remarks>
    ///  A path outside the common root (on another drive or through "..") is neither stripped nor split: it is shown in full
    ///  at the top level. Several such paths can share a prefix, like "..\worktrees\", which must not be stripped.
    /// </remarks>
    private static string[] GetPathSegments(string relativePath, string commonPrefix, string worktreePath, Lazy<IReadOnlyList<(string Name, string Folder)>> folderVariables)
    {
        if (!IsOutsideCommonRoot(relativePath))
        {
            ReadOnlySpan<char> displayPath = relativePath;
            if (commonPrefix.Length > 0 && displayPath.StartsWith(commonPrefix, StringComparison.Ordinal))
            {
                displayPath = displayPath[commonPrefix.Length..];
            }

            List<string> segments = [];
            foreach (Range range in displayPath.SplitAny(DirectorySeparatorChars))
            {
                if (!displayPath[range].IsEmpty)
                {
                    segments.Add(displayPath[range].ToString());
                }
            }

            if (segments.Count > 0)
            {
                return [.. segments];
            }
        }

        try
        {
            return [AbbreviateFolder(Path.GetFullPath(worktreePath).TrimEnd(Path.DirectorySeparatorChar), folderVariables.Value)];
        }
        catch
        {
            return [worktreePath];
        }
    }

    private static bool IsOutsideCommonRoot(ReadOnlySpan<char> relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            return true;
        }

        foreach (Range range in relativePath.SplitAny(DirectorySeparatorChars))
        {
            if (relativePath[range] is "..")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///  Replaces a leading folder with its environment variable, e.g. "%LOCALAPPDATA%\tool\worktree".
    /// </summary>
    /// <remarks>
    ///  The longest matching folder wins, e.g. %TEMP% inside %LOCALAPPDATA%, itself inside %USERPROFILE%.
    /// </remarks>
    private static string AbbreviateFolder(string path, IReadOnlyList<(string Name, string Folder)> folderVariables)
    {
        string? bestVariable = null;
        int bestLength = 0;

        foreach ((string name, string folder) in folderVariables)
        {
            if (folder.Length > bestLength
                && path.Length > folder.Length
                && path[folder.Length] == Path.DirectorySeparatorChar
                && path.StartsWith(folder, StringComparison.Ordinal))
            {
                bestVariable = name;
                bestLength = folder.Length;
            }
        }

        return bestVariable is null ? path : $"%{bestVariable}%{path[bestLength..]}";
    }

    /// <summary>
    ///  Gets the environment variables which hold a folder, e.g. %USERPROFILE% or a variable defined by the user,
    ///  with one variable per folder.
    /// </summary>
    /// <remarks>
    ///  Values which are not a fully qualified path are skipped, like "C:" or "%PATH%", and so are root folders.
    ///  Where several variables hold the same folder, a special folder wins, otherwise the shortest name.
    /// </remarks>
    private static IReadOnlyList<(string Name, string Folder)> GetFolderVariables(IDictionary environment)
    {
        Dictionary<string, string> nameByFolder = [];

        foreach (DictionaryEntry entry in environment)
        {
            if (entry.Key is not string name || entry.Value is not string value || GetFullFolderPath(value) is not { Length: > 0 } folder)
            {
                continue;
            }

            // Show a special folder as it was always shown, e.g. %ONEDRIVE% rather than %OneDrive%.
            // This compares variable names, which Windows matches ignoring case, not paths.
            int knownIndex = Array.FindIndex(KnownFolderVariables, known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase));
            if (knownIndex >= 0)
            {
                name = KnownFolderVariables[knownIndex];
            }

            if (!nameByFolder.TryGetValue(folder, out string? best) || IsPreferred(name, best))
            {
                nameByFolder[folder] = name;
            }
        }

        return [.. nameByFolder.Select(pair => (pair.Value, pair.Key))];

        static bool IsPreferred(string name, string other)
        {
            int known = GetKnownRank(name);
            int otherKnown = GetKnownRank(other);
            return known != otherKnown ? known < otherKnown
                : name.Length != other.Length ? name.Length < other.Length
                : string.CompareOrdinal(name, other) < 0;
        }

        static int GetKnownRank(string name)
        {
            int index = Array.IndexOf(KnownFolderVariables, name);
            return index >= 0 ? index : int.MaxValue;
        }
    }

    /// <summary>
    ///  Normalizes a folder like the worktree path, e.g. expands a short 8.3 name such as "C:\Users\RUNNER~1".
    /// </summary>
    /// <returns>
    ///  The folder without a trailing separator, or an empty string if the value is not a fully qualified path or is a root folder.
    /// </returns>
    private static string GetFullFolderPath(string value)
    {
        if (!Path.IsPathFullyQualified(value) || value.Contains(Path.PathSeparator))
        {
            return "";
        }

        try
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            bool isRoot = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(folder.AsSpan())).Length == folder.Length;
            return isRoot ? "" : folder;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    ///  Finds the longest common prefix among the given relative paths, snapping to a word boundary.
    /// </summary>
    /// <remarks>
    ///  Word boundaries are directory separators and the characters <c>_</c>, <c>-</c>, <c>.</c>, and space.
    ///  This ensures names like "apricot" and "apple" are not truncated to "pricot" and "pple".
    /// </remarks>
    /// <returns>
    ///  The common prefix including its trailing delimiter, or an empty string if there is no common prefix.
    /// </returns>
    internal static string GetCommonPrefix(IEnumerable<string> paths)
    {
        ReadOnlySpan<char> prefix = default;
        bool hasDirectorySeparator = false;
        int count = 0;

        foreach (string path in paths)
        {
            ReadOnlySpan<char> span = path.AsSpan();
            count++;

            if (count == 1)
            {
                prefix = span;
                hasDirectorySeparator = span.ContainsAny(DirectorySeparatorChars);
                continue;
            }

            hasDirectorySeparator = hasDirectorySeparator || span.ContainsAny(DirectorySeparatorChars);

            // Find the longest character-for-character match.
            int limit = Math.Min(prefix.Length, span.Length);
            int matchLength = 0;
            for (int i = 0; i < limit; i++)
            {
                if (prefix[i] != span[i])
                {
                    break;
                }

                matchLength = i + 1;
            }

            prefix = prefix[..matchLength];
        }

        if (count < 2 || prefix.Length == 0)
        {
            return "";
        }

        // Snap to the last directory separator in the common prefix.
        int dirSepIndex = prefix.LastIndexOfAny(DirectorySeparatorChars);
        if (dirSepIndex >= 0)
        {
            return prefix[..(dirSepIndex + 1)].ToString();
        }

        // Fall back to word-boundary characters only when none of the paths contain
        // directory separators. This handles the case where all worktrees are flat
        // siblings in the same directory (e.g. "repo_dev", "repo_test").
        if (hasDirectorySeparator)
        {
            return "";
        }

        int boundaryIndex = prefix.LastIndexOfAny(WordBoundaryChars);
        if (boundaryIndex < 0)
        {
            return "";
        }

        return prefix[..(boundaryIndex + 1)].ToString();
    }

    private static readonly SearchValues<char> DirectorySeparatorChars = SearchValues.Create(
        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);

    private static readonly SearchValues<char> WordBoundaryChars = SearchValues.Create(
        ['_', '-', '.', ' ']);

    // Environment variables of special folders, preferred in this order over other variables with the same folder.
    // Like any variable, they can be pasted into File Explorer.
    private static readonly string[] KnownFolderVariables =
    [
        "TEMP",
        "LOCALAPPDATA",
        "APPDATA",
        "ONEDRIVE",
        "USERPROFILE",
        "PUBLIC",
        "PROGRAMDATA",
        "PROGRAMFILES",
        "PROGRAMFILES(X86)",
        "SYSTEMROOT",
    ];

    private static readonly IReadOnlyDictionary<string, GitWorktree> NoWorktrees = new Dictionary<string, GitWorktree>();

    /// <summary>
    ///  Gets the worktrees by the branch checked out in them.
    /// </summary>
    private static IReadOnlyDictionary<string, GitWorktree> GetWorktreeByBranch(IEnumerable<WorktreeNode> worktreeNodes)
    {
        Dictionary<string, GitWorktree> worktreeByBranch = new(StringComparer.Ordinal);
        foreach (WorktreeNode node in worktreeNodes)
        {
            if (node.Worktree is { HeadType: GitWorktreeHeadType.Branch, Branch: string branch })
            {
                // Git checks out a branch in one worktree only, unless forced to.
                worktreeByBranch.TryAdd(branch, node.Worktree);
            }
        }

        return worktreeByBranch;
    }

    protected override void PostFillTreeViewNode(bool firstTime)
    {
        BranchWorktreesChanged?.Invoke(GetWorktreeByBranch(DepthEnumerator<WorktreeNode>()));
        RestoreFolders();

        if (!firstTime)
        {
            RestoreSelection();
            return;
        }

        _selectedBeforeReload = null;

        if (TreeViewNode.Nodes.Count > 1)
        {
            TreeViewNode.Expand();
        }

        // Keep the current worktree visible, as the current branch is.
        WorktreeNode? current = Nodes.DepthEnumerator<WorktreeNode>().FirstOrDefault(node => node.IsCurrent);
        for (TreeNode? folder = current?.TreeViewNode.Parent; folder is not null && folder != TreeViewNode; folder = folder.Parent)
        {
            folder.Expand();
        }
    }

    /// <summary>
    ///  Raised on the UI thread with the worktrees by the branch checked out in them, each time the worktrees are loaded,
    ///  and with none when the tree is hidden.
    /// </summary>
    internal event Action<IReadOnlyDictionary<string, GitWorktree>>? BranchWorktreesChanged;

    public override void Dispose()
    {
        // Disposing detaches the tree, which must not restyle the branches of a panel being disposed.
        BranchWorktreesChanged = null;
        base.Dispose();
    }

    protected override void OnAttached()
    {
        base.OnAttached();

        // The tree is shown again with the worktrees loaded before it was hidden, without a reload.
        BranchWorktreesChanged?.Invoke(GetWorktreeByBranch(ShownWorktrees()));
    }

    protected override void OnDetached()
    {
        base.OnDetached();

        // No worktrees are loaded while the tree is hidden.
        BranchWorktreesChanged?.Invoke(NoWorktrees);
    }

    /// <summary>
    ///  Finds the node of the worktree at <paramref name="path"/>.
    /// </summary>
    internal WorktreeNode? FindWorktree(string path)
        => ShownWorktrees().FirstOrDefault(node => node.Worktree.Path == path);

    // Switching to another repository clears the tree view, but keeps the nodes of the previous one until the next load.
    private IEnumerable<WorktreeNode> ShownWorktrees()
        => DepthEnumerator<WorktreeNode>().Where(node => node.TreeViewNode.TreeView is not null);

    public void CreateWorktree(IWin32Window owner)
    {
        string? mainWorktreePath = GetMainWorktreePath();
        if (UICommands.WorktreeCreate(owner, mainWorktreePath))
        {
            Refresh();
        }
    }

    public void PruneWorktrees(IWin32Window owner)
    {
        if (UICommands.StartCommandLineProcessDialog(owner, command: null, "worktree prune"))
        {
            UICommands.RepoChangedNotifier.Notify();
        }
    }

    public void ManageWorktrees(IWin32Window owner)
    {
        using FormManageWorktree form = new(UICommands);
        form.ShowDialog(owner);
        if (form.ShouldRefreshRevisionGrid)
        {
            UICommands.RepoChangedNotifier.Notify();
        }
    }

    private string GetMainWorktreePath()
    {
        foreach (Node node in Nodes)
        {
            if (node is WorktreeNode wt)
            {
                return wt.Worktree.Path;
            }
        }

        return Module.WorkingDir;
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor(WorktreeTree tree)
    {
        public static string AbbreviateFolder(string path, IReadOnlyList<(string Name, string Folder)> folderVariables)
            => WorktreeTree.AbbreviateFolder(path, folderVariables);

        public static IReadOnlyList<(string Name, string Folder)> GetFolderVariables(IDictionary environment)
            => WorktreeTree.GetFolderVariables(environment);

        /// <summary>
        ///  Replaces the nodes like a reload does once the worktrees are loaded.
        /// </summary>
        public void FillTree(IReadOnlyList<GitWorktree> worktrees, string workingDir, bool firstTime = true)
        {
            Nodes newNodes = tree.FillWorktreeTree(worktrees, workingDir, CancellationToken.None);
            tree.GetTreeTestAccessor().ReplaceNodes(newNodes, firstTime);
        }

        /// <summary>
        ///  Reloads the worktrees from the module asynchronously, like <see cref="Refresh"/>.
        /// </summary>
        public JoinableTask ReloadWorktrees()
            => tree.ReloadWorktrees();
    }
}
