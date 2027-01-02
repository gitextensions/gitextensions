using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI;
using GitExtUtils.GitUI.Theming;
using GitUI.CommandsDialogs;
using GitUI.Properties;
using GitUI.Theming;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using ResourceManager;

namespace GitUI.LeftPanel;

public sealed partial class RepoObjectsTree : GitModuleControl
{
    public const string HotkeySettingsName = "LeftPanel";

    private readonly CancellationTokenSequence _selectionCancellationTokenSequence = new();
    private readonly CancellationTokenSequence _bisectCancellationTokenSequence = new();
    private readonly TranslationString _searchTooltip = new("Search");

    private NativeTreeViewDoubleClickDecorator _doubleClickDecorator;
    private NativeTreeViewExplorerNavigationDecorator _explorerNavigationDecorator;
    private readonly List<Tree> _rootNodes = [];
    private readonly SearchControl<string> _txtBranchCriterion;
    private LocalBranchTree _branchesTree = null!;
    private RemoteBranchTree _remotesTree = null!;
    private TagTree _tagTree = null!;
    private StashTree _stashTree = null!;
    private SubmoduleTree _submoduleTree = null!;
    private WorktreeTree _worktreeTree = null!;
    private BisectTree _bisectTree = null!;
    private List<TreeNode>? _searchResult;
    private Action<string?> _filterRevisionGridBySpaceSeparatedRefs = null!;
    private IAheadBehindDataProvider? _aheadBehindDataProvider;
    private bool _searchCriteriaChanged;
    private ICheckRefs _refsSource = null!;
    private IRevisionGridInfo _revisionGridInfo = null!;

    public RepoObjectsTree()
    {
        Disposed += (s, e) =>
        {
            _selectionCancellationTokenSequence.Dispose();
            _bisectCancellationTokenSequence.Dispose();
        };

        InitializeComponent();
        InitImageList();
        _txtBranchCriterion = CreateSearchBox();
        branchSearchPanel.Controls.Add(_txtBranchCriterion, 1, 0);
        treeMain.BackColor = AppColor.PanelBackground.GetThemeColor();
        leftPanelToolStrip.BackColor = SystemColors.Control;

        mnubtnCollapse.AdaptImageLightness();
        tsbCollapseAll.AdaptImageLightness();
        mnubtnExpand.AdaptImageLightness();
        mnubtnFetchCreateBranch.AdaptImageLightness();
        InitializeComplete();

        HotkeysEnabled = true;

        RegisterContextActions();

        treeMain.ShowNodeToolTips = true;

        toolTip.SetToolTip(btnSearch, _searchTooltip.Text);
        tsbCollapseAll.ToolTipText = mnubtnCollapse.ToolTipText;

        tsbShowBranches.Checked = AppSettings.RepoObjectsTreeShowBranches;
        tsbShowRemotes.Checked = AppSettings.RepoObjectsTreeShowRemotes;
        tsbShowTags.Checked = AppSettings.RepoObjectsTreeShowTags;
        tsbShowSubmodules.Checked = AppSettings.RepoObjectsTreeShowSubmodules;
        tsbShowStashes.Checked = AppSettings.RepoObjectsTreeShowStashes;
        tsbShowWorktrees.Checked = AppSettings.RepoObjectsTreeShowWorktrees;

        _doubleClickDecorator = new NativeTreeViewDoubleClickDecorator(treeMain);
        _doubleClickDecorator.BeforeDoubleClickExpandCollapse += BeforeDoubleClickExpandCollapse;

        _explorerNavigationDecorator = new NativeTreeViewExplorerNavigationDecorator(treeMain);
        _explorerNavigationDecorator.AfterSelect += OnNodeSelected;

        treeMain.NodeMouseClick += OnNodeClick;
        treeMain.NodeMouseDoubleClick += OnNodeDoubleClick;

        return;

        void InitImageList()
        {
            const int rowPadding = 1; // added to top and bottom, so doubled -- this value is scaled *after*, so consider 96dpi here

            treeMain.ImageList = new ImageList
            {
                ColorDepth = ColorDepth.Depth32Bit,
                ImageSize = DpiUtil.Scale(new Size(16, 16 + rowPadding + rowPadding)), // Scale ImageSize and images scale automatically
                Images =
                {
                    { nameof(Images.ArrowDown), Pad(Images.ArrowDown) },
                    { nameof(Images.ArrowUp), Pad(Images.ArrowUp) },
                    { nameof(Images.Bisect), Pad(Images.Bisect) },
                    { nameof(Images.BisectBad), Pad(Images.BisectBad) },
                    { nameof(Images.BisectGood), Pad(Images.BisectGood) },
                    { nameof(Images.BisectSkip), Pad(Images.BisectSkip) },
                    { nameof(Images.BitBucket), Pad(Images.BitBucket) },
                    { nameof(Images.Branch), Pad(Images.Branch.AdaptLightness()) },
                    { nameof(Images.BranchFolder), Pad(Images.BranchFolder) },
                    { nameof(Images.BranchLocal), Pad(Images.BranchLocal) },
                    { nameof(Images.BranchLocalMerged), Pad(Images.BranchLocalMerged) },
                    { LocalBranchNode.BranchLocalWorktreeImageKey, Pad(AddWorktreeBadge(Images.BranchLocal)) },
                    { LocalBranchNode.BranchLocalMergedWorktreeImageKey, Pad(AddWorktreeBadge(Images.BranchLocalMerged)) },
                    { nameof(Images.BranchLocalRoot), Pad(Images.BranchLocalRoot) },
                    { nameof(Images.BranchRemote), Pad(Images.BranchRemote) },
                    { nameof(Images.BranchRemoteMerged), Pad(Images.BranchRemoteMerged) },
                    { nameof(Images.BranchRemoteRoot), Pad(Images.BranchRemoteRoot) },
                    { nameof(Images.DeleteFile), Pad(Images.DeleteFile) },
                    { nameof(Images.EyeClosed), Pad(Images.EyeClosed.AdaptLightness()) },
                    { nameof(Images.EyeOpened), Pad(Images.EyeOpened.AdaptLightness()) },
                    { nameof(Images.FileStatusModified), Pad(Images.FileStatusModified) },
                    { nameof(Images.FolderClosed), Pad(Images.FolderClosed) },
                    { nameof(Images.FolderSubmodule), Pad(Images.FolderSubmodule) },
                    { nameof(Images.GitHub), Pad(Images.GitHub) },
                    { nameof(Images.Lock), Pad(Images.Lock) },
                    { nameof(Images.Remote), Pad(Images.Remote) },
                    { nameof(Images.RemoteEnableAndFetch), Pad(Images.RemoteEnableAndFetch.AdaptLightness()) },
                    { nameof(Images.Stash), Pad(Images.Stash) },
                    { nameof(Images.SubmoduleDirty), Pad(Images.SubmoduleDirty) },
                    { nameof(Images.SubmoduleRevisionDown), Pad(Images.SubmoduleRevisionDown) },
                    { nameof(Images.SubmoduleRevisionDownDirty), Pad(Images.SubmoduleRevisionDownDirty) },
                    { nameof(Images.SubmoduleRevisionSemiDown), Pad(Images.SubmoduleRevisionSemiDown) },
                    { nameof(Images.SubmoduleRevisionSemiDownDirty), Pad(Images.SubmoduleRevisionSemiDownDirty) },
                    { nameof(Images.SubmoduleRevisionSemiUp), Pad(Images.SubmoduleRevisionSemiUp) },
                    { nameof(Images.SubmoduleRevisionSemiUpDirty), Pad(Images.SubmoduleRevisionSemiUpDirty) },
                    { nameof(Images.SubmoduleRevisionUp), Pad(Images.SubmoduleRevisionUp) },
                    { nameof(Images.SubmoduleRevisionUpDirty), Pad(Images.SubmoduleRevisionUpDirty) },
                    { nameof(Images.TagHorizontal), Pad(Images.TagHorizontal) },
                    { nameof(Images.VisualStudioTeamServices), Pad(Images.VisualStudioTeamServices) },
                    { nameof(Images.WorkTree), Pad(Images.WorkTree) },
                }
            };
            treeMain.SelectedImageKey = treeMain.ImageKey;

            // A small worktree in the bottom right corner, for a branch checked out in another worktree.
            static Image AddWorktreeBadge(Image image)
            {
                using (image)
                using (Bitmap worktree = Images.WorkTree)
                {
                    Bitmap badged = new(image);
                    using Graphics g = Graphics.FromImage(badged);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    int size = image.Width * 5 / 8;
                    g.DrawImage(worktree, new Rectangle(image.Width - size, image.Height - size, size, size));
                    return badged;
                }
            }

            Image Pad(Image image)
            {
                Bitmap padded = new(image.Width, image.Height + rowPadding + rowPadding, PixelFormat.Format32bppArgb);
                using Graphics g = Graphics.FromImage(padded);
                g.DrawImageUnscaled(image, 0, rowPadding);
                return padded;
            }
        }

        SearchControl<string> CreateSearchBox()
        {
            SearchControl<string> search = new(SearchForBranch, onSizeChanged: size => { })
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Name = "txtBranchCritierion",
                TabIndex = 1
            };
            search.OnTextEntered += () =>
            {
                OnBranchCriterionChanged(this, EventArgs.Empty);
                OnBtnSearchClicked(this, EventArgs.Empty);
            };
            search.TextChanged += OnBranchCriterionChanged;
            search.KeyDown += TxtBranchCriterion_KeyDown;

            search.SearchBoxBorderStyle = BorderStyle.FixedSingle;
            search.SearchBoxBorderDefaultColor = Color.LightGray.AdaptBackColor();
            search.SearchBoxBorderHoveredColor = SystemColors.Highlight;
            search.SearchBoxBorderFocusedColor = SystemColors.HotTrack;

            return search;

            IEnumerable<string> SearchForBranch(string arg)
            {
                return CollectFilterCandidates()
                    .Where(r => r.Contains(arg, StringComparison.OrdinalIgnoreCase));
            }

            IEnumerable<string> CollectFilterCandidates()
            {
                List<string> list = [];

                foreach (TreeNode rootNode in treeMain.Nodes)
                {
                    CollectFromNodes(rootNode.Nodes);
                }

                return list;

                void CollectFromNodes(TreeNodeCollection nodes)
                {
                    foreach (TreeNode node in nodes)
                    {
                        if (node.Tag is BaseRevisionNode branch)
                        {
                            if (!branch.HasChildren)
                            {
                                list.Add(branch.FullPath);
                            }
                        }
                        else
                        {
                            list.Add(node.Text);
                        }

                        CollectFromNodes(node.Nodes);
                    }
                }
            }
        }
    }

    private void BeforeDoubleClickExpandCollapse(object? sender, CancelEventArgs e)
    {
        // If node is an inner node, and overrides OnDoubleClick, then disable expand/collapse
        if (treeMain.SelectedNode?.Tag is Node { HasChildren: true } node
            && IsOverride(node.GetType().GetMethod(nameof(OnDoubleClick), BindingFlags.Instance | BindingFlags.NonPublic)))
        {
            e.Cancel = true;
        }

        return;

        static bool IsOverride(MethodInfo? m)
        {
            return m is not null && m.GetBaseDefinition().DeclaringType != m.DeclaringType;
        }
    }

    public void Initialize(IAheadBehindDataProvider? aheadBehindDataProvider, Action<string?> filterRevisionGridBySpaceSeparatedRefs,
        ICheckRefs refsSource, IRevisionGridInfo revisionGridInfo)
    {
        _aheadBehindDataProvider = aheadBehindDataProvider;
        _filterRevisionGridBySpaceSeparatedRefs = filterRevisionGridBySpaceSeparatedRefs;
        _refsSource = refsSource;
        _revisionGridInfo = revisionGridInfo;

        // This lazily sets the command source, invoking OnUICommandsSourceSet, which is required for setting up
        // notifications for each Tree.
        _ = UICommandsSource;
    }

    /// <summary>
    /// FormBrowse refreshing the left panel when refreshing the grid.
    /// (Update the objects in the panel.)
    /// </summary>
    /// <param name="getRefs">Function to get refs.</param>
    /// <param name="getStashRevs">Lazy accessor for stash commits.</param>
    /// <param name="worktrees">The worktree fetch shared with the caller, so the worktrees are not fetched twice.</param>
    /// <param name="forceRefresh">Refresh may be required as references may have been changed.</param>
    public void RefreshRevisionsLoading(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs, Lazy<IReadOnlyCollection<GitRevision>> getStashRevs, Task<IReadOnlyList<GitWorktree>> worktrees, bool forceRefresh)
    {
        _branchesTree.Refresh(getRefs);
        _remotesTree.Refresh(getRefs);
        _worktreeTree.Refresh(worktrees);
        _tagTree.Refresh(getRefs);
        _stashTree.Refresh(getStashRevs);
        RefreshBisectTree(getRefs);
    }

    /// <summary>
    /// FormBrowse refreshing the left panel after updating the grid.
    /// (Update the visibility for left panel objects.)
    /// </summary>
    public void RefreshRevisionsLoaded()
    {
        // Some refs may not be visible
        _branchesTree.UpdateVisibility();
        _remotesTree.UpdateVisibility();
        _tagTree.UpdateVisibility();
        _stashTree.UpdateVisibility();
        _bisectTree.UpdateVisibility();
    }

    /// <summary>
    /// Refresh after resorting.
    /// </summary>
    /// <param name="getRefs">Git references</param>
    public void ResortRefs(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        _branchesTree.RefreshInternal(getRefs);
        _remotesTree.RefreshInternal(getRefs);
        _tagTree.RefreshInternal(getRefs);

        _branchesTree.UpdateVisibility();
        _remotesTree.UpdateVisibility();
        _tagTree.UpdateVisibility();
    }

    public void ReloadHotkeys()
    {
        LoadHotkeys(HotkeySettingsName);
    }

    public void SelectionChanged(IReadOnlyList<GitRevision> selectedRevisions)
    {
        // If we arrived here through the chain of events after selecting a node in the tree,
        // and the selected revision is the one we have selected - do nothing.
        if ((selectedRevisions.Count == 0 && treeMain.SelectedNode is null)
            || (selectedRevisions.Count == 1 && selectedRevisions[0].ObjectId == GetSelectedNodeObjectId(treeMain.SelectedNode!)))
        {
            return;
        }

        CancellationToken cancellationToken = _selectionCancellationTokenSequence.Next();

        GitRevision? selectedRevision;
        string? selectedGuid;
        if (selectedRevisions.Count == 0)
        {
            selectedRevision = null;
            selectedGuid = null;
        }
        else
        {
            selectedRevision = selectedRevisions[0];
            selectedGuid = selectedRevision.IsArtificial ? "HEAD" : selectedRevision.Guid;
        }

        ThreadHelper.FileAndForget(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            HashSet<string> mergedBranches = selectedGuid is null
                ? []
                : [.. await Module.GetMergedBranchesAsync(includeRemote: true, fullRefname: true, commit: selectedGuid, cancellationToken)];

            selectedRevision?.Refs.ForEach(gitRef => mergedBranches.Remove(gitRef.CompleteName));

            await treeMain.SwitchToMainThreadAsync(cancellationToken);

            try
            {
                treeMain.BeginUpdate();
                cancellationToken.ThrowIfCancellationRequested();
                _branchesTree?.DepthEnumerator<BaseBranchLeafNode>().ForEach(node => node.IsMerged = mergedBranches.Contains(GitRefName.RefsHeadsPrefix + node.FullPath));
                cancellationToken.ThrowIfCancellationRequested();
                _remotesTree?.DepthEnumerator<BaseBranchLeafNode>().ForEach(node => node.IsMerged = mergedBranches.Contains(GitRefName.RefsRemotesPrefix + node.FullPath));
            }
            finally
            {
                treeMain.EndUpdate();
            }
        });

        static ObjectId GetSelectedNodeObjectId(TreeNode treeNode)
        {
            // Local or remote branch nodes or tag nodes
            ObjectId fromBranch = Node.GetNodeSafe<BaseBranchLeafNode>(treeNode)?.ObjectId ?? default;
            return !fromBranch.IsZero ? fromBranch : Node.GetNodeSafe<TagNode>(treeNode)?.ObjectId ?? default;
        }
    }

    public void SelectGitRef(string gitRef)
    {
        foreach (TreeNode node in treeMain.Items())
        {
            // Worktree folders are shown like branch folders, but they are not refs.
            if (node.Tag is BaseRevisionNode revisionNode and not WorktreeFolderNode && revisionNode.FullPath == gitRef)
            {
                SelectNode(revisionNode, multiple: false, includingDescendants: false);
                node.EnsureVerticallyVisible();
                treeMain.SelectedNode = node;
                return;
            }
        }
    }

    /// <summary>
    ///  Selects the node of the worktree in which the branch is checked out.
    /// </summary>
    private void ShowWorktree(LocalBranchNode branch)
    {
        if (branch.Worktree is { } worktree && _worktreeTree.FindWorktree(worktree.Path) is { } node)
        {
            RevealNode(node);
        }
    }

    /// <summary>
    ///  Selects the node of the branch checked out in the worktree.
    /// </summary>
    private void ShowBranch(WorktreeNode worktree)
    {
        if (FindBranch(worktree) is { } node)
        {
            RevealNode(node);
        }
    }

    // A hidden tree keeps the nodes it had, which are not shown and may be outdated.
    // Switching to another repository clears the tree view, but keeps the nodes of the previous one until the next load.
    private LocalBranchNode? FindBranch(WorktreeNode worktree)
        => worktree.Worktree is { HeadType: GitWorktreeHeadType.Branch, Branch: string branch } && _rootNodes.Contains(_branchesTree)
            ? _branchesTree.DepthEnumerator<LocalBranchNode>().FirstOrDefault(node => node.FullPath == branch && node.TreeViewNode.TreeView is not null)
            : null;

    /// <summary>
    ///  Selects the node like a click does, expanding the folders and the tree containing it.
    /// </summary>
    private void RevealNode(Node node)
    {
        for (TreeNode? parent = node.TreeViewNode.Parent; parent is not null; parent = parent.Parent)
        {
            parent.Expand();
        }

        SelectNode(node, multiple: false, includingDescendants: false);
        treeMain.SelectedNode = node.TreeViewNode;
        node.TreeViewNode.EnsureVerticallyVisible();
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();
        ReloadHotkeys();
    }

    protected override void OnUICommandsSourceSet(IGitUICommandsSource source)
    {
        _selectionCancellationTokenSequence.CancelCurrent();

        base.OnUICommandsSourceSet(source);

        CreateBranches();
        CreateRemotes();
        CreateWorktrees();
        CreateTags();
        CreateSubmodules();
        CreateStashes();
        CreateBisect();

        FixInvalidTreeToPositionIndices();
        ShowEnabledTrees();
    }

    private static void AddTreeNodeToSearchResult(ICollection<TreeNode> ret, TreeNode node)
    {
        node.BackColor = SystemColors.Info;
        node.ForeColor = SystemColors.InfoText;
        ret.Add(node);
    }

    private void CreateBranches()
    {
        TreeNode rootNode = new(TranslatedStrings.Branches)
        {
            Name = TranslatedStrings.Branches,
            ImageKey = nameof(Images.BranchLocalRoot),
            SelectedImageKey = nameof(Images.BranchLocalRoot)
        };

        _branchesTree = new LocalBranchTree(rootNode, UICommandsSource, _aheadBehindDataProvider, _refsSource, _revisionGridInfo);
    }

    private void CreateRemotes()
    {
        TreeNode rootNode = new(TranslatedStrings.Remotes)
        {
            Name = TranslatedStrings.Remotes,
            ImageKey = nameof(Images.BranchRemoteRoot),
            SelectedImageKey = nameof(Images.BranchRemoteRoot)
        };

        _remotesTree = new RemoteBranchTree(rootNode, UICommandsSource, _aheadBehindDataProvider, _refsSource);
    }

    private void CreateWorktrees()
    {
        TreeNode rootNode = new(TranslatedStrings.Worktrees)
        {
            Name = TranslatedStrings.Worktrees,
            ImageKey = nameof(Images.WorkTree),
            SelectedImageKey = nameof(Images.WorkTree)
        };

        _worktreeTree = new WorktreeTree(rootNode, UICommandsSource);
        _worktreeTree.BranchWorktreesChanged += worktreeByBranch => _branchesTree.SetWorktrees(worktreeByBranch);
    }

    private void CreateTags()
    {
        TreeNode rootNode = new(TranslatedStrings.Tags)
        {
            Name = TranslatedStrings.Tags,
            ImageKey = nameof(Images.TagHorizontal),
            SelectedImageKey = nameof(Images.TagHorizontal)
        };

        _tagTree = new TagTree(rootNode, UICommandsSource, _refsSource);
    }

    private void CreateSubmodules()
    {
        TreeNode rootNode = new(TranslatedStrings.Submodules)
        {
            Name = TranslatedStrings.Submodules,
            ImageKey = nameof(Images.FolderSubmodule),
            SelectedImageKey = nameof(Images.FolderSubmodule)
        };

        _submoduleTree = new SubmoduleTree(rootNode, UICommandsSource);
    }

    private void CreateStashes()
    {
        TreeNode rootNode = new(TranslatedStrings.Stashes)
        {
            Name = TranslatedStrings.Stashes,
            ImageKey = nameof(Images.Stash),
            SelectedImageKey = nameof(Images.Stash)
        };

        _stashTree = new StashTree(rootNode, UICommandsSource, _refsSource);
    }

    private void CreateBisect()
    {
        TreeNode rootNode = new(TranslatedStrings.Bisect)
        {
            Name = TranslatedStrings.Bisect,
            ImageKey = nameof(Images.Bisect),
            SelectedImageKey = nameof(Images.Bisect)
        };

        _bisectTree = new BisectTree(rootNode, UICommandsSource, _refsSource);
    }

    /// <summary>
    ///  Shows the Bisect tree as the first root node while a bisect is in progress, and removes it otherwise.
    /// </summary>
    private void RefreshBisectTree(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        // Not created until the UICommandsSource is set.
        if (_bisectTree is not { } bisectTree)
        {
            return;
        }

        CancellationToken cancellationToken = _bisectCancellationTokenSequence.Next();
        IGitModule module = Module;

        ThreadHelper.FileAndForget(async () =>
        {
            IReadOnlyList<IGitRef> refs = module.IsValidGitWorkingDir() ? getRefs(RefsFilter.NoFilter) : [];
            bool isBisecting = BisectTree.IsBisecting(refs);

            await treeMain.SwitchToMainThreadAsync(cancellationToken);

            bool isShown = _rootNodes.Contains(bisectTree);
            if (isBisecting)
            {
                if (!isShown)
                {
                    AddTree(bisectTree);
                }

                bisectTree.Refresh(refs);

                // The refs may be loaded after RefreshRevisionsLoaded has already run (e.g. reopening the left panel);
                // Refresh creates the nodes with visible: true, so apply a visibility pass so commits filtered out of the
                // revision grid do not keep the open-eye/bisect icon until the next grid refresh.
                bisectTree.UpdateVisibility();
            }
            else if (isShown)
            {
                RemoveTree(bisectTree);
            }
        });
    }

    private void AddTree(Tree tree)
    {
        tree.TreeViewNode.SelectedImageKey = tree.TreeViewNode.ImageKey;
        tree.TreeViewNode.Tag = tree;

        // Add Tree's node in position index order. Because TreeNodeCollections cannot be sorted,
        // we create a list from it, sort it, then clear and re-add the nodes back to the collection.
        treeMain.BeginUpdate();
        List<TreeNode> nodeList = [.. treeMain.Nodes.OfType<TreeNode>()];
        nodeList.Add(tree.TreeViewNode);
        treeMain.Nodes.Clear();
        Dictionary<Tree, int> treeToPositionIndex = GetTreeToPositionIndex();
        treeMain.Nodes.AddRange([.. nodeList.OrderBy(treeNode => treeNode.Tag == _bisectTree ? -1 : treeToPositionIndex[(Tree)treeNode.Tag!])]);
        treeMain.EndUpdate();

        treeMain.Font = AppSettings.Font;
        _rootNodes.Add(tree);

        tree.Attached();
    }

    private void RemoveTree(Tree tree)
    {
        tree.Detached();
        _rootNodes.Remove(tree);
        treeMain.Nodes.Remove(tree.TreeViewNode);
    }

    private void DoSearch()
    {
        _txtBranchCriterion.CloseDropdown();

        if (_searchCriteriaChanged && _searchResult?.Count is > 0)
        {
            _searchCriteriaChanged = false;
            foreach (TreeNode coloredNode in _searchResult)
            {
                coloredNode.BackColor = SystemColors.Window;
            }

            _searchResult = null;
            if (string.IsNullOrWhiteSpace(_txtBranchCriterion.Text))
            {
                _txtBranchCriterion.Focus();
                return;
            }
        }

        if (_searchResult is null || _searchResult.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(_txtBranchCriterion.Text))
            {
                _searchResult = SearchTree(_txtBranchCriterion.Text, treeMain.Nodes.Cast<TreeNode>());
            }
        }

        TreeNode? node = GetNextSearchResult();

        if (node is null)
        {
            return;
        }

        node.EnsureVerticallyVisible();
        treeMain.SelectedNode = node;

        return;

        TreeNode? GetNextSearchResult()
        {
            if (_searchResult?.Count is not > 0 || _searchResult[0] is not TreeNode first)
            {
                return null;
            }

            _searchResult.RemoveAt(0);
            _searchResult.Add(first);
            return first;
        }

        List<TreeNode> SearchTree(string text, IEnumerable<TreeNode> nodes)
        {
            Queue<TreeNode> queue = new(nodes);
            List<TreeNode> ret = [];

            while (queue.Count != 0)
            {
                TreeNode n = queue.Dequeue();

                if (n.Tag is BaseRevisionNode branch)
                {
                    if (branch.FullPath.Contains(text, StringComparison.InvariantCultureIgnoreCase))
                    {
                        AddTreeNodeToSearchResult(ret, n);
                    }
                }
                else
                {
                    if (n.Text.Contains(text, StringComparison.InvariantCultureIgnoreCase))
                    {
                        AddTreeNodeToSearchResult(ret, n);
                    }
                }

                foreach (TreeNode subNode in n.Nodes)
                {
                    queue.Enqueue(subNode);
                }
            }

            return ret;
        }
    }

    private void OnBtnSearchClicked(object sender, EventArgs e)
    {
        DoSearch();
    }

    private void btnCollapseAll_Click(object sender, EventArgs e)
    {
        treeMain.CollapseAll();
    }

    private void OnBranchCriterionChanged(object? sender, EventArgs e)
    {
        _searchCriteriaChanged = true;
    }

    private void TxtBranchCriterion_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        OnBtnSearchClicked(this, EventArgs.Empty);
        e.Handled = true;
    }

    public override bool ProcessHotkey(Keys keyData)
    {
        if (_txtBranchCriterion.ContainsFocus && IsTextEditKey(keyData))
        {
            return false;
        }

        return base.ProcessHotkey(keyData);
    }

    protected override bool ExecuteCommand(int cmd)
    {
        switch ((Command)cmd)
        {
            case Command.Delete:
            {
                LocalBranchNode[] selectedBranches = [.. GetSelectedNodes().OfType<LocalBranchNode>()];
                if (selectedBranches.Length > 1)
                {
                    string[] branches =
                    [
                        .. selectedBranches
                            .Where(branch => !branch.IsCurrent)
                            .Select(branch => branch.FullPath)
                            .Distinct()
                    ];

                    if (branches.Length > 0)
                    {
                        UICommands.StartDeleteBranchDialog(treeMain.FindForm(), branches);
                    }

                    return true;
                }

                Node.OnNode<Node>(treeMain.SelectedNode, node => node.OnDelete());
                return true;
            }

            case Command.Rename:
                Node.OnNode<Node>(treeMain.SelectedNode, node => node.OnRename());
                return true;

            case Command.Search:
                OnBtnSearchClicked(this, EventArgs.Empty);
                return true;

            case Command.MultiSelect:
            case Command.MultiSelectWithChildren:
                OnNodeClick(this, new TreeNodeMouseClickEventArgs(treeMain.SelectedNode, MouseButtons.Left, clicks: 1, x: 0, y: 0));
                return true;
            default: return base.ExecuteCommand(cmd);
        }
    }

    private void OnNodeSelected(object? sender, TreeViewEventArgs e)
    {
        Node.OnNode<Node>(e.Node, node =>
        {
            // prevent selection of refs hidden from the revision grid by filtering
            if (node is not BaseRevisionNode revNode || revNode.Visible)
            {
                node.OnSelected();
            }
        });
    }

    private IEnumerable<NodeBase> GetSelectedNodes()
        => _rootNodes.SelectMany(tree => tree.GetSelectedNodes());

    private void OnNodeClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        NodeBase? node = (NodeBase?)e.Node?.Tag;

        if (e.Button == MouseButtons.Right && node?.IsSelected is true)
        {
            return; // don't undo multi-selection on opening context menu, even without Ctrl
        }

        if (node is null)
        {
            return;
        }

        try
        {
            treeMain.BeginUpdate();
            SelectNode(node, multiple: ModifierKeys.HasFlag(Keys.Control), includingDescendants: ModifierKeys.HasFlag(Keys.Shift));

            if (node is Node clickable)
            {
                clickable.OnClick();
            }
        }
        finally
        {
            treeMain.EndUpdate();
        }
    }

    private void SelectNode(NodeBase node, bool multiple, bool includingDescendants)
    {
        if (multiple)
        {
            node.Select(!node.IsSelected, includingDescendants: includingDescendants);
        }
        else
        {
            // deselect all selected nodes
            foreach (NodeBase selected in GetSelectedNodes())
            {
                selected.Select(false);
            }

            node.Select(true); // and only select the clicked one
        }
    }

    private void OnNodeDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        // Don't consider-double clicking on the PlusMinus as a double-click event
        // for nodes in tree. This prevents opening inner submodules, for example,
        // when quickly collapsing/expanding them.
        TreeViewHitTestInfo hitTest = treeMain.HitTest(e.Location);
        if (hitTest.Location == TreeViewHitTestLocations.PlusMinus)
        {
            return;
        }

        // Don't use e.Node, when folding/unfolding a node,
        // e.Node won't be the one you double clicked, but a child node instead
        Node.OnNode<Node>(treeMain.SelectedNode, node => node.OnDoubleClick());
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor
    {
        private readonly RepoObjectsTree _repoObjectsTree;

        public TestAccessor(RepoObjectsTree repoObjectsTree)
        {
            _repoObjectsTree = repoObjectsTree;
        }

        public ContextMenuStrip ContextMenu => _repoObjectsTree.menuMain;
        public NativeTreeView TreeView => _repoObjectsTree.treeMain;
        public Tree BisectTree => _repoObjectsTree._bisectTree;
        public LocalBranchTree BranchTree => _repoObjectsTree._branchesTree;
        public WorktreeTree WorktreeTree => _repoObjectsTree._worktreeTree;
        public Tree TagTree => _repoObjectsTree._tagTree;

        public void AddTree(Tree tree) => _repoObjectsTree.AddTree(tree);

        public void RemoveTree(Tree tree) => _repoObjectsTree.RemoveTree(tree);

        public void SelectTree(Tree tree)
        {
            TreeView.SelectedNode = tree.TreeViewNode;
            _repoObjectsTree.SelectNode(tree, multiple: false, includingDescendants: false);
        }

        public void OpenContextMenu()
        {
            _repoObjectsTree.contextMenu_Opening(ContextMenu, new CancelEventArgs());
            _repoObjectsTree.contextMenu_Opened(ContextMenu, new EventArgs());
        }

        public bool ExecuteCommand(Command command)
            => _repoObjectsTree.ExecuteCommand((int)command);

        /// <summary>Simulates a left click on the <see cref="TreeNode"/> in <see cref="TreeView"/>
        /// identified by the path of <paramref name="nodeTexts"/> for UI tests.</summary>
        /// <typeparam name="TExpected">The expected type of the selected node. The type of the returned node will be validated against this.</typeparam>
        /// <param name="nodeTexts">The path of node texts used to select a single node starting from the first tree level.</param>
        /// <param name="multiple">Whether to select multiple; simulates holding <see cref="Keys.Control"/> while clicking.</param>
        /// <param name="includingDescendants">Whether to include descendants in the multi-selection;
        /// simulates holding <see cref="Keys.Shift"/> while clicking.</param>
        /// <exception cref="ArgumentException">Thrown if either <paramref name="nodeTexts"/> don't point to an existing node
        /// or the selected node is not of type <typeparamref name="TExpected"/>.</exception>
        public void SelectNode<TExpected>(string[] nodeTexts, bool multiple = false, bool includingDescendants = false) where TExpected : Node
        {
            IEnumerable<TreeNode> nodes = TreeView.Nodes.Cast<TreeNode>();
            TreeNode? node = null;

            foreach (string text in nodeTexts)
            {
                node = nodes.SingleOrDefault(n => n.Text == text) ?? throw new ArgumentException(
                        $"Node '{text}' not found. Available nodes on this level: " + nodes.Select(n => n.Text).Join(", "),
                        nameof(nodeTexts));
                nodes = node.Nodes.Cast<TreeNode>();
            }

            if (node?.Tag?.GetType() != typeof(TExpected))
            {
                throw new ArgumentException($"The selected node is of type {node?.Tag?.GetType()} instead of the expected type {typeof(TExpected)}.", nameof(TExpected));
            }

            TreeView.SelectedNode = node; // simulates a node click well enough for UI tests
            _repoObjectsTree.SelectNode((NodeBase)node.Tag, multiple, includingDescendants);
        }

        public void ReorderTreeNode(TreeNode node, bool up)
        {
            _repoObjectsTree.ReorderTreeNode(node, up);
        }

        public void SetTreeVisibleByIndex(int index, bool visible)
        {
            Tree tree = _repoObjectsTree.GetTreeToPositionIndex().FirstOrDefault(kvp => kvp.Value == index).Key;

            if (tree.TreeViewNode.IsVisible == visible)
            {
                return;
            }

            if (visible)
            {
                _repoObjectsTree.AddTree(tree);
            }
            else
            {
                _repoObjectsTree.RemoveTree(tree);
            }
        }
    }
}
