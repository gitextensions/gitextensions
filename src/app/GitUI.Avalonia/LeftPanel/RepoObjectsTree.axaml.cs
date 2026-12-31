using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.LeftPanel.ContextMenu;
using GitUI.LeftPanel.Interfaces;
using GitUI.Properties;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;

using ResourceManager;
using Keys = Avalonia.Input.KeyModifiers;
using TreeNode = Avalonia.Controls.TreeViewItem;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.LeftPanel;

public sealed partial class RepoObjectsTree : GitModuleControl
{
    public const string HotkeySettingsName = "LeftPanel";
    private readonly Dictionary<RepoAction, MenuItem> _actionItems = [];
    private readonly CancellationTokenSequence _selectionCancellationTokenSequence = new();
    private readonly CancellationTokenSequence _bisectCancellationTokenSequence = new();
    private readonly TranslationString _searchTooltip = new("Search");

    private readonly NativeTreeViewDoubleClickDecorator _doubleClickDecorator;
    private readonly NativeTreeViewExplorerNavigationDecorator _explorerNavigationDecorator;
    private readonly NativeTreeScrollAdapter _scrollAdapter;

    private readonly List<Tree> _rootNodes = [];
    private readonly SearchControl<string> _txtBranchCriterion;
    private LocalBranchTree _branchesTree = null!;
    private RemoteBranchTree _remotesTree = null!;
    private TagTree _tagTree = null!;
    private StashTree _stashTree = null!;
    private SubmoduleTree _submoduleTree = null!;
    private WorktreeTree _worktreeTree = null!;
    private BisectTree _bisectTree = null!;
    private List<TreeViewItem>? _searchResult;
    private ISubmoduleStatusProvider? _submoduleStatusProvider;
    private int _selectionUpdateDepth;
    private KeyModifiers _selectionModifiers;

    /// <summary>Occurs when the selected node changes.</summary>
    public event EventHandler? NodeSelectionChanged;

    /// <summary>Gets the ref of the selected node, or <see langword="null"/> for group nodes.</summary>
    public IGitRef? SelectedRef => (SelectedNode as BaseRevisionNode)?.GitRef;

    /// <summary>Gets the object id represented by the selected ref or stash node.</summary>
    public ObjectId? SelectedRevisionObjectId
        => SelectedNode switch
        {
            BaseRevisionNode { GitRef: not null } revisionNode => revisionNode.ObjectId,
            BisectNode bisectNode => bisectNode.ObjectId,
            StashNode stashNode => stashNode.ObjectId,
            WorktreeNode worktreeNode => worktreeNode.ObjectId,
            _ => null,
        };

    internal NodeBase? SelectedNode => (treeMain.SelectedItem as TreeViewItem)?.Tag as NodeBase;

    private StashNode? SelectedStashNode => SelectedNode as StashNode;

    private WorktreeNode? SelectedWorktreeNode => SelectedNode as WorktreeNode;

    internal KeyModifiers SelectionModifiers => _selectionModifiers;
    private Action<string?> _filterRevisionGridBySpaceSeparatedRefs = null!;
    private IAheadBehindDataProvider? _aheadBehindDataProvider;
    private bool _searchCriteriaChanged;
    private ICheckRefs _refsSource = null!;
    private IRevisionGridInfo _revisionGridInfo = null!;

    internal void UpdateNodes(Action update)
    {
        // WinForms suppresses node selection callbacks with Tree.IgnoreSelectionChangedEvent.
        // Avalonia raises them on the owning TreeView, including removal during a nested reload.
        _selectionUpdateDepth++;
        try
        {
            update();
        }
        finally
        {
            _selectionUpdateDepth--;
        }
    }

    // Avalonia's Ctrl-click toggles its caret even in single-selection mode. Native
    // TreeView keeps that caret independent of the source's underlined logical flags.
    // SearchControl already uses Highlight and HotTrack as dynamic system roles for hover and focus.
    public RepoObjectsTree()
    {
        InitializeComponent();
        NativeToolStrip.ConfigureFixedImageToolbar(leftPanelToolStrip);
        btnSearch.ConfigureNativeFlatImageAutoSize();
        _scrollAdapter = new NativeTreeScrollAdapter(treeMain);
        _txtBranchCriterion = CreateSearchBox();
        Grid.SetColumn(_txtBranchCriterion, 0);
        branchSearchPanel.Children.Add(_txtBranchCriterion);
        tsbCollapseAll.Icon = Images.CollapseAll.AdaptLightness();
        HotkeysEnabled = true;
        RegisterContextActions();
        treeMain.AddHandler(InputElement.KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);

        _doubleClickDecorator = new NativeTreeViewDoubleClickDecorator(treeMain);
        _doubleClickDecorator.BeforeDoubleClickExpandCollapse += BeforeDoubleClickExpandCollapse;
        _ = new NativeTreeKeyboardAdapter(treeMain, isUpdating: () => _selectionUpdateDepth != 0);
        _explorerNavigationDecorator = new NativeTreeViewExplorerNavigationDecorator(treeMain);
        _explorerNavigationDecorator.AfterSelect += OnNodeSelected;

        treeMain.AddHandler(InputElement.PointerPressedEvent, OnNodeClick, RoutingStrategies.Tunnel, handledEventsToo: true);
        treeMain.AddHandler(InputElement.DoubleTappedEvent, OnNodeDoubleClick, RoutingStrategies.Bubble, handledEventsToo: true);
        menuMain.Opening += contextMenu_Opening;
        menuMain.Opened += contextMenu_Opened;
        tsbCollapseAll.Click += btnCollapseAll_Click;
        tsbShowBranches.Click += tsbShowBranches_Click;
        tsbShowRemotes.Click += tsbShowRemotes_Click;
        tsbShowWorktrees.Click += tsbShowWorktrees_Click;
        tsbShowTags.Click += tsbShowTags_Click;
        tsbShowSubmodules.Click += tsbShowSubmodules_Click;
        tsbShowStashes.Click += tsbShowStashes_Click;
        btnSearch.Click += OnBtnSearchClicked;

        tsbShowBranches.IsChecked = AppSettings.RepoObjectsTreeShowBranches;
        tsbShowRemotes.IsChecked = AppSettings.RepoObjectsTreeShowRemotes;
        tsbShowWorktrees.IsChecked = AppSettings.RepoObjectsTreeShowWorktrees;
        tsbShowTags.IsChecked = AppSettings.RepoObjectsTreeShowTags;
        tsbShowSubmodules.IsChecked = AppSettings.RepoObjectsTreeShowSubmodules;
        tsbShowStashes.IsChecked = AppSettings.RepoObjectsTreeShowStashes;

        AttachedToLogicalTree += (_, _) => _submoduleTree?.Attach(_submoduleStatusProvider);
        DetachedFromLogicalTree += (_, _) =>
        {
            _selectionCancellationTokenSequence.CancelCurrent();
            _bisectCancellationTokenSequence.CancelCurrent();
            _submoduleTree?.Detach();
        };

        InitializeComplete();
        toolTip.Content = _searchTooltip.Text;
        ToolTip.SetTip(tsbCollapseAll, ToolTip.GetTip(mnubtnCollapse));
        ToolTip.SetTip(tsbShowBranches, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowBranches.Content!));
        ToolTip.SetTip(tsbShowRemotes, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowRemotes.Content!));
        ToolTip.SetTip(tsbShowWorktrees, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowWorktrees.Content!));
        ToolTip.SetTip(tsbShowTags, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowTags.Content!));
        ToolTip.SetTip(tsbShowSubmodules, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowSubmodules.Content!));
        ToolTip.SetTip(tsbShowStashes, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)tsbShowStashes.Content!));

        return;

        SearchControl<string> CreateSearchBox()
        {
            SearchControl<string> search = new(SearchForBranch, onSizeChanged: size => { })
            {
                Name = "txtBranchCritierion",
                Height = 23,
                Margin = default,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            search[!BackgroundProperty] = new DynamicResourceExtension("GitExtensionsTransparentBrush");
            KeyboardNavigation.SetTabIndex(search, 1);
            search.OnTextEntered += () =>
            {
                OnBranchCriterionChanged(this, EventArgs.Empty);
                OnBtnSearchClicked(this, EventArgs.Empty);
            };
            search.TextChanged += OnBranchCriterionChanged;
            search.KeyDown += TxtBranchCriterion_KeyDown;

            search.SearchBoxBorderStyle = WinFormsShims.BorderStyle.FixedSingle;

            search.SearchBoxBorderDefaultColor = AvaloniaThemeResources.GetThemeColor("GitExtensionsBranchSearchBorderBrush");

            return search;

            IEnumerable<string> SearchForBranch(string arg)
            {
                return CollectFilterCandidates()
                    .Where(r => r.Contains(arg, StringComparison.OrdinalIgnoreCase));
            }

            IEnumerable<string> CollectFilterCandidates()
            {
                foreach (TreeViewItem rootNode in treeMain.Items.Cast<TreeViewItem>())
                {
                    foreach (string candidate in CollectFromNodes(rootNode.Items.Cast<TreeViewItem>()))
                    {
                        yield return candidate;
                    }
                }

                static IEnumerable<string> CollectFromNodes(IEnumerable<TreeViewItem> nodes)
                {
                    foreach (TreeViewItem node in nodes)
                    {
                        if (node.Tag is BaseRevisionNode branch)
                        {
                            if (!branch.HasChildren)
                            {
                                yield return branch.FullPath;
                            }
                        }
                        else
                        {
                            yield return node.GetText();
                        }

                        foreach (string candidate in CollectFromNodes(node.Items.Cast<TreeViewItem>()))
                        {
                            yield return candidate;
                        }
                    }
                }
            }
        }
    }

    private void BeforeDoubleClickExpandCollapse(object? sender, CancelEventArgs e)
    {
        // If node is an inner node, and overrides OnDoubleClick, then disable expand/collapse
        TreeViewItem? item = treeMain.SelectedItem as TreeViewItem;
        if (item?.Tag is Node { HasChildren: true } node
            && IsOverride(node.GetType().GetMethod(nameof(Node.OnDoubleClick), BindingFlags.Instance | BindingFlags.NonPublic)))
        {
            e.Cancel = true;
        }

        return;

        static bool IsOverride(MethodInfo? method)
            => method is not null && method.GetBaseDefinition().DeclaringType != method.DeclaringType;
    }

    private void PrepareForModuleChange()
    {
        _selectionCancellationTokenSequence.CancelCurrent();
        _bisectCancellationTokenSequence.CancelCurrent();
        ClearSearchResults();
        if (treeMain.SelectedItems is not null)
        {
            treeMain.SelectedItems.Clear();
        }
        else
        {
            treeMain.SelectedItem = null;
        }

        foreach (Tree tree in _rootNodes)
        {
            foreach (NodeBase node in tree.GetSelectedNodes().ToArray())
            {
                node.Select(false);
            }
        }
    }

    public void Initialize(
        IAheadBehindDataProvider? aheadBehindDataProvider,
        Action<string?> filterRevisionGridBySpaceSeparatedRefs,
        ICheckRefs refsSource,
        IRevisionGridInfo revisionGridInfo)
    {
        _aheadBehindDataProvider = aheadBehindDataProvider;
        _filterRevisionGridBySpaceSeparatedRefs = filterRevisionGridBySpaceSeparatedRefs;
        _refsSource = refsSource;
        _revisionGridInfo = revisionGridInfo;

        // This lazily sets the command source, invoking OnUICommandsSourceSet, which is required for setting up
        // notifications for each Tree.
        _ = UICommandsSource;
    }

    // Native Browse instances pass their own provider before attaching the trees.
    internal void BindSubmoduleStatusProvider(ISubmoduleStatusProvider? provider)
    {
        _submoduleStatusProvider = provider;
        _submoduleTree?.Attach(provider);
    }

    /// <summary>
    /// FormBrowse refreshing the left panel when refreshing the grid.
    /// (Update the objects in the panel.)
    /// </summary>
    /// <param name="getRefs">Function to get refs.</param>
    /// <param name="getStashRevs">Lazy accessor for stash commits.</param>
    /// <param name="worktrees">The worktree fetch shared with the caller, so the worktrees are not fetched twice.</param>
    /// <param name="forceRefresh">Refresh may be required as references may have been changed.</param>
    public void RefreshRevisionsLoading(
        Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs,
        Lazy<IReadOnlyCollection<GitRevision>> getStashRevs,
        Task<IReadOnlyList<GitWorktree>> worktrees,
        bool forceRefresh)
    {
        _branchesTree.Refresh(getRefs);
        _remotesTree.Refresh(getRefs);
        _worktreeTree.Refresh(worktrees);
        _tagTree.Refresh(getRefs);
        _stashTree.Refresh(getStashRevs);
        RefreshBisectTree(getRefs);
    }

    // Native tree state uses the stable node name/path, not its changing branch/status text.
    internal static string GetNodeIdentity(NodeBase node)
        => $"{node.GetType().Name}:{node switch
        {
            SubmoduleNode submodule => submodule.Info.Path,
            WorktreeFolderNode folder => folder.Directory,
            _ => node.SearchText,
        }}";

    internal TreeSelectionState CaptureSelectionState(NodeBase root)
    {
        NodeBase[] descendants = [.. root.DescendantsAndSelf()];
        HashSet<string> identities =
        [
            .. descendants.Where(node => node.IsSelected)
                .Select(GetNodeIdentity),
        ];
        string? highlightedNode = SelectedNode is { } caret && descendants.Any(node => ReferenceEquals(node, caret))
            ? GetNodeIdentity(caret) : null;
        return new TreeSelectionState(identities, highlightedNode);
    }

    internal void RestoreSelectionState(NodeBase root, TreeSelectionState state)
    {
        foreach (NodeBase node in root.DescendantsAndSelf())
        {
            string identity = GetNodeIdentity(node);
            if (state.SelectedNodes.Contains(identity))
            {
                node.Select(true);
            }

            if (identity == state.HighlightedNode)
            {
                treeMain.SelectedItem = node is not BaseRevisionNode || node.Visible ? node.TreeViewNode : null;
            }
        }
    }

    internal static Control CreateHeader(string caption, IImage? icon, bool isBold = false, bool isItalic = false)
        => new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,

            // The native image/text slots leave three DIPs before the text rectangle.
            Spacing = 3,
            Children =
            {
                NativeTreeNodeExtensions.CreateImage(icon),
                new NativeTreeTextBlock
                {
                    // Live Nodes.FillTreeViewNode updates cache the styled HFONT extent;
                    // the pre-show native item cache is a separate ambient-font route.
                    UsesNodeFontForMeasurement = isBold || isItalic,
                    UsesAmbientFont = !isBold && !isItalic,
                    FontFamily = new FontFamily(AppSettings.Font.Name),
                    FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size),
                    FontWeight = isBold ? FontWeight.Bold : FontWeight.Normal,
                    FontStyle = isItalic ? FontStyle.Italic : FontStyle.Normal,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Text = caption,
                },
            },
        };

    internal int GetTreePosition(RepoTreeKind kind)
        => kind switch
        {
            RepoTreeKind.Branches => AppSettings.RepoObjectsTreeBranchesIndex,
            RepoTreeKind.Remotes => AppSettings.RepoObjectsTreeRemotesIndex,
            RepoTreeKind.Worktrees => AppSettings.RepoObjectsTreeWorktreesIndex,
            RepoTreeKind.Tags => AppSettings.RepoObjectsTreeTagsIndex,
            RepoTreeKind.Submodules => AppSettings.RepoObjectsTreeSubmodulesIndex,
            RepoTreeKind.Stashes => AppSettings.RepoObjectsTreeStashesIndex,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    internal void SetTreePosition(RepoTreeKind kind, int value)
    {
        switch (kind)
        {
            case RepoTreeKind.Branches: AppSettings.RepoObjectsTreeBranchesIndex.Value = value; break;
            case RepoTreeKind.Remotes: AppSettings.RepoObjectsTreeRemotesIndex.Value = value; break;
            case RepoTreeKind.Worktrees: AppSettings.RepoObjectsTreeWorktreesIndex.Value = value; break;
            case RepoTreeKind.Tags: AppSettings.RepoObjectsTreeTagsIndex.Value = value; break;
            case RepoTreeKind.Submodules: AppSettings.RepoObjectsTreeSubmodulesIndex.Value = value; break;
            case RepoTreeKind.Stashes: AppSettings.RepoObjectsTreeStashesIndex.Value = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    internal bool GetTreeVisibility(RepoTreeKind kind)
        => kind switch
        {
            RepoTreeKind.Branches => AppSettings.RepoObjectsTreeShowBranches,
            RepoTreeKind.Remotes => AppSettings.RepoObjectsTreeShowRemotes,
            RepoTreeKind.Worktrees => AppSettings.RepoObjectsTreeShowWorktrees,
            RepoTreeKind.Tags => AppSettings.RepoObjectsTreeShowTags,
            RepoTreeKind.Submodules => AppSettings.RepoObjectsTreeShowSubmodules,
            RepoTreeKind.Stashes => AppSettings.RepoObjectsTreeShowStashes,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    internal void SetTreeVisibility(RepoTreeKind kind, bool value)
    {
        switch (kind)
        {
            case RepoTreeKind.Branches: AppSettings.RepoObjectsTreeShowBranches.Value = value; break;
            case RepoTreeKind.Remotes: AppSettings.RepoObjectsTreeShowRemotes.Value = value; break;
            case RepoTreeKind.Worktrees: AppSettings.RepoObjectsTreeShowWorktrees.Value = value; break;
            case RepoTreeKind.Tags: AppSettings.RepoObjectsTreeShowTags.Value = value; break;
            case RepoTreeKind.Submodules: AppSettings.RepoObjectsTreeShowSubmodules.Value = value; break;
            case RepoTreeKind.Stashes: AppSettings.RepoObjectsTreeShowStashes.Value = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    internal void ApplyRoots()
    {
        foreach (NodeBase node in _rootNodes.SelectMany(tree => tree.DescendantsAndSelf()))
        {
            node.TreeViewNode.Classes.Set("leaf-node", !node.HasChildren);
        }

        TreeViewItem[] visibleRoots =
        [
            .. _rootNodes.OfType<BisectTree>().Select(tree => tree.TreeViewNode),
            .. _rootNodes
                .Where(tree => tree is not BisectTree && tree.IsEnabled)
                .OrderBy(tree => tree.PositionIndex)
                .ThenBy(tree => tree.Kind)
                .Select(tree => tree.TreeViewNode),
        ];

        // WinForms visibility updates leave existing roots attached. Resetting an
        // identical Avalonia ItemsSource would instead invalidate the restored caret.
        // SearchControl enumerates these attached items after switching back to the UI thread.
        if (!treeMain.Items.Cast<TreeViewItem>().SequenceEqual(visibleRoots))
        {
            treeMain.ItemsSource = visibleRoots;
        }

        // Avalonia keeps all root models registered, even when their items are hidden.
        foreach (Tree tree in _rootNodes)
        {
            if (visibleRoots.Contains(tree.TreeViewNode))
            {
                tree.Attached();
            }
            else
            {
                tree.Detached();
            }
        }

        // Framework constraint: Avalonia keeps a removed item selected, where the native tree drops it.
        TreeViewItem? shownRoot = treeMain.SelectedItem as TreeViewItem;
        while (shownRoot?.Parent is TreeViewItem parent)
        {
            shownRoot = parent;
        }

        if (shownRoot is not null && !visibleRoots.Contains(shownRoot))
        {
            treeMain.SelectedItem = null;
        }
    }

    private void ToggleTree(RepoTreeKind kind, bool show)
    {
        SetTreeVisibility(kind, show);
        ClearSearchResults();
        ApplyRoots();
    }

    /// <summary>
    /// FormBrowse refreshing the left panel after updating the grid.
    /// (Update the visibility for left panel objects.)
    /// </summary>
    public void RefreshRevisionsLoaded()
    {
        if (_rootNodes.Count == 0)
        {
            return;
        }

        // Some refs may not be visible
        _branchesTree.UpdateVisibility();
        _remotesTree.UpdateVisibility();
        _tagTree.UpdateVisibility();
        _stashTree.UpdateVisibility();
        _bisectTree.UpdateVisibility();
        ApplyRoots();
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
        RefreshRevisionsLoaded();
    }

    public void ReloadHotkeys()
    {
        LoadHotkeys(HotkeySettingsName);
    }

    public void SelectionChanged(IReadOnlyList<GitRevision> selectedRevisions)
    {
        // If we arrived here through the chain of events after selecting a node in the tree,
        // and the selected revision is the one we have selected - do nothing.
        if ((selectedRevisions.Count == 0 && SelectedNode is null)
            || (selectedRevisions.Count == 1 && selectedRevisions[0].ObjectId == SelectedRevisionObjectId))
        {
            return;
        }

        CancellationToken cancellationToken = _selectionCancellationTokenSequence.Next();
        GitRevision? selectedRevision = selectedRevisions.FirstOrDefault();
        string? selectedGuid = selectedRevision is null
            ? null
            : selectedRevision.IsArtificial ? "HEAD" : selectedRevision.Guid;

        ThreadHelper.FileAndForget(async () =>
        {
            HashSet<string> mergedBranches = selectedGuid is null
                ? []
                : [.. await Module.GetMergedBranchesAsync(
                    includeRemote: true,
                    fullRefname: true,
                    commit: selectedGuid,
                    cancellationToken)];

            selectedRevision?.Refs.ForEach(gitRef => mergedBranches.Remove(gitRef.CompleteName));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _branchesTree?.DescendantsAndSelf()
                    .OfType<BaseBranchLeafNode>()
                    .ForEach(node => node.IsMerged = mergedBranches.Contains(GitRefName.RefsHeadsPrefix + node.FullPath));
                _remotesTree?.DescendantsAndSelf()
                    .OfType<BaseBranchLeafNode>()
                    .ForEach(node => node.IsMerged = mergedBranches.Contains(GitRefName.RefsRemotesPrefix + node.FullPath));
            });
        });

        // Local or remote branch nodes or tag nodes
    }

    public void SelectGitRef(string gitRef)
    {
        // Worktree folders are shown like branch folders, but they are not refs.
        // Avalonia retains hidden roots in registration order. Search the displayed roots in their current order.
        BaseRevisionNode? node = treeMain.Items.Cast<TreeViewItem>()
            .SelectMany(root => ((Tree)root.Tag!).DescendantsAndSelf())
            .OfType<BaseRevisionNode>()
            .FirstOrDefault(revisionNode => revisionNode is not WorktreeFolderNode && revisionNode.FullPath == gitRef);
        if (node is null)
        {
            return;
        }

        SelectNode(node, multiple: false, includingDescendants: false);
        EnsureVerticallyVisible(node.TreeViewNode);
        treeMain.SelectedItem = node.TreeViewNode;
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
    // Avalonia keeps hidden roots registered and exposes collapsed branches through the model.
    private LocalBranchNode? FindBranch(WorktreeNode worktree)
        => worktree.Worktree is { HeadType: GitWorktreeHeadType.Branch, Branch: string branch } && treeMain.Items.Contains(_branchesTree.TreeViewNode)
            ? _branchesTree.DepthEnumerator<LocalBranchNode>().FirstOrDefault(node => node.FullPath == branch)
            : null;

    /// <summary>
    ///  Selects the node like a click does, expanding the folders and the tree containing it.
    /// </summary>
    private void RevealNode(Node node)
    {
        // Avalonia exposes parent items through the logical tree and uses IsExpanded for expansion.
        for (TreeNode? parent = node.TreeViewNode.Parent as TreeNode; parent is not null; parent = parent.Parent as TreeNode)
        {
            parent.IsExpanded = true;
        }

        SelectNode(node, multiple: false, includingDescendants: false);
        treeMain.SelectedItem = node.TreeViewNode;
        EnsureVerticallyVisible(node.TreeViewNode);
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();
        ReloadHotkeys();
    }

    // Avalonia releases control-owned resources through this override.
    protected override void DisposeCustomResources()
    {
        _doubleClickDecorator.BeforeDoubleClickExpandCollapse -= BeforeDoubleClickExpandCollapse;
        _explorerNavigationDecorator.AfterSelect -= OnNodeSelected;
        ((IDisposable)_txtBranchCriterion).Dispose();
        _selectionCancellationTokenSequence.Dispose();
        _bisectCancellationTokenSequence.Dispose();
        _branchesTree?.Dispose();
        _remotesTree?.Dispose();
        _tagTree?.Dispose();
        _submoduleTree?.Dispose();
        _stashTree?.Dispose();
        _worktreeTree?.Dispose();
        _bisectTree?.Dispose();
        base.DisposeCustomResources();
    }

    protected override void OnUICommandsSourceSet(IGitUICommandsSource source)
    {
        _selectionCancellationTokenSequence.CancelCurrent();

        base.OnUICommandsSourceSet(source);

        // Framework constraint: Avalonia raises selection changes on the owning TreeView, so the
        // module change clears every tree's selection inside the selection-notification boundary.
        source.UICommandsChanged += (_, _) => UpdateNodes(PrepareForModuleChange);

        CreateBranches();
        CreateRemotes();
        CreateWorktrees();
        CreateTags();
        CreateSubmodules();
        CreateStashes();
        CreateBisect();

        FixInvalidTreeToPositionIndices();
        ShowEnabledTrees();

        _submoduleStatusProvider ??= source.UICommands.GetService(typeof(ISubmoduleStatusProvider)) as ISubmoduleStatusProvider;
        _submoduleTree.Attach(_submoduleStatusProvider);
        if (source.UICommands.GetService(typeof(IHotkeySettingsLoader)) is not null)
        {
            OnRuntimeLoad();
        }
    }

    private static void AddTreeNodeToSearchResult(ICollection<TreeViewItem> ret, TreeViewItem node)
    {
        node.Classes.Remove("repo-search-cleared");
        node.Classes.Add("repo-search-result");
        node.Classes.Add("repo-search-foreground");
        ret.Add(node);
    }

    private void CreateBranches()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Branches, Images.BranchLocalRoot),
            Name = TranslatedStrings.Branches,
        };

        _branchesTree = new LocalBranchTree(rootNode, UICommandsSource, _aheadBehindDataProvider, _refsSource, _revisionGridInfo) { OwnerControl = this };
        AddTree(_branchesTree);
    }

    private void CreateRemotes()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Remotes, Images.BranchRemoteRoot),
            Name = TranslatedStrings.Remotes,
        };

        _remotesTree = new RemoteBranchTree(rootNode, UICommandsSource, _aheadBehindDataProvider, _refsSource) { OwnerControl = this };
        AddTree(_remotesTree);
    }

    private void CreateWorktrees()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Worktrees, Images.WorkTree),
            Name = TranslatedStrings.Worktrees,
        };

        _worktreeTree = new WorktreeTree(rootNode, UICommandsSource) { OwnerControl = this };
        _worktreeTree.BranchWorktreesChanged += worktreeByBranch => _branchesTree.SetWorktrees(worktreeByBranch);
        AddTree(_worktreeTree);
    }

    private void CreateTags()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Tags, Images.TagHorizontal),
            Name = TranslatedStrings.Tags,
        };

        _tagTree = new TagTree(rootNode, UICommandsSource, _refsSource) { OwnerControl = this };
        AddTree(_tagTree);
    }

    private void CreateSubmodules()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Submodules, Images.FolderSubmodule),
            Name = TranslatedStrings.Submodules,
        };

        _submoduleTree = new SubmoduleTree(rootNode, UICommandsSource) { OwnerControl = this };
        AddTree(_submoduleTree);
    }

    private void CreateStashes()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Stashes, Images.Stash),
            Name = TranslatedStrings.Stashes,
        };

        _stashTree = new StashTree(rootNode, UICommandsSource, _refsSource) { OwnerControl = this };
        AddTree(_stashTree);
    }

    private void CreateBisect()
    {
        TreeNode rootNode = new NativeTreeViewItem()
        {
            Header = CreateHeader(TranslatedStrings.Bisect, Images.Bisect),
            Name = TranslatedStrings.Bisect,
        };

        _bisectTree = new BisectTree(rootNode, UICommandsSource, _refsSource) { OwnerControl = this };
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
        // Add Tree's node in position index order. Because TreeNodeCollections cannot be sorted,
        // we create a list from it, sort it, then clear and re-add the nodes back to the collection.
        if (!_rootNodes.Contains(tree))
        {
            _rootNodes.Add(tree);
        }

        ApplyRoots();
    }

    internal void FocusTree()
        => treeMain.Focus();

    private void RemoveTree(Tree tree)
    {
        tree.Detached();
        _rootNodes.Remove(tree);
        ApplyRoots();
    }

    private void DoSearch()
    {
        _txtBranchCriterion.CloseDropdown();
        if (_searchCriteriaChanged && _searchResult?.Count is > 0)
        {
            _searchCriteriaChanged = false;
            ClearSearchResults();
            if (string.IsNullOrWhiteSpace(_txtBranchCriterion.Text))
            {
                _txtBranchCriterion.FocusSearchBox();
                return;
            }
        }

        string criterion = _txtBranchCriterion.Text ?? string.Empty;
        if ((_searchResult is null || _searchResult.Count == 0) && !string.IsNullOrWhiteSpace(criterion))
        {
            _searchResult = [];
            Queue<TreeViewItem> queue = new(treeMain.Items.Cast<TreeViewItem>());
            while (queue.TryDequeue(out TreeViewItem? item))
            {
                string text = item.Tag is BaseRevisionNode revisionNode
                    ? revisionNode.FullPath
                    : (item.Header as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? string.Empty;
                if (text.Contains(criterion, StringComparison.InvariantCultureIgnoreCase))
                {
                    AddTreeNodeToSearchResult(_searchResult, item);
                }

                foreach (TreeViewItem child in item.Items.Cast<TreeViewItem>())
                {
                    queue.Enqueue(child);
                }
            }
        }

        if (_searchResult?.Count is not > 0)
        {
            return;
        }

        TreeViewItem next = _searchResult[0];
        _searchResult.RemoveAt(0);
        _searchResult.Add(next);
        if (next.Tag is NodeBase node)
        {
            for (NodeBase? parent = node.Parent; parent is not null; parent = parent.Parent)
            {
                parent.TreeViewNode.IsExpanded = true;
            }
        }

        treeMain.SelectedItem = next;
        EnsureVerticallyVisible(next);
    }

    private void ClearSearchResults()
    {
        if (_searchResult is not null)
        {
            foreach (TreeViewItem item in _searchResult)
            {
                item.Classes.Remove("repo-search-result");
                item.Classes.Add("repo-search-cleared");
            }
        }

        _searchResult = null;
    }

    private void OnBtnSearchClicked(object? sender, EventArgs e)
    {
        DoSearch();
    }

    private void btnCollapseAll_Click(object? sender, EventArgs e)
    {
        foreach (TreeViewItem root in treeMain.Items.Cast<TreeViewItem>())
        {
            SetExpanded(root, expanded: false, recursive: true);
        }
    }

    private void OnBranchCriterionChanged(object? sender, EventArgs e)
    {
        _searchCriteriaChanged = true;
    }

    private void SetActionVisible(RepoAction action, bool enabled)
        => SetAction(action, visible: true, enabled: enabled);

    private void SetAction(RepoAction action, bool visible, bool enabled)
    {
        MenuItem item = _actionItems[action];
        item.IsVisible = visible;
        item.IsEnabled = visible && enabled;
    }

    private void ExecuteAction(RepoAction action)
    {
        switch (action)
        {
            case RepoAction.Filter:
                _filterRevisionGridBySpaceSeparatedRefs?.Invoke(string.Join(" ", GetSelectedNodes().OfType<IGitRefActions>().Select(node => node.FullPath)));
                break;
            case RepoAction.FetchBranch: ((RemoteBranchNode)SelectedNode!).Fetch(); break;
            case RepoAction.FetchMerge: ((RemoteBranchNode)SelectedNode!).FetchAndMerge(); break;
            case RepoAction.FetchCheckout: ((RemoteBranchNode)SelectedNode!).FetchAndCheckout(); break;
            case RepoAction.FetchRebase: ((RemoteBranchNode)SelectedNode!).FetchAndRebase(); break;
            case RepoAction.FetchCreate: ((RemoteBranchNode)SelectedNode!).FetchAndCreateBranch(); break;
            case RepoAction.CreateInFolder: ((BranchPathNode)SelectedNode!).CreateBranch(); break;
            case RepoAction.DeleteFolderBranches: ((BranchPathNode)SelectedNode!).DeleteAll(); break;
            case RepoAction.ManageRemotes: ((RemoteBranchTree)SelectedNode!).PopupManageRemotesForm(remoteName: null); break;
            case RepoAction.FetchAllRemotes: ((RemoteBranchTree)SelectedNode!).FetchAll(); break;
            case RepoAction.PruneAllRemotes: ((RemoteBranchTree)SelectedNode!).FetchPruneAll(); break;
            case RepoAction.ManageRemote: ((RemoteRepoNode)SelectedNode!).PopupManageRemotesForm(); break;
            case RepoAction.EnableRemote: ((RemoteRepoNode)SelectedNode!).Enable(fetch: false); break;
            case RepoAction.EnableRemoteAndFetch: ((RemoteRepoNode)SelectedNode!).Enable(fetch: true); break;
            case RepoAction.DisableRemote: ((RemoteRepoNode)SelectedNode!).Disable(); break;
            case RepoAction.FetchRemote: ((RemoteRepoNode)SelectedNode!).Fetch(); break;
            case RepoAction.PruneRemote: ((RemoteRepoNode)SelectedNode!).Prune(); break;
            case RepoAction.OpenRemoteUrl: ((RemoteRepoNode)SelectedNode!).OpenRemoteUrlInBrowser(); break;
            case RepoAction.OpenSubmodule: _submoduleTree.OpenSubmodule((SubmoduleNode)SelectedNode!); break;
            case RepoAction.OpenSubmoduleInGitExtensions: _submoduleTree.OpenSubmoduleInGitExtensions((SubmoduleNode)SelectedNode!); break;
            case RepoAction.ManageSubmodules: _submoduleTree.ManageSubmodules(this); break;
            case RepoAction.UpdateSubmodule: _submoduleTree.UpdateSubmodule(this, (SubmoduleNode)SelectedNode!); break;
            case RepoAction.SynchronizeSubmodules: _submoduleTree.SynchronizeSubmodules(this); break;
            case RepoAction.ResetSubmodule: _submoduleTree.ResetSubmodule(this, (SubmoduleNode)SelectedNode!); break;
            case RepoAction.StashSubmodule: _submoduleTree.StashSubmodule(this, (SubmoduleNode)SelectedNode!); break;
            case RepoAction.CommitSubmodule: _submoduleTree.CommitSubmodule(this, (SubmoduleNode)SelectedNode!); break;
            case RepoAction.Collapse:
                foreach (NodeBase node in GetSelectedNodes().HavingChildren().Collapsible())
                {
                    SetExpanded(node.TreeViewNode, expanded: false, recursive: true);
                }

                break;
            case RepoAction.Expand:
                foreach (NodeBase node in GetSelectedNodes().HavingChildren().Expandable())
                {
                    SetExpanded(node.TreeViewNode, expanded: true, recursive: true);
                }

                break;
            case RepoAction.MoveUp: ReorderTreeNode(SelectedNode!.TreeViewNode, up: true); break;
            case RepoAction.MoveDown: ReorderTreeNode(SelectedNode!.TreeViewNode, up: false); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    private void TxtBranchCriterion_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        OnBtnSearchClicked(this, EventArgs.Empty);
        e.Handled = true;
    }

    private static void SetExpanded(TreeViewItem item, bool expanded, bool recursive)
    {
        item.IsExpanded = expanded;
        if (!recursive)
        {
            return;
        }

        foreach (TreeViewItem child in item.Items.Cast<TreeViewItem>())
        {
            SetExpanded(child, expanded, recursive: true);
        }
    }

    internal void SelectTreeViewItem(TreeViewItem item)
        => treeMain.SelectedItem = item;

    internal void EnsureVerticallyVisible(TreeViewItem item)
    {
        if (item.Tag is NodeBase node)
        {
            for (NodeBase? parent = node.Parent; parent is not null; parent = parent.Parent)
            {
                parent.TreeViewNode.IsExpanded = true;
            }
        }

        _scrollAdapter.EnsureVerticallyVisible(item);
    }

    public override bool ProcessHotkey(WinFormsShims.Keys keyData)
    {
        if (_txtBranchCriterion.IsKeyboardFocusWithin && GitExtensionsControl.IsTextEditKey(keyData))
        {
            return false;
        }

        return base.ProcessHotkey(keyData);
    }

    protected override bool ExecuteCommand(int cmd)
    {
        TreeViewItem? selectedItem = treeMain.SelectedItem as TreeViewItem;
        switch ((Command)cmd)
        {
            case Command.Delete: Node.OnNode<Node>(selectedItem, node => node.OnDelete()); return true;
            case Command.Rename: Node.OnNode<Node>(selectedItem, node => node.OnRename()); return true;
            case Command.Search: DoSearch(); return true;
            case Command.MultiSelect:
            case Command.MultiSelectWithChildren:
                if (selectedItem?.Tag is not NodeBase node)
                {
                    return false;
                }

                node.Select(!node.IsSelected, includingDescendants: (Command)cmd == Command.MultiSelectWithChildren);
                return true;
            default: return base.ExecuteCommand(cmd);
        }
    }

    private void OnNodeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_selectionUpdateDepth != 0)
        {
            return;
        }

        // prevent selection of refs hidden from the revision grid by filtering
        if (SelectedNode is Node selectedNode
            && SelectedNode is not BaseRevisionNode { Visible: false })
        {
            selectedNode.OnSelected();
        }

        NodeSelectionChanged?.Invoke(this, EventArgs.Empty);
        Dispatcher.UIThread.Post(() => _selectionModifiers = KeyModifiers.None);
    }

    private IEnumerable<NodeBase> GetSelectedNodes()
        => _rootNodes.Where(tree => tree is BisectTree || tree.IsEnabled).SelectMany(tree => tree.GetSelectedNodes());

    private void OnNodeClick(object? sender, PointerPressedEventArgs e)
    {
        _selectionModifiers = e.KeyModifiers;
        TreeViewItem? item = GetTreeViewItem(e.Source);
        NodeBase? node = item?.Tag as NodeBase;
        bool rightButton = e.GetCurrentPoint(treeMain).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed;

        if (node is null || IsExpansionToggle(e.Source))
        {
            return;
        }

        item!.Focus(NavigationMethod.Pointer, e.KeyModifiers);
        treeMain.SelectedItem = item;
        e.Handled = true;
        if (rightButton && node.IsSelected)
        {
            return; // don't undo multi-selection on opening context menu, even without Ctrl
        }

        bool multiple = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        SelectNode(node, multiple, includingDescendants: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        if (node is Node clickable)
        {
            clickable.OnClick();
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
            foreach (NodeBase selected in GetSelectedNodes().ToArray())
            {
                selected.Select(false);
            }

            node.Select(true); // and only select the clicked one
        }
    }

    private void OnNodeDoubleClick(object? sender, TappedEventArgs e)
    {
        // Don't consider-double clicking on the PlusMinus as a double-click event
        // for nodes in tree. This prevents opening inner submodules, for example,
        // when quickly collapsing/expanding them.
        if (IsExpansionToggle(e.Source))
        {
            return;
        }

        // Don't use e.Node, when folding/unfolding a node,
        // e.Node won't be the one you double clicked, but a child node instead
        Node.OnNode<Node>(treeMain.SelectedItem as TreeViewItem, node => node.OnDoubleClick());
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
        => _selectionModifiers = e.KeyModifiers;

    private static TreeViewItem? GetTreeViewItem(object? source)
        => source as TreeViewItem ?? (source as Visual)?.FindAncestorOfType<TreeViewItem>();

    private static bool IsExpansionToggle(object? source)
        => source is ToggleButton || (source as Visual)?.FindAncestorOfType<ToggleButton>() is not null;

    internal TestAccessor GetTestAccessor()
        => new(this);

    private enum RepoAction
    {
        Filter,
        FetchBranch,
        FetchMerge,
        FetchCheckout,
        FetchRebase,
        FetchCreate,
        CreateInFolder,
        DeleteFolderBranches,
        ManageRemotes,
        FetchAllRemotes,
        PruneAllRemotes,
        ManageRemote,
        EnableRemote,
        EnableRemoteAndFetch,
        DisableRemote,
        FetchRemote,
        PruneRemote,
        OpenRemoteUrl,
        OpenSubmodule,
        OpenSubmoduleInGitExtensions,
        ManageSubmodules,
        UpdateSubmodule,
        SynchronizeSubmodules,
        ResetSubmodule,
        StashSubmodule,
        CommitSubmodule,
        Collapse,
        Expand,
        MoveUp,
        MoveDown,
    }

    internal readonly struct TestAccessor
    {
        private readonly RepoObjectsTree _repoObjectsTree;

        public TestAccessor(RepoObjectsTree repoObjectsTree)
        {
            _repoObjectsTree = repoObjectsTree;
        }

        public Avalonia.Controls.ContextMenu ContextMenu => _repoObjectsTree.menuMain;
        public TreeView TreeView => _repoObjectsTree.treeMain;
        public Tree BisectTree => _repoObjectsTree._bisectTree;
        public LocalBranchTree BranchTree => _repoObjectsTree._branchesTree;
        public WorktreeTree WorktreeTree => _repoObjectsTree._worktreeTree;
        public Tree TagTree => _repoObjectsTree._tagTree;

        public void AddTree(Tree tree) => _repoObjectsTree.AddTree(tree);

        public void RemoveTree(Tree tree) => _repoObjectsTree.RemoveTree(tree);

        public void SelectTree(Tree tree)
        {
            TreeView.SelectedItem = tree.TreeViewNode;
            _repoObjectsTree.SelectNode(tree, multiple: false, includingDescendants: false);
        }

        public void OpenContextMenu()
        {
            _repoObjectsTree.contextMenu_Opening(ContextMenu, new CancelEventArgs());
            _repoObjectsTree.contextMenu_Opened(ContextMenu, new EventArgs());
        }

        /// <summary>Simulates a left click on the <see cref="TreeNode"/> in <see cref="TreeView"/>
        /// identified by the path of <paramref name="nodeTexts"/> for UI tests.</summary>
        /// <typeparam name="TExpected">The expected type of the selected node. The type of the returned node will be validated against this.</typeparam>
        /// <param name="nodeTexts">The path of node texts used to select a single node starting from the first tree level.</param>
        /// <param name="multiple">Whether to select multiple; simulates holding <see cref="Keys.Control"/> while clicking.</param>
        /// <param name="includingDescendants">Whether to include descendants in the multi-selection;
        /// simulates holding <see cref="Keys.Shift"/> while clicking.</param>
        /// <exception cref="ArgumentException">Thrown if either <paramref name="nodeTexts"/> don't point to an existing node
        /// or the selected node is not of type <typeparamref name="TExpected"/>.</exception>
        public void SelectNode<TExpected>(string[] nodeTexts, bool multiple = false, bool includingDescendants = false)
            where TExpected : NodeBase
        {
            IEnumerable<TreeViewItem> nodes = _repoObjectsTree.treeMain.Items.Cast<TreeViewItem>();
            TreeViewItem? item = null;

            foreach (string text in nodeTexts)
            {
                item = nodes.SingleOrDefault(node => GetText(node) == text)
                    ?? throw new ArgumentException(
                        $"Node '{text}' not found. Available nodes on this level: "
                        + string.Join(", ", nodes.Select(GetText)),
                        nameof(nodeTexts));
                nodes = item.Items.Cast<TreeViewItem>();
            }

            if (item?.Tag?.GetType() != typeof(TExpected))
            {
                throw new ArgumentException($"The selected node is of type {item?.Tag?.GetType()} instead of the expected type {typeof(TExpected)}.", nameof(TExpected));
            }

            _repoObjectsTree.treeMain.SelectedItem = item;
            _repoObjectsTree.SelectNode((NodeBase)item.Tag, multiple, includingDescendants);

            // simulates a node click well enough for UI tests

            static string? GetText(TreeViewItem node)
                => (node.Header as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;
        }

        public void ReorderTreeNode(TreeNode node, bool up)
        {
            _repoObjectsTree.ReorderTreeNode(node, up);
        }

        public void SetTreeVisibleByIndex(int index, bool visible)
        {
            Tree tree = _repoObjectsTree.GetTreeToPositionIndex().FirstOrDefault(kvp => kvp.Value == index).Key;

            if (tree.IsEnabled == visible)
            {
                return;
            }

            // The portable tree shows the roots whose setting is enabled.
            _repoObjectsTree.ToggleTree(tree.Kind, visible);
        }
    }
}

internal readonly record struct TreeSelectionState(IReadOnlySet<string> SelectedNodes, string? HighlightedNode);

/// <summary>
/// Draws the dotted hierarchy lines supplied by the native WinForms tree but absent from
/// Avalonia's Fluent TreeView template.
/// </summary>
internal sealed class TreeConnectorControl : Control
{
    private const double ChevronCenter = 10;

    // The native glyph slot leaves two DIPs clear on each side of the 12-DIP hit target.
    private const double ChevronGap = 8;
    private static readonly DashStyle DottedLine = new([1, 1], 0);
    private (double Scale, double X, double Y) _phase = (1, 0, 0);
    private bool _hasChevron;

    public static readonly StyledProperty<double> IndentProperty =
        AvaloniaProperty.Register<TreeConnectorControl, double>(nameof(Indent), 19);

    public static readonly StyledProperty<bool> ShowRootLinesProperty =
        AvaloniaProperty.Register<TreeConnectorControl, bool>(nameof(ShowRootLines), true);

    static TreeConnectorControl()
    {
        AffectsRender<TreeConnectorControl>(IndentProperty, ShowRootLinesProperty);
    }

    public TreeConnectorControl()
    {
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        LayoutUpdated += OnLayoutUpdated;
    }

    public double Indent
    {
        get => GetValue(IndentProperty);
        set => SetValue(IndentProperty, value);
    }

    public bool ShowRootLines
    {
        get => GetValue(ShowRootLinesProperty);
        set => SetValue(ShowRootLinesProperty, value);
    }

    internal TreeViewItem? Item => this.FindAncestorOfType<TreeViewItem>();

    internal bool IsLastSibling
    {
        get
        {
            if (Item is not TreeViewItem item)
            {
                return true;
            }

            (int index, int count) = GetSiblingPosition(item);
            return index == count - 1;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        TreeViewItem? item = Item;
        if (item is null || Bounds.Height <= 0 || (!ShowRootLines && item.Level == 0))
        {
            return;
        }

        // GDI alternates one device pixel of ink and one clear pixel, starting at the tree client origin.
        // Using a DIP pen and restarting at the top of each row doubles dots on odd-height rows.
        // Snap after accounting for fractional borders. Rounding 1.5 and 28.5 to even would
        // restart an identical phase on the two sides of an odd-height row.
        (double scale, double phaseX, double phaseY) = _phase;
        int left = (int)Math.Floor(phaseX + 0.5);
        int rowTop = (int)Math.Floor(phaseY + 0.5);
        using DrawingContext.PushedState transform = context.PushTransform(
            new Matrix(1 / scale, 0, 0, 1 / scale, (left - phaseX) / scale, (rowTop - phaseY) / scale));
        Pen pen = new(GetConnectorBrush(), 1, DottedLine);
        double middle = Bounds.Height / 2;
        (int index, int count) = GetSiblingPosition(item);
        double origin = ShowRootLines ? ChevronCenter : ChevronCenter - Indent;
        double x = origin + (item.Level * Indent);
        double top = item.Level == 0 && index == 0 ? middle : 0;
        double bottom = index == count - 1 ? middle : Bounds.Height;

        foreach ((Avalonia.Point start, Avalonia.Point end) in GetCurrentItemLines(x, top, bottom, middle, _hasChevron))
        {
            DrawLine(start, end);
        }

        for (TreeViewItem? ancestor = GetParentItem(item);
             ancestor is not null && (ShowRootLines || ancestor.Level > 0);
             ancestor = GetParentItem(ancestor))
        {
            (int ancestorIndex, int ancestorCount) = GetSiblingPosition(ancestor);
            if (ancestorIndex < ancestorCount - 1)
            {
                double ancestorX = origin + (ancestor.Level * Indent);
                DrawLine(new Avalonia.Point(ancestorX, 0), new Avalonia.Point(ancestorX, Bounds.Height));
            }
        }

        void DrawLine(Avalonia.Point start, Avalonia.Point end)
        {
            if (start.X == end.X)
            {
                double x = Math.Round(start.X * scale) + 0.5;
                int first = NextEven(rowTop + (int)Math.Round(start.Y * scale)) - rowTop;
                int last = (int)Math.Round(end.Y * scale);
                if (first < last)
                {
                    context.DrawLine(pen, new Avalonia.Point(x, first), new Avalonia.Point(x, last));
                }
            }
            else
            {
                double y = NextEven(rowTop + (int)Math.Floor(start.Y * scale)) - rowTop + 0.5;
                int first = NextEven(left + (int)Math.Round(start.X * scale)) - left;
                int last = (int)Math.Round(end.X * scale);
                if (first < last)
                {
                    context.DrawLine(pen, new Avalonia.Point(first, y), new Avalonia.Point(last, y));
                }
            }
        }

        static int NextEven(int pixel) => (pixel + 1) & ~1;
    }

    internal static IEnumerable<(Avalonia.Point Start, Avalonia.Point End)> GetCurrentItemLines(
        double x,
        double top,
        double bottom,
        double middle,
        bool hasChevron)
    {
        if (!hasChevron)
        {
            yield return (new Avalonia.Point(x, top), new Avalonia.Point(x, bottom));
            yield return (new Avalonia.Point(x, middle), new Avalonia.Point(x + ChevronCenter, middle));
            yield break;
        }

        double upperEnd = Math.Min(bottom, middle - ChevronGap);
        if (top < upperEnd)
        {
            yield return (new Avalonia.Point(x, top), new Avalonia.Point(x, upperEnd));
        }

        double lowerStart = Math.Max(top, middle + ChevronGap);
        if (lowerStart < bottom)
        {
            yield return (new Avalonia.Point(x, lowerStart), new Avalonia.Point(x, bottom));
        }

        yield return (
            new Avalonia.Point(x + ChevronGap, middle),
            new Avalonia.Point(x + ChevronCenter, middle));
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // Expanding a preceding row can move this item without changing this control's bounds.
        if (!IsEffectivelyVisible || this.FindAncestorOfType<TreeView>() is not TreeView tree
            || this.TranslatePoint(default, tree) is not Avalonia.Point offset
            || offset.Y >= tree.Bounds.Height || offset.Y + Bounds.Height <= 0)
        {
            return;
        }

        // An outer border may put the tree itself between pixels. Its client starts at
        // the physical origin used by PointToScreen, even if the row starts half a pixel later.
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        Avalonia.Point origin = PixelStrokeAlignment.GetRenderOrigin(tree);
        PixelPoint client = PixelPoint.FromPoint(origin, scale);
        double x = ((origin.X + offset.X) * scale) - client.X;
        double y = ((origin.Y + offset.Y) * scale) - client.Y;
        (double, double, double) phase = (scale, x % 2, y % 2);

        // Deferred children can expose the chevron without moving or resizing the retained connector.
        bool hasChevron = TemplatedParent is TreeViewItem { ItemCount: > 0 };
        if (_phase != phase || _hasChevron != hasChevron)
        {
            _phase = phase;
            _hasChevron = hasChevron;
            InvalidateVisual();
        }
    }

    private static TreeViewItem? GetParentItem(TreeViewItem item)
        => item.GetVisualAncestors().OfType<TreeViewItem>().FirstOrDefault();

    private static (int Index, int Count) GetSiblingPosition(TreeViewItem item)
    {
        TreeViewItem? parentItem = GetParentItem(item);
        ItemCollection siblings = parentItem is not null
            ? parentItem.Items
            : item.GetVisualAncestors().OfType<TreeView>().First().Items;
        int index = siblings.IndexOf(item);
        if (index < 0 && item.DataContext is not null)
        {
            // Data-bound TreeViews store the model in Items and generate TreeViewItem
            // containers. Native sibling lines follow the model order, not realization order.
            index = siblings.IndexOf(item.DataContext);
        }

        return (Math.Max(index, 0), siblings.Count);
    }

    private IBrush GetConnectorBrush()
        => AvaloniaThemeResources.GetThemeBrush("GitExtensionsTreeConnectorBrush", ActualThemeVariant);
}
