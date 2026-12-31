using System.Collections.Frozen;
using System.ComponentModel;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Utils;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Git;
using GitExtUtils;
using GitUI.Avatars;
using GitUI.BuildServerIntegration;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.RevisionGrid.Graph.Rendering;
using GitUIPluginInterfaces;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using ResourceManager.Hotkey;
using DrawingPoint = System.Drawing.Point;
using Keys = GitExtensions.Shims.WinForms.Keys;
using ToolStripDropDownItem = GitUI.Compat.WinFormsControls.ToolStripDropDownItem;
using ToolStripMenuItem = GitUI.Compat.WinFormsControls.ToolStripMenuItem;
using ToolStripSeparator = GitUI.Compat.WinFormsControls.ToolStripSeparator;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI;

public enum RevisionGraphDrawStyle
{
    Normal,
    DrawNonRelativesGray,
    HighlightSelected
}

public enum SortDirection
{
    Ascending,
    Descending
}

public sealed partial class RevisionGridControl : GitModuleControl, ICheckRefs, IRevisionGridInfo, IRevisionGridFilter, IRevisionGridUpdate
{
    /// <summary>Occurs when the selected revision is double-clicked.</summary>
    // Mnemonics:
    // A manipulateCommitToolStripMenuItem
    // B openBuildReportToolStripMenuItem
    // C Copy to clipboard
    // D deleteBranchToolStripMenuItem, deleteTagToolStripMenuItem, dropStashToolStripMenuItem
    // E renameBranchToolStripMenuItem
    // F
    // G createTagToolStripMenuItem
    // H tsmiPushBranch
    // I archiveRevisionToolStripMenuItem
    // J
    // K checkoutBranchToolStripMenuItem
    // L tsmiSelectInLeftPanel
    // M mergeBranchToolStripMenuItem
    // N navigateToolStripMenuItem
    // O resetAnotherBranchToHereToolStripMenuItem, tsmiOtherActions
    // P compareToolStripMenuItem
    // Q
    // R rebaseOnToolStripMenuItem
    // S runScriptToolStripMenuItem, popStashToolStripMenuItem
    // T checkoutRevisionToolStripMenuItem
    // U resetCurrentBranchToHereToolStripMenuItem
    // V revertCommitToolStripMenuItem
    // W openPullRequestPageStripMenuItem
    // X createNewBranchToolStripMenuItem
    // Y cherryPickCommitToolStripMenuItem, applyStashToolStripMenuItem
    // Z
    public event EventHandler<DoubleClickRevisionEventArgs>? DoubleClickRevision;

    /// <inheritdoc />
    public event EventHandler<FilterChangedEventArgs>? FilterChanged;

    /// <summary>
    ///  Occurs when the selected revision changes.
    /// </summary>
    public event EventHandler? SelectionChanged;

    public event EventHandler? ArtificialChanged;

    /// <summary>
    ///  Occurs whenever the revision graph has started loading the data.
    /// </summary>
    public event EventHandler<RevisionLoadEventArgs>? RevisionsLoading;

    /// <summary>
    ///  Occurs whenever the revision graph has been populated with the data.
    /// </summary>
    public event EventHandler<RevisionLoadEventArgs>? RevisionsLoaded;

    private const int RowSpacing = 9;

    /// <summary>
    ///  Occurs whenever a user toggles between the artificial and the HEAD commits
    ///  via the navigation menu item or the shortcut command.
    /// </summary>
    public event EventHandler? ToggledBetweenArtificialAndHeadCommits;
    public static readonly string HotkeySettingsName = "RevisionGrid";

    private readonly List<ColumnProvider> _columnProviders = [];
    private readonly Avalonia.Collections.AvaloniaList<GitRevision> _revisions = [];
    private readonly RevisionGraph _revisionGraph = new();

    private readonly TranslationString _droppingFilesBlocked = new("For you own protection dropping more than 10 patch files at once is blocked!");
    private readonly TranslationString _noRevisionFoundError = new("No revision found.");
    private readonly TranslationString _baseForCompareNotSelectedError = new("Base commit for compare is not selected.");
    private readonly TranslationString _strLoading = new("Loading");
    private readonly TranslationString _rebaseConfirmTitle = new("Rebase Confirmation");
    private readonly TranslationString _rebaseBranch = new("Rebase branch.");
    private readonly TranslationString _rebaseBranchInteractive = new("Rebase branch interactively.");
    private readonly TranslationString _areYouSureRebase = new("Are you sure you want to rebase? This action will rewrite commit history.");
    private readonly TranslationString _noMergeBaseCommit = new("There is no common ancestor for the selected commits.");
    private readonly TranslationString _invalidDiffContainsFilter = new("Filter text '{0}' not valid for \"Diff contains\" filter.");

    private readonly IReadOnlyList<(Control Item, bool Advanced)> _contextMenuItems;
    private readonly FilterInfo _filterInfo = new();
    //// _navigationHistory not disposable
    private readonly NavigationHistory _navigationHistory = new();
    private readonly Control _loadingControlText;
    private readonly Control _loadingControlSpinner;
    //// _toolTipProvider  not disposable
    private readonly RevisionGridToolTipProvider _toolTipProvider;
    //// _quickSearchProvider not disposable
    private readonly QuickSearchProvider _quickSearchProvider;
    //// _parentChildNavigationHistory not disposable
    private readonly ParentChildNavigationHistory _parentChildNavigationHistory;
    //// _authorHighlighting not disposable
    private readonly AuthorRevisionHighlighting _authorHighlighting;
    private readonly Lazy<IndexWatcher> _indexWatcher;
    private readonly BuildServerWatcher _buildServerWatcher;
    private readonly DispatcherTimer _selectionTimer;
    private readonly RevisionGraphColumnProvider _revisionGraphColumnProvider;
    private readonly MessageColumnProvider _messageColumnProvider;
    //// _maximizedColumn not owned
    private readonly RevisionGridColumn? _maximizedColumn;
    //// _lastVisibleResizableColumn not owned
    private RevisionGridColumn? _lastVisibleResizableColumn;
    private readonly ArtificialCommitChangeCount _workTreeChangeCount = new();
    private readonly ArtificialCommitChangeCount _indexChangeCount = new();
    private readonly CancellationTokenSequence _customDiffToolsSequence = new();

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _taskManager = GitUI.Compat.DesignTimeTaskManager.Create();
    private readonly CancellationTokenSequence _refreshRevisionsSequence = new();

    // Cancellation must not race with a background write into the grid owned by the next load.
    private readonly Lock _revisionLoadLock = new();

    /// <summary>
    /// The set of ref names that are ambiguous.
    /// Any refs present in this collection should be displayed using their full name.
    /// </summary>
    private Lazy<IReadOnlyCollection<string>>? _ambiguousRefs; //// _ambiguousRefs not disposable
    private ILookup<ObjectId, IGitRef>? _refsByObjectId;
    private int _suspendRefreshCounter;

    private IDisposable? _revisionSubscription;
    private ObjectId? _headId;
    private IReadOnlyList<ObjectId> _pendingSelectedObjectIds = [];
    private bool _headHighlighted;
    private bool _focusGridWhenShown;
    private string _lastPathFilter = string.Empty;
    private string _lastRevisionFilter = "--all";
    private IGitModule? _lastModule;
    private bool _parentsAreRewritten;
    //// _baseCommitToCompare not disposable
    private GitRevision? _baseCommitToCompare;
    private string? _rebaseOnTopOf;
    private Func<bool>? _isCurrentRefMenuOwner;
    private bool _isRefreshingRevisions;
    //// _superprojectCurrentCheckout not disposable
    private SuperProjectInfo? _superprojectCurrentCheckout;
    private int _latestSelectedRowIndex;
    private Window? _ownerWindow;

    // Tracks the ref label that was right-clicked so the context menu can offer ref-specific actions.
    private RevisionGridRefRenderer.RefLabelControl? _rightClickedHitInfo;
    private KeyModifiers _contextMenuModifiers;

    /// <summary>
    /// A prefix to use in git log output for parsing file names for individual revisions
    /// </summary>
    private const string _objectIdPrefix = "????";

    // NOTE internal properties aren't serialised by the WinForms designer

    #region IRevisionGridInfo

    internal ObjectId CurrentCheckout => _headId ?? default;

    internal Lazy<string> CurrentBranch { get; private set; } = new(() => "");

    internal FilterInfo CurrentFilter => _filterInfo;

    internal bool ShowUncommittedChangesIfPossible { get; set; } = true;

    internal bool ShowBuildServerInfo { get; set; }

    internal bool DoubleClickDoesNotOpenCommitInfo { get; set; }

    /// <summary>
    /// The last selected commit in the grid (with related CommitInfo in Browse).
    /// </summary>
    // The portable reload boundary reads the explicit request before the source-shaped load consumes it.
    internal ObjectId SelectedId { get; set; }

    /// <summary>
    /// The first selected, the first commit in a diff.
    /// </summary>
    internal ObjectId FirstId { private get; set; }

    //// MenuCommands not disposable
    internal RevisionGridMenuCommands MenuCommands { get; }

    /// <summary>
    /// The (first) seen name for commits, for FileHistory with path filters.
    /// See BuildFilter() for limitations of commits included.
    /// The property is explicitly initialized by FileHistory.
    /// </summary>
    internal Dictionary<ObjectId, string>? FilePathByObjectId { get; set; }

    internal Action<string>? SelectInLeftPanel { get; set; } = null;

    internal MenuItem NavigateMenuItem => navigateToolStripMenuItem;

    internal MenuItem ViewMenuItem => viewToolStripMenuItem;

    internal void RefreshMainMenuState()
    {
        MenuCommands.TriggerMenuChanged();
    }

    internal void RefreshMenuShortcutKeys(IEnumerable<HotkeyCommand>? hotkeys)
    {
        SetInputGesture(navigateToolStripMenuItem, "ToggleBetweenArtificialAndHeadCommits", Command.ToggleBetweenArtificialAndHeadCommits);
        SetInputGesture(navigateToolStripMenuItem, "GotoCurrentRevision", Command.SelectCurrentRevision);
        SetInputGesture(navigateToolStripMenuItem, "GotoChildCommit", Command.GoToChild);
        SetInputGesture(navigateToolStripMenuItem, "GotoParentCommit", Command.GoToParent);
        SetInputGesture(navigateToolStripMenuItem, "GotoFirstParentCommit", Command.GoToFirstParent);
        SetInputGesture(navigateToolStripMenuItem, "GotoLastParentCommit", Command.GoToLastParent);
        SetInputGesture(viewToolStripMenuItem, "ShowAllBranches", Command.ShowAllBranches);
        SetInputGesture(viewToolStripMenuItem, "ShowCurrentBranchOnly", Command.ShowCurrentBranchOnly);
        SetInputGesture(viewToolStripMenuItem, "ShowFilteredBranches", Command.ShowFilteredBranches);
        SetInputGesture(viewToolStripMenuItem, "ShowReflogReferences", Command.ShowReflogReferences);
        SetInputGesture(viewToolStripMenuItem, "filterToolStripMenuItem", Command.RevisionFilter);
        SetInputGesture(viewToolStripMenuItem, "HighlightSelectedBranch", Command.ToggleHighlightSelectedBranch);
        SetInputGesture(viewToolStripMenuItem, "ShowRemoteBranches", Command.ShowRemoteBranches);
        SetInputGesture(viewToolStripMenuItem, "showTagsToolStripMenuItem", Command.ToggleShowTags);

        return;

        void SetInputGesture(MenuItem parent, string name, Command command)
        {
            MenuItem menuItem = parent.Items.OfType<MenuItem>().Single(item => item.Tag as string == name);
            menuItem.InputGesture = KeysMapper.ToKeyGesture(
                hotkeys?.FirstOrDefault(hotkey => hotkey.CommandCode == (int)command)?.KeyData);
        }
    }

    internal void SetAheadBehindDataProvider(IAheadBehindDataProvider? provider)
        => _messageColumnProvider.SetAheadBehindDataProvider(provider);

    public RevisionGridControl()
        : this(commitDataManager: null)
    {
    }

    /// <summary>
    ///  Gets the last selected revision in the list, or <see langword="null"/>.
    /// </summary>
    public GitRevision? SelectedRevision => GetSelectedRevisionOrDefault();

    public RevisionGridControl(ICommitDataManager? commitDataManager)
    {
        InitializeComponent();

        const bool top = false;
        const bool advanced = true;
        _contextMenuItems = [
            (resetChangesToolStripMenuItem, top),
            (commitToolStripMenuItem, top),
            (markRevisionAsBadToolStripMenuItem, top),
            (markRevisionAsGoodToolStripMenuItem, top),
            (bisectSkipRevisionToolStripMenuItem, top),
            (stopBisectToolStripMenuItem, top),
            (sepBisect, top),
            (copyToClipboardToolStripMenuItem, top),
            (sepCopy, top),
            (applyStashToolStripMenuItem, top),
            (popStashToolStripMenuItem, top),
            (dropStashToolStripMenuItem, top),
            (sepStash, top),
            (checkoutBranchToolStripMenuItem, top),
            (tsmiPushBranch, top),
            (mergeBranchToolStripMenuItem, top),
            (rebaseOnToolStripMenuItem, top),
            (resetCurrentBranchToHereToolStripMenuItem, top),
            (sepBranch, top),
            (tsmiSelectInLeftPanel, top),
            (createNewBranchToolStripMenuItem, top),
            (resetAnotherBranchToHereToolStripMenuItem, advanced),
            (renameBranchToolStripMenuItem, top),
            (deleteBranchToolStripMenuItem, top),
            (sepBranchModification, top),
            (createTagToolStripMenuItem, advanced),
            (deleteTagToolStripMenuItem, top),
            (sepCommit, advanced),
            (checkoutRevisionToolStripMenuItem, advanced),
            (revertCommitToolStripMenuItem, advanced),
            (cherryPickCommitToolStripMenuItem, advanced),
            (archiveRevisionToolStripMenuItem, advanced),
            (manipulateCommitToolStripMenuItem, advanced),
            (sepCompare, top),
            (compareToolStripMenuItem, top),
            (sepNavigate, advanced),
            (navigateToolStripMenuItem, advanced),
            (viewToolStripMenuItem, advanced),
            (runScriptToolStripMenuItem, top),
            (openBuildReportToolStripMenuItem, advanced),
            (openPullRequestPageStripMenuItem, advanced),
            (tsmiOtherActions, top)
        ];

        _loadingControlText = lblLoadingStatus;
        _loadingControlSpinner = new LoadingControl();

        // Delay raising the SelectionChanged event for a barely noticeable period to throttle
        // rapid changes, for example by holding the down arrow key in the revision grid.
        // 75ms is longer than the default keyboard repeat rate of 15 keypresses per second.
        _selectionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _selectionTimer.Tick += (_, e) =>
        {
            _selectionTimer.Stop();
            SelectionChanged?.Invoke(this, e);
        };

        _authorHighlighting = new AuthorRevisionHighlighting();
        _buildServerWatcher = new BuildServerWatcher(this, this, () => Module);
        commitDataManager ??= new CommitDataManager(() => Module);
        commitDataManager.RevisionDetailsLoaded += (_, _) => Dispatcher.UIThread.Post(RefreshRealizedRows);
        GitRevisionSummaryBuilder gitRevisionSummaryBuilder = new();
        _revisionGraphColumnProvider = new RevisionGraphColumnProvider(_revisionGraph, this, gitRevisionSummaryBuilder);
        AddColumn(_revisionGraphColumnProvider);
        _messageColumnProvider = new MessageColumnProvider(this, gitRevisionSummaryBuilder, commitDataManager);
        AddColumn(_messageColumnProvider);
        AddColumn(new NotesColumnProvider(this, commitDataManager));
        AddColumn(new AvatarColumnProvider(this, AvatarService.DefaultProvider, AvatarService.CacheCleaner));
        AddColumn(new AuthorNameColumnProvider(this, _authorHighlighting));
        AddColumn(new DateColumnProvider(this));
        AddColumn(new CommitIdColumnProvider(this));
        AddColumn(_buildServerWatcher.ColumnProvider);
        _maximizedColumn = _columnProviders
            .Select(provider => provider.Column)
            .FirstOrDefault(column => column.Resizable && column.Width.IsStar);

        _toolTipProvider = new RevisionGridToolTipProvider(this);
        _toolTipProvider.ShowRevisionGridTooltips = AppSettings.ShowRevisionGridTooltips;
        _quickSearchProvider = new QuickSearchProvider(_gridView, pnlRevisionGrid, () => Module.WorkingDir);
        _gridView.ItemsSource = _revisions;
        ApplyColumnSettings();

        MenuCommands = new RevisionGridMenuCommands(this);

        // fill View context menu from MenuCommands
        FillMenuFromMenuCommands(MenuCommands.ViewMenuCommands, viewToolStripMenuItem);

        // fill Navigate context menu from MenuCommands
        FillMenuFromMenuCommands(MenuCommands.NavigateMenuCommands, navigateToolStripMenuItem);

        // Apply checkboxes changes also to FormBrowse main menu
        MenuCommands.TriggerMenuChanged();

        // Parent-child navigation can expect that SetSelectedRevision is always successful since it always uses first-parents
        _parentChildNavigationHistory = new ParentChildNavigationHistory(commitId =>
        {
            if (!SetSelectedRevision(commitId))
            {
                MessageBoxes.RevisionFilteredInGrid(this, commitId);
            }
        });
        _indexWatcher = new Lazy<IndexWatcher>(() => new IndexWatcher(UICommandsSource));

        _gridView.ItemTemplate = new FuncDataTemplate<GitRevision>((_, _) => new RevisionRowControl(this), supportsRecycling: true);
        _gridView.SelectionChanged += OnGridViewSelectionChanged;

        // Focus can move between rows while Avalonia's selection colors keep the same focus owner.
        _gridView.GetObservable(IsKeyboardFocusWithinProperty).Subscribe(_ => RefreshSelection());
        _gridView.AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(FocusRevisionGridWhenShown, DispatcherPriority.Loaded);
        _gridView.KeyDown += OnGridViewKeyDown;
        _gridView.KeyDown += (_, e) => _quickSearchProvider.OnPreviewKeyDown(e);
        _gridView.TextInput += (_, e) => _quickSearchProvider.OnKeyPress(e);
        _gridView.DoubleTapped += OnGridViewDoubleClick;
        _gridView.PointerReleased += OnGridViewMouseClick;

        // Inspect the native input before ListBox selection consumes the pointer event.
        _gridView.AddHandler(PointerPressedEvent, OnGridViewMouseDown, RoutingStrategies.Tunnel);
        _gridView.AddHandler(PointerPressedEvent, OnGridViewCellMouseDown, RoutingStrategies.Tunnel);
        _gridView.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != _gridView)
            {
                _gridView.Cursor = FindColumnResizeTarget(e) is null ? null : ColumnResizeSession.ResizeCursor;
            }
        };
        _gridView.PointerExited += (_, e) =>
        {
            if (e.Pointer.Captured != _gridView)
            {
                _gridView.Cursor = null;
            }
        };

        // ContextMenu uses the requesting child as its popup anchor. Ref cells are recycled
        // by async detail updates, so anchor to the persistent grid without changing the pointer position.
        _gridView.AddHandler(ContextRequestedEvent, (_, e) => e.Source = _gridView, RoutingStrategies.Tunnel);

        // Allow to drop patch file on revision grid
        DragDrop.SetAllowDrop(_gridView, true);
        DragDrop.AddDragEnterHandler(_gridView, OnGridViewDragEnter);
        DragDrop.AddDragOverHandler(_gridView, OnGridViewDragEnter);
        DragDrop.AddDropHandler(_gridView, OnGridViewDragDrop);
        _gridView.LayoutUpdated += (_, _) => UpdateVisibleGraphColumnWidth();
        _gridView.PropertyChanged += (_, e) =>
        {
            if (e.Property == FontFamilyProperty || e.Property == FontSizeProperty
                || e.Property == FontStyleProperty || e.Property == FontWeightProperty)
            {
                // Source ApplySettings updates the font-dependent row and provider sizes.
                // Avalonia typography resources also change on an already-realized list.
                ApplyColumnSettings();
                foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
                {
                    row.InvalidateMeasure();
                }

                _gridView.InvalidateMeasure();
                RefreshRealizedRows();
            }
        };
        mainContextMenu.Opening += ContextMenuOpening;
        mainContextMenu.Opened += (_, _) =>
        {
            _rightClickedHitInfo = null;
            _gridView.Classes.Set("context-menu-open", true);
            RefreshSelection();
        };
        mainContextMenu.Closed += (_, _) =>
        {
            _rightClickedHitInfo = null;
            _gridView.Classes.Set("context-menu-open", false);
            ClearRefHighlight();
            RefreshSelection();
        };
        copyToClipboardToolStripMenuItem.SetRevisionFunc(() => GetSelectedRevisions());
        applyStashToolStripMenuItem.Click += ApplyStashToolStripMenuItemClick;
        popStashToolStripMenuItem.Click += PopStashToolStripMenuItemClick;
        dropStashToolStripMenuItem.Click += DropStashToolStripMenuItemClick;
        checkoutBranchToolStripMenuItem.Click += PerformFirstDropdownItemClick;
        tsmiPushBranch.Click += PerformFirstDropdownItemClick;
        mergeBranchToolStripMenuItem.Click += PerformFirstDropdownItemClick;
        renameBranchToolStripMenuItem.Click += PerformFirstDropdownItemClick;
        deleteBranchToolStripMenuItem.Click += PerformFirstDropdownItemClick;
        deleteTagToolStripMenuItem.Click += PerformFirstDropdownItemClick;
        rebaseOnToolStripMenuItem.SubmenuOpened += RebaseOnToolStripMenuItem_DropDownOpening;
        rebaseToolStripMenuItem.Click += ToolStripItemClickRebaseBranch;
        rebaseInteractivelyToolStripMenuItem.Click += OnRebaseInteractivelyClicked;
        rebaseWithAdvOptionsToolStripMenuItem.Click += OnRebaseWithAdvOptionsClicked;
        resetCurrentBranchToHereToolStripMenuItem.Click += ResetCurrentBranchToHereToolStripMenuItemClick;
        resetAnotherBranchToHereToolStripMenuItem.Click += ResetAnotherBranchToHereToolStripMenuItemClick;
        resetChangesToolStripMenuItem.Click += ResetChangesToolStripMenuItemClick;
        commitToolStripMenuItem.Click += CommitToolStripMenuItemClick;
        createNewBranchToolStripMenuItem.Click += CreateNewBranchToolStripMenuItemClick;
        createTagToolStripMenuItem.Click += CreateTagToolStripMenuItemClick;
        checkoutRevisionToolStripMenuItem.Click += CheckoutRevisionToolStripMenuItemClick;
        revertCommitToolStripMenuItem.Click += RevertCommitToolStripMenuItemClick;
        cherryPickCommitToolStripMenuItem.Click += CherryPickCommitToolStripMenuItemClick;
        archiveRevisionToolStripMenuItem.Click += ArchiveRevisionToolStripMenuItemClick;
        markRevisionAsBadToolStripMenuItem.Click += MarkRevisionAsBadToolStripMenuItemClick;
        markRevisionAsGoodToolStripMenuItem.Click += MarkRevisionAsGoodToolStripMenuItemClick;
        bisectSkipRevisionToolStripMenuItem.Click += BisectSkipRevisionToolStripMenuItemClick;
        stopBisectToolStripMenuItem.Click += StopBisectToolStripMenuItemClick;
        tsmiSelectInLeftPanel.Click += SelectInLeftPanel_Click;
        fixupCommitToolStripMenuItem.Click += FixupCommitToolStripMenuItemClick;
        editCommitWithFixupToolStripMenuItem.Click += EditCommitWithFixupToolStripMenuItemClick;
        squashCommitToolStripMenuItem.Click += SquashCommitToolStripMenuItemClick;
        amendCommitToolStripMenuItem.Click += AmendCommitToolStripMenuItemClick;
        editCommitToolStripMenuItem.Click += editCommitToolStripMenuItem_Click;
        rewordCommitToolStripMenuItem.Click += rewordCommitToolStripMenuItem_Click;
        openCommitsWithDiffToolMenuItem.Click += diffSelectedCommitsMenuItem_Click;
        compareToBranchToolStripMenuItem.Click += CompareToBranchToolStripMenuItem_Click;
        compareWithCurrentBranchToolStripMenuItem.Click += CompareWithCurrentBranchToolStripMenuItem_Click;
        selectAsBaseToolStripMenuItem.Click += selectAsBaseToolStripMenuItem_Click;
        compareToBaseToolStripMenuItem.Click += compareToBaseToolStripMenuItem_Click;
        compareToWorkingDirectoryMenuItem.Click += compareToWorkingDirectoryMenuItem_Click;
        compareSelectedCommitsMenuItem.Click += compareSelectedCommitsMenuItem_Click;
        getHelpOnHowToUseTheseFeaturesToolStripMenuItem.Click += getHelpOnHowToUseTheseFeaturesToolStripMenuItem_Click;
        openBuildReportToolStripMenuItem.Click += openBuildReportToolStripMenuItem_Click;
        openPullRequestPageStripMenuItem.Click += openPullRequestPageStripMenuItem_Click;
        HotkeysEnabled = true;
        UICommandsSourceSet += (_, _) =>
        {
            OnRuntimeLoad();
        };

        // Avalonia may detach and reattach a created control without recreating its native lifetime.
        EventHandler<VisualTreeAttachmentEventArgs>? onCreateControl = null;
        onCreateControl = (_, _) =>
        {
            AttachedToVisualTree -= onCreateControl;
            OnCreateControl();
        };
        AttachedToVisualTree += onCreateControl;
        AttachedToVisualTree += (_, _) => AttachOwnerWindow();
        UpdateContextMenuItems();
        DetachedFromVisualTree += (_, _) =>
        {
            DetachOwnerWindow();
            _selectionTimer.Stop();
            _toolTipProvider.Hide();
        };

        InitializeComplete();
    }

    internal void CancelBackgroundTasks()
    {
        _customDiffToolsSequence.CancelCurrent();
        CancelRefreshRevisions();
        _buildServerWatcher.CancelBuildStatusFetchOperation();
        _taskManager.JoinPendingOperations();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelBackgroundTasks();
            DetachOwnerWindow();
            _toolTipProvider.Hide();
            //// MenuCommands not disposable
            //// _superprojectCurrentCheckout not disposable
            //// _selectedObjectIds not disposable
            //// _baseCommitToCompare not disposable
            _revisionSubscription?.Dispose();
            //// _artificialStatus not disposable
            //// _ambiguousRefs not disposable
            //// _refFilterOptions not disposable
            //// _lastVisibleResizableColumn not owned
            //// _maximizedColumn not owned
            _revisionGraphColumnProvider.Dispose();

            //// _selectionTimer stopped by Dispose
            _selectionTimer.Stop();
            _buildServerWatcher?.Dispose();
            _customDiffToolsSequence.Dispose();
            _refreshRevisionsSequence.Dispose();

            if (_indexWatcher.IsValueCreated)
            {
                _indexWatcher.Value.Dispose();
            }

            //// _authorHighlighting not disposable
            //// _parentChildNavigationHistory not disposable
            //// _quickSearchProvider not disposable
            //// _toolTipProvider  not disposable
            //// _navigationHistory not disposable
        }

        base.Dispose(disposing);
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        MenuCommands.AddTranslationItems(translation);
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        MenuCommands.TranslateItems(translation);
    }

    internal IReadOnlyList<ColumnProvider> ColumnProviders => _columnProviders;

    internal int GraphColumnWidth => (int)_revisionGraphColumnProvider.Column.Width.Value;

    internal bool IsCurrentCheckout(GitRevision revision)
        => _headId is ObjectId headId && revision.ObjectId == headId;

    internal int GetRevisionIndex(GitRevision revision)
        => _revisions.IndexOf(revision);

    /// <summary>
    /// Reset the controls to the supplied content.
    /// This is used to remove spinners added when loading and to replace the gridview at errors.
    /// </summary>
    /// <param name="content">The content to show.</param>
    private void SetPage(Control content)
    {
        pnlRevisionGrid.Children.Remove(_loadingControlSpinner);
        revisionPage.Content = content;
    }

    internal int DrawColumnText(TextBlock textBlock, string? text, bool useEllipsis = true)
    {
        textBlock.Text = text ?? string.Empty;
        textBlock.TextTrimming = useEllipsis
            ? TextTrimming.CharacterEllipsis
            : TextTrimming.None;
        return (int)Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(textBlock, textBlock.Text).Width);
    }

    internal IndexWatcher IndexWatcher => _indexWatcher.Value;

    internal bool HasRevisionSource => _lastModule is not null;

    // Framework constraint: streamed rows may restore focus after their owner has opened a popup.
    internal Func<bool>? CanFocusRevisionGridWhenShown { get; set; }

    internal void FocusRevisionGrid()
    {
        // Avalonia's UserControl does not delegate focus to its inner list like the WinForms control.
        _focusGridWhenShown = !ReferenceEquals(revisionPage.Content, _gridView)
            || !_gridView.Focus(NavigationMethod.Tab);
    }

    internal GitRevision? LatestSelectedRevision => IsValidRevisionIndex(_latestSelectedRowIndex) ? GetRevision(_latestSelectedRowIndex) : null;

    internal bool MultiSelect
    {
        get => _gridView.SelectionMode == SelectionMode.Multiple;
        set => _gridView.SelectionMode = value ? SelectionMode.Multiple : SelectionMode.Single;
    }

    private static void FillMenuFromMenuCommands(IEnumerable<MenuCommand> menuCommands, ToolStripDropDownItem targetItem)
    {
        targetItem.Items.Clear();
        foreach (MenuCommand menuCommand in menuCommands)
        {
            Control item = MenuCommand.CreateToolStripItem(menuCommand);
            targetItem.Items.Add(item);
            if (item is MenuItem menuItem)
            {
                menuCommand.RegisterMenuItem(menuItem);
            }
        }
    }

    // returns " --find-renames=... --find-copies=..." according to app settings
    private static ArgumentString FindRenamesAndCopiesOpts()
        => AppSettings.FollowRenamesInFileHistoryExactOnly
            ? " --find-renames=\"100%\" --find-copies=\"100%\""
            : " --find-renames --find-copies";

    public void ResetAllFilters()
        => _filterInfo.ResetAllFilters();

    /// <inheritdoc />
    public void ResetAllFiltersAndRefresh()
    {
        ResetAllFilters();
        PerformRefreshRevisions();
    }

    /// <inheritdoc />
    public void SetAndApplyPathFilter(string filter)
    {
        _filterInfo.ByPathFilter = !string.IsNullOrWhiteSpace(filter);
        _filterInfo.PathFilter = filter;
        PerformRefreshRevisions();
    }

    private void InitiateRefAction(
        IReadOnlyList<IGitRef>? gitRefs,
        Action<IGitRef> action,
        FormQuickGitRefSelector.QuickAction actionLabel)
    {
        if (gitRefs?.Count is not > 0)
        {
            return;
        }

        if (gitRefs.Count == 1)
        {
            action(gitRefs[0]);
            return;
        }

        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        Window? ownerWindow = _ownerWindow;
        IGitModule module = commands.Module;
        using FormQuickGitRefSelector dlg = new();
        dlg.Init(actionLabel, gitRefs);
        dlg.Location = GetQuickItemSelectorLocation();
        if (dlg.ShowDialog(GetOwner()) != WinFormsShims.DialogResult.OK
            || dlg.SelectedRef is not { } selectedRef
            || !IsCurrentDialogOwner(ownerWindow, commands, module))
        {
            return;
        }

        action(selectedRef);
    }

    // Background history updates and plugin callbacks can detach or rebind the grid.
    private bool IsCurrentDialogOwner(Window? ownerWindow, IGitUICommands commands, IGitModule module)
    {
        return ReferenceEquals(ownerWindow, _ownerWindow)
            && TryGetUICommandsDirect(out IGitUICommands? currentCommands)
            && ReferenceEquals(commands, currentCommands)
            && ReferenceEquals(module, currentCommands.Module);
    }

    public DrawingPoint GetQuickItemSelectorLocation()
    {
        if (_gridView.ContainerFromIndex(_latestSelectedRowIndex) is Control container
            && TopLevel.GetTopLevel(this) is TopLevel topLevel
            && container.TranslatePoint(
                new Avalonia.Point(container.Bounds.Width, container.Bounds.Height),
                topLevel) is Avalonia.Point location)
        {
            PixelPoint screenPoint = topLevel.PointToScreen(location);
            return new DrawingPoint(screenPoint.X, screenPoint.Y);
        }

        return default;
    }

    private void ResetNavigationHistory()
    {
        _navigationHistory.Clear();
    }

    public void NavigateBackward()
    {
        if (_navigationHistory.CanNavigateBackward)
        {
            ObjectId commitId = _navigationHistory.NavigateBackward();
            if (!SetSelectedRevision(commitId))
            {
                MessageBoxes.RevisionFilteredInGrid(this, commitId);
            }
        }
    }

    public void NavigateForward()
    {
        if (_navigationHistory.CanNavigateForward)
        {
            ObjectId commitId = _navigationHistory.NavigateForward();
            if (!SetSelectedRevision(commitId))
            {
                MessageBoxes.RevisionFilteredInGrid(this, commitId);
            }
        }
    }

    /// <summary>Removes the row context menu, like the WinForms grid method.</summary>
    public void DisableContextMenu()
    {
        _gridView.ContextMenu = null;
    }

    /// <summary>
    ///  Prevents revisions refreshes and stops <see cref="PerformRefreshRevisions"/> from executing
    ///  until <see cref="ResumeRefreshRevisions"/> is called.
    /// </summary>
    internal void SuspendRefreshRevisions() => ++_suspendRefreshCounter;

    /// <summary>
    ///  Resume revisions refreshes.
    /// </summary>
    internal void ResumeRefreshRevisions()
    {
        --_suspendRefreshCounter;
        DebugHelpers.Assert(_suspendRefreshCounter >= 0, $"{nameof(ResumeRefreshRevisions)} was called without matching {nameof(SuspendRefreshRevisions)}!");
    }

    /// <inheritdoc />
    public void SetAndApplyBranchFilter(string filter)
    {
        _filterInfo.SetBranchFilter(filter);
        PerformRefreshRevisions();
    }

    private void RefreshFilteredRevisions()
        => PerformRefreshRevisions();

    /// <summary>
    ///  Applies a revision filter.
    /// </summary>
    /// <param name="filter">The filter to apply.</param>
    /// <exception cref="InvalidOperationException">Invalid 'diff contains' filter.</exception>
    public void SetAndApplyRevisionFilter(RevisionFilter filter)
    {
        if (_filterInfo.Apply(filter))
        {
            PerformRefreshRevisions();
        }
    }

    public void Refresh()
    {
        ApplyColumnSettings();
        _toolTipProvider.Clear();
        RefreshRealizedRows();
        UpdateViewMenuChecks();
    }

    // Avalonia has no OnCreateControl base hook; retain the original protected declaration in this sealed control.
#pragma warning disable CS0628
    protected void OnCreateControl()
    {
        // Avalonia attaches after callers can seed rows; preserve an already populated page.
        if (_gridView.ItemCount == 0 && ReferenceEquals(revisionPage.Content, _gridView))
        {
            ShowLoading();
        }
    }

#pragma warning restore CS0628
    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();
        ApplyColumnSettings();
        ReloadHotkeys();
        LoadCustomDifftools();
        AttachOwnerWindow();
    }

    public void Load()
    {
        if (!Design.IsDesignMode)
        {
            PerformRefreshRevisions();
        }
    }

    public void LoadCustomDifftools()
    {
        List<CustomDiffMergeTool> menus =
        [
            new(openCommitsWithDiffToolMenuItem, diffSelectedCommitsMenuItem_Click)
        ];

        new CustomDiffMergeToolProvider().LoadCustomDiffMergeTools(
            Module,
            menus,
            isDiff: true,
            cancellationToken: _customDiffToolsSequence.Next());
    }

    public void CancelLoadCustomDifftools()
        => _customDiffToolsSequence.CancelCurrent();

    /// <summary>
    /// Selects row containing revision matching <paramref name="commitId"/>.
    /// Returns whether the required revision was found and selected.
    /// </summary>
    /// <param name="commitId">Id of the revision to select.</param>
    /// <param name="toggleSelection">Toggle if the selected state for the revision.</param>
    /// <returns><c>true</c> if the required revision was found and selected, otherwise <c>false</c>.</returns>
    public bool SetSelectedRevision(ObjectId commitId, bool toggleSelection = false, bool updateNavigationHistory = true)
    {
        _pendingSelectedObjectIds = [];

        // Prevent exception when changing of repository because the grid still contains no rows.
        GitRevision? revision = _revisions.FirstOrDefault(r => r.ObjectId == commitId);
        if (revision is null)
        {
            return false;
        }

        if (commitId.IsZero)
        {
            throw new ArgumentException("Value cannot be a zero ObjectId.", nameof(commitId));
        }

        _gridView.Focus();
        if (toggleSelection && _gridView.SelectedItems is { } selectedItems)
        {
            bool wasSelected = selectedItems.Contains(revision);

            // Toggle the selection, but do not deselect if it is the last one.
            if (wasSelected && selectedItems.Count > 1)
            {
                selectedItems.Remove(revision);
            }
            else if (!wasSelected)
            {
                selectedItems.Add(revision);
            }
        }
        else if (_gridView.SelectedItems is { } currentSelection)
        {
            if (currentSelection.Count != 1 || !currentSelection.Contains(revision))
            {
                // Single select this line.
                currentSelection.Clear();
                _gridView.SelectedItem = revision;
            }
        }

        // Set the first selected row as current.
        // Assigning _gridView.SelectedItem results in a single selection of that row.
        // So do not set row as current but make it visible at least.
        NativeListBoxRowScroll.ScrollIntoView(_gridView, revision);
        if (updateNavigationHistory)
        {
            _navigationHistory.Push(commitId);
        }

        return true;
    }

    public GitRevision GetRevision(ObjectId objectId)
    {
        // Like WinForms, may return null; callers null-check.
        return _revisions.FirstOrDefault(r => r.ObjectId == objectId)!;
    }

    private void HighlightBranch(ObjectId id)
    {
        _revisionGraphColumnProvider.RevisionGraphDrawStyle = RevisionGraphDrawStyle.HighlightSelected;
        _revisionGraphColumnProvider.HighlightBranch(id);
        RefreshRealizedRows();
    }

    public string DescribeRevision(GitRevision revision, int maxLength = 0)
    {
        string description = revision.IsArtificial
            ? string.Empty
            : revision.ObjectId.ToShortString() + ": ";

        GitRefListsForRevision gitRefListsForRevision = new(revision);

        IGitRef? descriptiveRef = gitRefListsForRevision.AllBranches
            .Concat(gitRefListsForRevision.AllTags)
            .FirstOrDefault();

        description += descriptiveRef is not null
            ? GetRefUnambiguousName(descriptiveRef)
            : revision.Subject;

        if (maxLength > 0)
        {
            description = description.ShortenTo(maxLength);
        }

        return description;
    }

    /// <summary>
    /// Get the (last) selected revision in the grid.
    /// </summary>
    /// <returns>The selected revisions or <see langword="null"/> if none selected.</returns>
    public GitRevision? GetSelectedRevisionOrDefault()
        => GetSelectedRevisions().FirstOrDefault();

    /// <summary>
    /// Get the selected revisions in the grid.
    /// Note that the parents may be rewritten if a filter is applied.
    /// </summary>
    /// <param name="direction">Sort direction if set.</param>
    /// <returns>The selected revisions.</returns>
    public IReadOnlyList<GitRevision> GetSelectedRevisions(SortDirection? direction = null)
    {
        if (_gridView.SelectedItems is not { } selectedItems)
        {
            return [];
        }

        // WinForms SelectedRows reports the last selected row first; Avalonia retains insertion order.
        if (!direction.HasValue)
        {
            return [.. selectedItems.OfType<GitRevision>().Reverse()];
        }

        IReadOnlySet<GitRevision> selectedRevisions = selectedItems.OfType<GitRevision>().ToHashSet();
        IEnumerable<GitRevision> revisions = _revisions.Count > 0
            ? _revisions.Where(selectedRevisions.Contains)
            : _gridView.Items.OfType<GitRevision>().Where(selectedRevisions.Contains);
        if (direction == SortDirection.Descending)
        {
            revisions = revisions.Reverse();
        }

        return [.. revisions];
    }

    private (ObjectId firstId, GitRevision? selectedRev) GetFirstAndSelected()
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions();

        return revisions.Count switch
        {
            0 => (default, null),
            1 => (firstId: revisions[0].FirstParentId, selectedRev: revisions[0]),
            _ => (firstId: revisions[^1].ObjectId, selectedRev: revisions[0])
        };
    }

    public IReadOnlyList<ObjectId> GetRevisionChildren(ObjectId objectId)
    {
        // The Avalonia list has no graph API; use the same node lookup as RevisionDataGridView.
        if (_revisionGraph.TryGetNode(objectId, out RevisionGraphRevision? node))
        {
            List<ObjectId> children = [.. node.Children.Select(d => d.GitRevision!.ObjectId)];
            children.Reverse();
            return children;
        }

        return [];
    }

    private bool IsValidRevisionIndex(int index)
        => index >= 0 && index < _revisions.Count;

    private GitRevision? GetRevision(int row)
    {
        // Avalonia's retained ListBox exposes its visible items rather than DataGridView's virtual graph rows.
        return IsValidRevisionIndex(row) ? _revisions[row] : null;
    }

    /// <summary>
    /// Get the actual GitRevision from grid or use GitModule if parents may be rewritten or the commit is not in the grid.
    /// </summary>
    /// <returns>The GitRevision or null if not found</returns>
    public GitRevision? GetActualRevision(ObjectId objectId)
    {
        GitRevision? revision = GetRevision(objectId);
        if (revision is not null)
        {
            return GetActualRevision(revision);
        }

        // Revision is not in grid, try get from Git
        return Module.GetRevision(objectId, shortFormat: true, loadRefs: true);
    }

    /// <summary>
    /// Get the GitRevision with the actual parents as they may be rewritten in filtered grids.
    /// </summary>
    /// <param name="revision">The revision, likely from the grid.</param>
    /// <returns>The input GitRevision if no changes and a clone with actual parents if parents are rewritten.</returns>
    public GitRevision GetActualRevision(GitRevision revision)
    {
        // Index commits must have HEAD as parent already
        if (_parentsAreRewritten && !revision.IsArtificial)
        {
            // Grid is filtered and revision may have incorrect parents
            revision = revision.Clone();
            revision.ParentIds = Module.GetParents(revision.ObjectId).ToList();
        }

        return revision;
    }

    public override bool ProcessHotkey(Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.A:
                return true; // never select all revisions

            case Keys.Escape:
                // Consume Esc only if it has something to close, otherwise let it be handled as hotkey
                if (_toolTipProvider.Hide() || _quickSearchProvider.Cancel())
                {
                    return true;
                }

                break;
        }

        return base.ProcessHotkey(keyData);
    }

    public void ReloadHotkeys()
    {
        LoadHotkeys(HotkeySettingsName);
        MenuCommands.CreateOrUpdateMenuCommands();
        SetShortcutKeys();
    }

    public void ReloadTranslation()
        => Translator.Translate(this, AppSettings.CurrentTranslation);

    /// <summary>
    /// Show spinner (in the synchronous part of loading revisions
    /// and creating the control), or the "Loading..." text when first revision is
    /// handled and the grid is being updated.
    /// Note that these controls are removed by SetPage() when the grid is loaded.
    /// </summary>
    /// <param name="showSpinner">Show the spinner or the text controls.</param>
    private void ShowLoading(bool showSpinner = true)
    {
        _loadingControlSpinner.IsVisible = showSpinner;
        _loadingControlText.IsVisible = !showSpinner;

        // The source adds the spinner over the grid; retain Avalonia's columns and row host too.
        if (showSpinner)
        {
            SetPage(_gridView);
            _loadingControlSpinner.IsHitTestVisible = false;
            pnlRevisionGrid.Children.Add(_loadingControlSpinner);
        }
    }

    /// <summary>
    ///  Indicates whether the revision grid can be refreshed, i.e. it is not in a middle of a reconfiguration
    ///  process guarded by <see cref="SuspendRefreshRevisions"/> and <see cref="ResumeRefreshRevisions"/>.
    /// </summary>
    /// <remarks>
    ///  A refresh which is already running does not prevent a new one: the new refresh cancels and replaces
    ///  the running one, see <see cref="CancelRefreshRevisions"/>. Dropping the new refresh instead would
    ///  silently discard it, e.g. leaving the grid of the previous repository displayed after a repository
    ///  or submodule switch which happened while the grid was still loading.
    /// </remarks>
    private bool CanRefresh => _suspendRefreshCounter == 0;

    #region PerformRefreshRevisions

    /// <summary>
    ///  Cancels a revisions refresh which may be running and resets the related state.
    /// </summary>
    /// <remarks>
    ///  A cancelled load never reaches the continuations resetting <see cref="_isRefreshingRevisions"/> and
    ///  marking the grid as loaded (they are skipped once the token is cancelled), so both have to be reset
    ///  here on its behalf - otherwise the grid could never be refreshed again for the rest of the session.
    /// </remarks>
    internal void CancelRefreshRevisions()
    {
        Dispatcher.UIThread.VerifyAccess();

        // Note: unlike CancelBackgroundTasks() this must not cancel _customDiffToolsSequence,
        // that would leave the custom difftool menu unpopulated.
        lock (_revisionLoadLock)
        {
            _refreshRevisionsSequence.CancelCurrent();
        }

        // Stop the superseded reader from feeding revisions into the grid.
        _revisionSubscription?.Dispose();
        _revisionSubscription = null;

        // The native ListBox tracks load completion with the refresh flag.
        _isRefreshingRevisions = false;
    }

    /// <summary>
    ///  Queries git for the new set of revisions and refreshes the grid.
    /// </summary>
    /// <exception cref="Exception"></exception>
    /// <param name="forceRefreshRefs">Refresh may be required as references may be changed.</param>
    public void PerformRefreshRevisions(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs = null!, bool forceRefreshRefs = false)
    {
        Dispatcher.UIThread.VerifyAccess();

        if (!CanRefresh)
        {
            System.Diagnostics.Trace.WriteLine("Ignoring refresh as RefreshRevisions() is suspended.");
            return;
        }

        // Grid selection can still be completing after the revision reader has finished.
        CancelRefreshRevisions();

        // The synchronous part below pumps messages (Refresh(), Focus(), FilterChanged, ...) and must not be
        // re-entered. This preserves the re-entrancy protection which the _isRefreshingRevisions latch used to
        // provide in CanRefresh - overlapping refreshes could leave a blank revision grid, see ee79afc2a.
        SuspendRefreshRevisions();
        try
        {
            PerformRefreshRevisionsCore(getRefs, forceRefreshRefs);
        }
        catch
        {
            CancelRefreshRevisions();
            SetPage(new ErrorControl());
            throw;
        }
        finally
        {
            ResumeRefreshRevisions();
        }
    }

    private void PerformRefreshRevisionsCore(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs, bool forceRefreshRefs)
    {
        // Standalone native grids bind a module explicitly; hosted grids follow their owner's current commands.
        IGitModule capturedModule = TryGetUICommandsDirect(out IGitUICommands? commands)
            ? commands.Module
            : _lastModule ?? Module;

        // Reset the "cache" for current branch
        CurrentBranch = new(() => capturedModule.IsValidGitWorkingDir()
            ? capturedModule.GetSelectedBranch(emptyIfDetached: true)
            : string.Empty);

        string revisionFilter = _lastRevisionFilter;
        string pathFilter = _lastPathFilter;
        IReadOnlyList<ObjectId> currentlySelectedObjectIds =
            [.. _gridView.SelectedItems?.OfType<GitRevision>().Select(revision => revision.ObjectId) ?? []];
        if (currentlySelectedObjectIds.Count == 0)
        {
            currentlySelectedObjectIds = _pendingSelectedObjectIds;
        }

        if (revisionFilter == "--all")
        {
            revisionFilter = _filterInfo.GetRevisionFilter(new Lazy<ObjectId>(capturedModule.GetCurrentCheckout)).ToString();
            pathFilter = _filterInfo.PathFilter;
        }

        // Revision info is read in three parallel steps:
        // 1. Read current commit, refs, prepare grid etc.
        // 2. Read stashes (if enabled).
        // 3. Read all revisions with git-log.
        //    Git will provide log information when available (so slower to first revision if sorting).
        // These operations can take a long time and is done async in parallel.
        // Step 3. requires that the information in 1 and 2 is available when adding revisions,
        // and is therefore protected with a semaphore.
        SemaphoreSlim semaphoreUpdateGrid = new(initialCount: 0, maxCount: 2);
        CancellationToken cancellationToken = _refreshRevisionsSequence.Next();
        _isRefreshingRevisions = true;

        // getRefs (refreshing from Browse) is Lazy already, but not from RevGrid (updating filters etc)
        Lazy<IReadOnlyList<IGitRef>> refs = new(() => (getRefs ?? capturedModule.GetRefs)(RefsFilter.NoFilter));
        _ambiguousRefs = new(() => GitRef.GetAmbiguousRefNames(refs.Value));

        // Get the "main" stash commit, including the reflog selector
        Lazy<IReadOnlyCollection<GitRevision>> stashes = new(() =>
            !AppSettings.ShowStashes || capturedModule.IsBareRepository()
                ? []
                : new RevisionReader(capturedModule).GetStashes(cancellationToken));
        RevisionLoadEventArgs loadEventArgs = new(this, UICommands, refs, stashes, forceRefreshRefs);
        ILookup<ObjectId, IGitRef>? refsByObjectId = null;

        _revisionGraphColumnProvider.RevisionGraphDrawStyle
            = AppSettings.RevisionGraphDrawNonRelativesGray ? RevisionGraphDrawStyle.DrawNonRelativesGray : RevisionGraphDrawStyle.Normal;

        // Apply checkboxes changes also to FormBrowse main menu
        MenuCommands.TriggerMenuChanged();
        FilterChanged?.Invoke(this, new FilterChangedEventArgs(_filterInfo));

        _gridView.SelectionChanged -= OnGridViewSelectionChanged;
        try
        {
            _gridView.SelectedItems?.Clear();
            _revisions.Clear();
        }
        finally
        {
            _gridView.SelectionChanged += OnGridViewSelectionChanged;
        }

        _toolTipProvider.Clear();
        ResetNavigationHistory();
        _parentChildNavigationHistory.Clear();
        _buildServerWatcher.CancelBuildStatusFetchOperation();
        foreach (ColumnProvider columnProvider in _columnProviders)
        {
            columnProvider.Clear();
        }

        lock (_revisionLoadLock)
        {
            _revisionGraph.Clear();
            _headHighlighted = false;
        }

        ObjectId previousCheckout = _headId ?? default;
        _superprojectCurrentCheckout = null;

        // A path filter makes git rewrite parents ("history simplification"), so revisions
        // may carry parent ids that are not their real parents.
        _parentsAreRewritten = !string.IsNullOrEmpty(pathFilter);
        lblLoadingStatus.Text = _strLoading.Text;
        _focusGridWhenShown = true;

        // Add the spinner controls, removed by SetPage()
        ShowLoading();
        FocusRevisionGridWhenShown();

        ObjectId loadCheckout = default;
        bool firstRevisionReceived = false;
        bool headIsHandled = false;
        HashSet<ObjectId> insertedStashIds = [];
        Dictionary<ObjectId, GitRevision>? stashesById = null;
        Dictionary<ObjectId, GitRevision>? untrackedByStashId = null;
        ILookup<ObjectId, GitRevision>? stashesByParentId = null;
        Subject<IReadOnlyList<GitRevision>> observeRevisions = new();
        _revisionSubscription?.Dispose();
        _revisionSubscription = observeRevisions
            .ObserveOn(ThreadPoolScheduler.Instance)
            .Subscribe(OnRevisionRead, OnRevisionReaderError, OnRevisionReadCompleted);

        // Selected is null: Update to trigger reset the tabs etc.
        _selectionTimer.Stop();
        _selectionTimer.Start();

        bool showStashes = AppSettings.ShowStashes;

        // Avalonia's dispatcher may use a pool thread; queue each independently owned background stage.
        // Evaluate GitRefs and current commit
        _taskManager.FileAndForget(() => Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The git commands for the remote colors and the watchers must not delay painting the window.
                // The colors are loaded in parallel to reading the refs, they are required when the first revisions are painted.
                Task<FrozenDictionary<string, System.Drawing.Color>> getRemoteColors = Task.Run(capturedModule.GetRemoteColors, cancellationToken);

                _taskManager.FileAndForget(() => IndexWatcher.ResetAsync(capturedModule, cancellationToken));

                IReadOnlyList<IGitRef> loadedRefs = refs.Value;
                cancellationToken.ThrowIfCancellationRequested();
                string selectedBranch = capturedModule.GetSelectedBranch(emptyIfDetached: true);
                IGitRef? selectedRef = loadedRefs.FirstOrDefault(
                    gitRef => gitRef.IsHead && gitRef.Name == selectedBranch);

                ObjectId currentCheckout = selectedRef?.ObjectId ?? capturedModule.GetCurrentCheckout();

                // Exclude the 'stash' ref, it is specially handled when stashes are shown
                refsByObjectId = (showStashes
                        ? loadedRefs.Where(gitRef => gitRef.CompleteName != GitRefName.RefsStashPrefix)
                        : loadedRefs)
                    .Where(gitRef => !gitRef.ObjectId.IsZero)
                    .ToLookup(gitRef => gitRef.ObjectId);

                // The Avalonia selection belongs to the owning UI thread even while Git is streaming revisions.
                await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                // If HEAD changed, select the new checkout instead of the previous selection.
                loadCheckout = currentCheckout;
                _headId = currentCheckout;
                _revisionGraph.OnlyFirstParent = _filterInfo.ShowOnlyFirstParent;
                _revisionGraph.HeadId = currentCheckout;
                if (currentCheckout != previousCheckout)
                {
                    currentlySelectedObjectIds = currentCheckout.IsZero ? [] : [currentCheckout];
                }

                _pendingSelectedObjectIds = GetToBeSelectedRevisions(currentCheckout, currentlySelectedObjectIds);
                UpdateSelectedRef(capturedModule, loadedRefs, selectedRef);

                _refsByObjectId = refsByObjectId;

                // The ref labels read the colors cached by the module when they are painted
                try
                {
                    await getRemoteColors;

                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A refresh which has been replaced meanwhile must not report the failure
                    // nor cancel the refresh which replaced it
                    cancellationToken.ThrowIfCancellationRequested();

                    // The revisions are not added to the grid without the colors, do not wait for them forever
                    OnRevisionReaderError(ex);
                    return;
                }

                // Allow add revisions to the grid
                semaphoreUpdateGrid.Release();
                await TaskScheduler.Default;
                SuperProjectInfo? superprojectCurrentCheckout = await GetSuperprojectCheckoutAsync(capturedModule).ConfigureAwait(false);
                await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _superprojectCurrentCheckout = superprojectCurrentCheckout;
                if (firstRevisionReceived && _superprojectCurrentCheckout is not null)
                {
                    // Revision may be displayed already, explicit refresh needed
                    RefreshRealizedRows();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                OnRevisionReaderError(exception);
            }
        }, cancellationToken));

        // Apply settings early, adapt column widths, etc.
        // The settings are stored in the common git directory, which is resolved by a git command.
        _taskManager.FileAndForget(async () =>
        {
            _ = capturedModule.GitCommonDirectory;
            await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            Refresh();
        });

        if (!showStashes)
        {
            semaphoreUpdateGrid.Release();
        }
        else
        {
            _taskManager.FileAndForget(() => Task.Run(() =>
            {
                try
                {
                    // The stashes are listed by a git command, which must not delay painting the window
                    if (stashes.Value.Count == 0)
                    {
                        return;
                    }

                    stashesById = stashes.Value.ToDictionary(stash => stash.ObjectId);

                    // Git stores stashes in 2 or 3 commits. The (first) "stash" commit is listed by git-stash-list,
                    // does not include untracked files, may be stored in the third "untracked" commit.
                    // The second "index" commit are ignored (can be seen with reflog).
                    // Git creates the "untracked" commit also if there are no changes, these are filtered (adds marginal time to getting revisions).
                    // This command to list "untracked" commits is quite slow, why max number of "stash" commits
                    // to evaluate for untracked files is limited.
                    if (AppSettings.ShowReflogReferences)
                    {
                        // the "untracked" commits are already shown in the grid
                        return;
                    }

                    stashesByParentId = stashes.Value
                        .Where(stash => !stash.FirstParentId.IsZero)
                        .ToLookup(stash => stash.FirstParentId);

                    // "untracked" commits to insert (parent to "stash" commits)
                    Dictionary<ObjectId, ObjectId> untrackedIdByStashId = stashes.Value
                        .Where(stash => stash.ParentIds is { Count: >= 3 })
                        .Take(AppSettings.MaxStashesWithUntrackedFiles)
                        .ToDictionary(stash => stash.ObjectId, stash => stash.ParentIds![2]);
                    List<ObjectId> untrackedIds = [.. untrackedIdByStashId.Values.Distinct()];
                    Dictionary<ObjectId, GitRevision> untrackedRevs = new RevisionReader(capturedModule)
                        .GetRevisionsFromList(untrackedIds, cancellationToken)
                        .ToDictionary(revision => revision.ObjectId);
                    untrackedByStashId = [];
                    foreach ((ObjectId stashId, ObjectId untrackedId) in untrackedIdByStashId)
                    {
                        if (untrackedRevs.TryGetValue(untrackedId, out GitRevision? revision))
                        {
                            untrackedByStashId.Add(stashId, revision);
                        }
                    }

                    // Remove parents not included ("index" and empty "untracked" commits).
                    foreach (GitRevision stash in stashes.Value.Where(stash => !stash.FirstParentId.IsZero))
                    {
                        stash.ParentIds = untrackedByStashId.TryGetValue(stash.ObjectId, out GitRevision? untracked)
                            ? [stash.FirstParentId, untracked.ObjectId]
                            : [stash.FirstParentId];
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception exception)
                {
                    stashesById = null;
                    stashesByParentId = null;
                    untrackedByStashId = null;
                    OnRevisionReaderError(exception);
                }
                finally
                {
                    // Allow add revisions to the grid
                    semaphoreUpdateGrid.Release();
                }
            }, cancellationToken));
        }

        // Get info about all Git commits, update the grid
        _taskManager.FileAndForget(() => Task.Run(() =>
        {
            TaskManager.HandleExceptions(() =>
            {
                RevisionReader reader = new(capturedModule);
                bool hasNotes = AppSettings.ShowGitNotesColumn || AppSettings.ShowGitNotes;
                string effectivePathFilter = BuildPathFilter(pathFilter);
                reader.GetLog(observeRevisions, revisionFilter, effectivePathFilter, hasNotes,
                    ResourceManager.TranslatedStrings.Autostash, cancellationToken);
            }, OnRevisionReaderError);
        }, cancellationToken));

        // Initiate update left panel
        RevisionsLoading?.Invoke(this, loadEventArgs);

        return;

        static void UpdateSelectedRef(IGitModule module, IReadOnlyList<IGitRef> gitRefs, IGitRef? selectedRef)
        {
            if (selectedRef is null)
            {
                return;
            }

            selectedRef.IsSelected = true;
            IGitRef? selectedHeadMergeSource = gitRefs.FirstOrDefault(
                gitRef => selectedRef.IsTrackingRemote(gitRef));
            selectedHeadMergeSource?.IsSelectedHeadMergeSource = true;
        }

        string BuildPathFilter(string? path)
        {
            lock (_revisionLoadLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FilePathByObjectId?.Clear();
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            // Manual arguments must be quoted if needed (internal paths are quoted)
            // except for simple arguments without any quotes or spaces
            path = path.Trim();
            bool multipleArgs = false;
            if (!path.Any(c => c == '"') && !path.Any(c => c == '\''))
            {
                if (!path.Any(c => c == ' '))
                {
                    path = path.Quote();
                }
                else
                {
                    multipleArgs = true;
                }
            }
            else if (path.Count(c => c == '"') + path.Count(c => c == '\'') > 2)
            {
                // Basic detection of multiple quoted strings (let the Git command fail for more advanced usage)
                multipleArgs = true;
            }

            if (!AppSettings.FollowRenamesInFileHistory

                // The command line can be very long for folders, just ignore.
                || path.EndsWith('/')
                || path.EndsWith("/\"")

                // --follow only accepts exactly one argument, error for all other
                || multipleArgs)
            {
                return path;
            }

            // git log --follow is not working as expected (see https://stackoverflow.com/questions/46487476/git-log-follow-graph-skips-commits)
            //
            // But we can take a more complicated path to get reasonable results:
            //  1. use git log --follow to get all previous filenames of the file we are interested in
            //  2. use git log "list of files names" to get the history graph
            GitArgumentBuilder args = new("log")
            {
                // --name-only will list each filename on a separate line, ending with an empty line
                $"--format=\"{_objectIdPrefix}%H\"",
                "--name-only",
                "--follow",
                FindRenamesAndCopiesOpts(),
                "--",
                path.QuoteIfNotQuotedAndNE(),
            };

            HashSet<string> fileNames = [];
            foreach (string fileName in ParseFileNames(capturedModule, args, cancellationToken))
            {
                fileNames.Add(fileName);
            }

            // Add path in case of no matches so result is never empty
            // This also occurs if Git detects more than one path argument
            string effectivePathFilter = fileNames.Count == 0
                ? path
                : string.Join(string.Empty, fileNames.Select(fileName => @$" ""{fileName}"""));

            // Windows commands have a max length of 32267 characters,
            // git-log command is normally around 200 characters.
            if (effectivePathFilter.Length <= 31000)
            {
                return effectivePathFilter;
            }

            this.InvokeAndForget(() =>
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    MessageBoxes.ShowError(
                        GetOwner(),
                        $"Ignoring too long pathfilter ({effectivePathFilter.Length}). (Are you trying to filter a folder?)",
                        "Cannot follow file renames");
                }
            });
            return path;
        }

        void OnRevisionRead(IReadOnlyList<GitRevision> revisions)
        {
            // This runs on the thread pool, so it can still be invoked for a load which has meanwhile been
            // cancelled and superseded. Its revisions must not be added to the grid, they may even belong to
            // another repository. OperationCanceledException must not escape either, it would kill the app.
            try
            {
                OnRevisionReadCore(revisions);
            }
            catch (OperationCanceledException)
            {
            }
        }

        void OnRevisionReadCore(IReadOnlyList<GitRevision> revisions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!firstRevisionReceived)
            {
                // Wait for refs,CurrentCheckout and stashes as second step
                Dispatcher.UIThread.Post(() =>
                {
                    if (!cancellationToken.IsCancellationRequested && _isRefreshingRevisions)
                    {
                        ShowLoading(showSpinner: false);
                    }
                });
                semaphoreUpdateGrid.Wait(cancellationToken);
                semaphoreUpdateGrid.Wait(cancellationToken);
                firstRevisionReceived = true;
            }

            cancellationToken.ThrowIfCancellationRequested();

            const int artificialCommitCount = 2;
            List<GitRevision> revisionsToDisplay = new(capacity: revisions.Count + stashes.Value.Count + artificialCommitCount);

            foreach (GitRevision revision in revisions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Avalonia ListBox rows need the duplicate rejection supplied by the original graph-backed grid.
                if (!insertedStashIds.Add(revision.ObjectId))
                {
                    continue;
                }

                if (stashesById is not null && stashesById.Count != 0)
                {
                    if (stashesById.TryGetValue(revision.ObjectId, out GitRevision? gridStash))
                    {
                        revision.ReflogSelector = gridStash.ReflogSelector;

                        // Do not add this again (when the main commit is handled)
                        stashesById.Remove(revision.ObjectId);
                    }
                    else if (stashesByParentId?.Contains(revision.ObjectId) is true)
                    {
                        foreach (GitRevision stash in stashesByParentId[revision.ObjectId])
                        {
                            // Add if not already added (reflogs etc list before parent commit)
                            if (stashesById.ContainsKey(stash.ObjectId))
                            {
                                revisionsToDisplay.Add(stash);
                                insertedStashIds.Add(stash.ObjectId);

                                // Remove current stash from list of stashes to display
                                stashesById.Remove(stash.ObjectId);

                                if (untrackedByStashId!.TryGetValue(stash.ObjectId, out GitRevision? untracked)
                                    && insertedStashIds.Add(untracked.ObjectId))
                                {
                                    revisionsToDisplay.Add(untracked);
                                }
                            }
                        }
                    }
                }

                // Look up any refs associated with this revision
                revision.Refs = refsByObjectId![revision.ObjectId].AsReadOnlyList();

                if (!headIsHandled && (revision.ObjectId.Equals(loadCheckout) || loadCheckout.IsZero))
                {
                    // Insert artificial worktree/index just before HEAD (CurrentCheckout)
                    // If grid is filtered and HEAD not visible, insert in OnRevisionReadCompleted()
                    headIsHandled = true;
                    AddRange(revisionsToDisplay);
                    revisionsToDisplay.Clear();
                    AddArtificialRevisions();
                }

                revisionsToDisplay.Add(revision);
            }

            AddRange(revisionsToDisplay);
            return;
        }

        bool ShowArtificialRevisions()
        {
            return ShowUncommittedChangesIfPossible
                && AppSettings.RevisionGraphShowArtificialCommits
                && !capturedModule.IsBareRepository();
        }

        // Add artificial revisions to the graph.
        bool AddArtificialRevisions(IReadOnlyList<ObjectId>? headParents = null)
        {
            if (!ShowArtificialRevisions())
            {
                return false;
            }

            string userName = capturedModule.GetEffectiveSetting(SettingKeyString.UserName);
            string userEmail = capturedModule.GetEffectiveSetting(SettingKeyString.UserEmail);

            GitRevision workTreeRev = new(ObjectId.WorkTreeId)
            {
                Author = userName,
                AuthorUnixTime = 0,
                AuthorEmail = userEmail,
                Committer = userName,
                CommitUnixTime = 0,
                CommitterEmail = userEmail,
                Subject = ResourceManager.TranslatedStrings.Workspace,
                ParentIds = new[] { ObjectId.IndexId },
                Notes = ""
            };
            GitRevision indexRev = new(ObjectId.IndexId)
            {
                Author = userName,
                AuthorUnixTime = 0,
                AuthorEmail = userEmail,
                Committer = userName,
                CommitUnixTime = 0,
                CommitterEmail = userEmail,
                Subject = ResourceManager.TranslatedStrings.Index,
                ParentIds = loadCheckout.IsZero ? null : new[] { loadCheckout },
                Notes = ""
            };

            if (headParents is null)
            {
                // Add as normal commits at current position
                AddRange([workTreeRev, indexRev]);
            }
            else
            {
                // Insert before headParents if they are found, otherwise first.
                lock (_revisionLoadLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _revisionGraph.Insert(workTreeRev, indexRev, headParents);
                }
            }

            return true;
        }

        void OnRevisionReaderError(Exception exception)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                // This load has been cancelled and superseded. Reporting the error would cancel the load which
                // replaced it and would replace its grid with an ErrorControl.
                return;
            }

            Dispatcher.UIThread.Post(() => this.OnRevisionReaderError(exception, cancellationToken));
        }

        void OnRevisionReadCompleted()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                // This load has been cancelled and superseded, the grid belongs to a newer load now.
                return;
            }

            try
            {
                OnRevisionReadCompletedCore();
            }
            catch (OperationCanceledException)
            {
            }
        }

        void OnRevisionReadCompletedCore()
        {
            if (!firstRevisionReceived)
            {
                semaphoreUpdateGrid.Wait(cancellationToken);
                semaphoreUpdateGrid.Wait(cancellationToken);
            }

            IReadOnlyList<ObjectId>? headParents = null;
            if (!headIsHandled && ShowArtificialRevisions())
            {
                if (!loadCheckout.IsZero)
                {
                    // Not found, so search for its parents
                    headParents = TryGetParents(capturedModule, _filterInfo, loadCheckout).ToList();
                }

                // HEAD where to insert the artificial was not found
                // (can occur when filtering or limiting number of loaded commits)
                // Try to find the revision where to attach the artificial, first is not found
                // null means that no matching should be done (just add), so use an empty list if no parents were found
                AddArtificialRevisions(headParents ?? []);
            }

            lock (_revisionLoadLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _revisionGraph.LoadingCompleted();

                // Finish the row cache (including segment straightening); before this final pass
                // GetSegmentsForRow reports the cache dirty and rows render without a graph.
                int lastRowIndex = _revisionGraph.Count - 1;
                _revisionGraph.CacheTo(lastRowIndex, lastRowIndex, cancellationToken);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                // Retain the stream's posted batch order and use the owner's factory for any async fallback.
                _taskManager.FileAndForget(async () =>
                {
                    // Snapshot the current request on the owner's UI thread before searching its ancestors.
                    await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    ObjectId fallbackSelectionId = _pendingSelectedObjectIds.FirstOrDefault();

                    bool searchParents = !fallbackSelectionId.IsZero && !fallbackSelectionId.IsArtificial
                        && !_revisions.Any(revision => _pendingSelectedObjectIds.Contains(revision.ObjectId));
                    IReadOnlyList<ObjectId>? parents = null;
                    if (searchParents)
                    {
                        // Try to reuse headParents for parents to the commit to be selected
                        if (headParents is not null && fallbackSelectionId == loadCheckout)
                        {
                            parents = headParents;
                        }
                        else if (headParents?.ToList().IndexOf(fallbackSelectionId) is int index and >= 0)
                        {
                            parents = headParents.Skip(index + 1).ToList();
                        }
                        else
                        {
                            // Ignore if the not selected is artificial, it is likely that the settings was changed
                            await TaskScheduler.Default;
                            parents = TryGetParents(capturedModule, _filterInfo, fallbackSelectionId).ToList();
                        }
                    }

                    await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    OnLoadingCompleted(cancellationToken, fallbackSelectionId, parents);
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        RevisionsLoaded?.Invoke(this, loadEventArgs);
                        LaunchBuildServerInfoFetchOperation(cancellationToken);
                    }
                });
            });
        }

        static async Task<SuperProjectInfo?> GetSuperprojectCheckoutAsync(IGitModule module)
        {
            if (module.SuperprojectModule is null)
            {
                return null;
            }

            SuperProjectInfo superProjectInfo = new();
            (char code, ObjectId commit) = await module.GetSuperprojectCurrentCheckoutAsync().ConfigureAwait(false);
            if (code == 'U')
            {
                // return local and remote hashes
                ConflictData conflict = await module.SuperprojectModule.GetConflictAsync(module.SubmodulePath).ConfigureAwait(false);
                superProjectInfo.ConflictBase = conflict.Base.ObjectId;
                superProjectInfo.ConflictLocal = conflict.Local.ObjectId;
                superProjectInfo.ConflictRemote = conflict.Remote.ObjectId;
            }
            else
            {
                superProjectInfo.CurrentCommit = commit;
            }

            Dictionary<IGitRef, IGitItem?> refs = await module.SuperprojectModule
                .GetSubmoduleItemsForEachRefAsync(module.SubmodulePath, noLocks: true)
                .ConfigureAwait(false);
            if (refs is not null)
            {
                superProjectInfo.Refs = refs
                    .Where(item => item.Value is not null && !item.Value.ObjectId.IsZero)
                    .GroupBy(item => item.Value!.ObjectId)
                    .ToDictionary(
                        group => group.Key,
                        group => (IReadOnlyList<IGitRef>)[.. group.Select(item => item.Key)]);
            }

            return superProjectInfo;
        }

        // Avalonia collection notifications run on the dispatcher after the shared graph receives the batch.
        void AddRange(IEnumerable<GitRevision> revisions)
        {
            const int batchSize = 1024;
            foreach (GitRevision[] batch in revisions.Chunk(batchSize))
            {
                AddToGraph(batch, cancellationToken);
                Dispatcher.UIThread.Post(() => AppendRevisions(batch, cancellationToken));
            }
        }

#pragma warning disable CS1587 // XML comment is not placed on a valid language element
        /// <summary>
        /// Select initial revision(s) in the grid.
        /// Get the revision(s) currently selected in the grid, to be selected at next refresh.
        /// If SelectedId is set, select that revision instead.
        /// The SelectedId is the last selected commit in the grid (with related CommitInfo in Browse).
        /// The FirstId is first selected, the first commit in a diff.
        /// </summary>
        IReadOnlyList<ObjectId> GetToBeSelectedRevisions(ObjectId currentCheckout, IReadOnlyList<ObjectId> currentlySelectedObjectIds)
#pragma warning restore CS1587 // XML comment is not placed on a valid language element
        {
            if (!SelectedId.IsZero)
            {
                IReadOnlyList<ObjectId> toBeSelectedObjectIds;
                if (!FirstId.IsZero)
                {
                    toBeSelectedObjectIds = new ObjectId[] { FirstId, SelectedId };
                    FirstId = default;
                }
                else
                {
                    toBeSelectedObjectIds = new ObjectId[] { SelectedId };
                }

                SelectedId = default;
                return toBeSelectedObjectIds;
            }

            return currentlySelectedObjectIds.Count > 0
                ? currentlySelectedObjectIds
                : currentCheckout.IsZero
                    ? []
                    : new ObjectId[] { currentCheckout };
        }

        IEnumerable<ObjectId> TryGetParents(IGitModule module, FilterInfo filterInfo, ObjectId objectId)
        {
            // Limit the search to decrease command time (this may add seconds in big repos)
            // It is only the first that are considered interesting to select.
            GitArgumentBuilder args = new("rev-list")
            {
                $"--max-count=50",
                objectId
            };

            ExecutionResult result = module.GitExecutable.Execute(args, throwOnErrorExit: false, cancellationToken: cancellationToken);
            foreach (string line in result.StandardOutput.LazySplit('\n'))
            {
                if (ObjectId.TryParse(line, out ObjectId parentId))
                {
                    yield return parentId;
                }
            }
        }
    }

    #endregion

    /// <summary>
    /// Returns the name of a file in a specific revision (following renames and merge commits).
    /// </summary>
    /// <param name="path">The path to the file to get the name of</param>
    /// <param name="objectId">The revision to get the file name in</param>
    /// <returns>The name of the file at <paramref name="path"/> in revision identified by <paramref name="objectId"/>; <see langword="null"/> if not available.</returns>
    public string? GetRevisionFileName(string path, ObjectId objectId)
    {
        if (objectId.IsZero)
        {
            return null;
        }

        if (FilePathByObjectId?.TryGetValue(objectId, out string? fileName) is true)
        {
            return fileName;
        }

        GitArgumentBuilder args = new("log")
        {
            // --name-only will list each filename on a separate line, ending with an empty line
            $"--format=\"{_objectIdPrefix}%H\"",
            "--name-only",
            "--follow",
            "--diff-merges=separate",
            FindRenamesAndCopiesOpts(),
            objectId.ToString(),
            "--max-count=1",
            "--",
            path.QuoteIfNotQuotedAndNE(),
        };

        return ParseFileNames(Module, args, cancellationToken: default).FirstOrDefault();
    }

    private IEnumerable<string> ParseFileNames(IGitModule module, GitArgumentBuilder args, CancellationToken cancellationToken)
    {
        ExecutionResult result = module.GitExecutable.Execute(
            args,
            outputEncoding: GitModule.LosslessEncoding,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);
        if (!result.ExitedSuccessfully)
        {
            yield break;
        }

        ObjectId currentObjectId = default;
        foreach (string? line in result.StandardOutput.LazySplit('\n').Select(GitModule.ReEncodeFileNameFromLossless))
        {
            if (string.IsNullOrEmpty(line))
            {
                // empty line after sha
                continue;
            }

            if (line.StartsWith(_objectIdPrefix))
            {
                // Parse error, ignore
                currentObjectId = line.Length >= ObjectId.Sha1CharCount + _objectIdPrefix.Length
                    && ObjectId.TryParse(line, offset: _objectIdPrefix.Length, out ObjectId parsedId)
                        ? parsedId
                        : default;
                continue;
            }

            if (currentObjectId.IsZero)
            {
                // Parsing has failed, ignore
                continue;
            }

            // Add only the first file to the dictionary
            cancellationToken.ThrowIfCancellationRequested();
            FilePathByObjectId?.TryAdd(currentObjectId, line);
            yield return line;
        }
    }

    /// <summary>
    /// The parents for commits are replaced with the parent in the graph (as all commits may not be included)
    /// See https://git-scm.com/docs/git-log#Documentation/git-log.txt---parents
    /// </summary>
    private bool ParentsAreRewritten => _parentsAreRewritten;

    internal bool FilterIsApplied()
        => _filterInfo.HasFilter;

    private void OnGridViewSelectionChanged(object? sender, EventArgs e)
    {
        // A real selection supersedes the load's pending restoration, as in RevisionDataGridView.
        _pendingSelectedObjectIds = [];
        _parentChildNavigationHistory.RevisionsSelectionChanged();

        if (GetSelectedRevisionOrDefault() is GitRevision latestSelectedRevision)
        {
            _latestSelectedRowIndex = GetRevisionIndex(latestSelectedRevision);
        }

        _selectionTimer.Stop();
        _selectionTimer.Start();

        (ObjectId first, GitRevision? selected) = GetFirstAndSelected();
        compareToWorkingDirectoryMenuItem.IsEnabled = selected is not null && selected.ObjectId != ObjectId.WorkTreeId;
        compareWithCurrentBranchToolStripMenuItem.IsEnabled = !string.IsNullOrWhiteSpace(CurrentBranch.Value);
        compareSelectedCommitsMenuItem.IsEnabled = !first.IsZero && selected is not null;
        openCommitsWithDiffToolMenuItem.IsEnabled = !first.IsZero && selected is not null;

        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        HighlightRevisionsByAuthor(selectedRevisions);
        RefreshSelection();
        if (selectedRevisions.Count == 1 && selected is not null)
        {
            _navigationHistory.Push(selected.ObjectId);
        }
    }

    private void AddColumn(ColumnProvider columnProvider)
    {
        columnProvider.Index = _columnProviders.Count;
        _columnProviders.Add(columnProvider);
    }

    internal void ApplyColumnSettings()
    {
        _revisionGraphColumnProvider.RevisionGraphDrawStyle
            = AppSettings.RevisionGraphDrawNonRelativesGray ? RevisionGraphDrawStyle.DrawNonRelativesGray : RevisionGraphDrawStyle.Normal;

        // restore its resizable state
        _lastVisibleResizableColumn?.Resizable = true;

        // columns could change their Resizable state, e.g. the BuildStatusColumnProvider
        foreach (ColumnProvider columnProvider in _columnProviders)
        {
            columnProvider.ApplySettings();
            columnProvider.OnColumnWidthChanged();
        }

        // suppress the manual resizing of the last visible column because it will be resized when the maximized column is resized
        //// LINQ because the following did not work reliable:
        //// _lastVisibleResizableColumn = _gridView.Columns.GetLastColumn(DataGridViewElementStates.Visible | DataGridViewElementStates.Resizable, DataGridViewElementStates.None);
        _lastVisibleResizableColumn = _columnProviders
            .Select(provider => provider.Column)
            .Last(column => column.IsVisible && column.Resizable);
        _lastVisibleResizableColumn.Resizable = false;

        foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
        {
            row.ApplyColumnLayout();
        }
    }

    private void HighlightRevisionsByAuthor(in IReadOnlyList<GitRevision> selectedRevisions)
    {
        if (TryGetUICommandsDirect(out IGitUICommands? commands)
            && _authorHighlighting.ProcessRevisionSelectionChange(
                commands.Module,
                selectedRevisions))
        {
            RefreshSelection();
        }
    }

    private bool DeleteSingleRef()
    {
        if (SelectedRevision is not GitRevision revision)
        {
            return false;
        }

        IGitRef[] refs =
        [
            .. new GitRefListsForRevision(revision)
                .GetDeletableRefs(Module.GetSelectedBranch())
                .Where(gitRef => !gitRef.IsRemote),
        ];
        if (refs.Length != 1)
        {
            return false;
        }

        if (refs[0].IsTag)
        {
            UICommands.StartDeleteTagDialog(GetOwner(), refs[0].Name);
        }
        else
        {
            UICommands.StartDeleteBranchDialog(GetOwner(), refs[0].Name);
        }

        return true;
    }

    private void RenameRef()
    {
        GitRevision? selectedRevision = LatestSelectedRevision;
        if (selectedRevision is null)
        {
            return;
        }

        InitiateRefAction(
            new GitRefListsForRevision(selectedRevision).GetRenameableLocalBranches(),
            gitRef => UICommands.StartRenameDialog(GetOwner(), gitRef.Name),
            FormQuickGitRefSelector.QuickAction.Rename);
    }

    private WinFormsShims.IWin32Window? GetOwner()
        => ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window;

    /// <summary>
    ///  Starts (re)loading the history of <paramref name="module"/> in the background,
    ///  streaming batches into the list as they are parsed.
    /// </summary>
    public void ReloadRevisions(
        IGitModule module,
        string revisionFilter = "--all",
        ObjectId selectedObjectId = default,
        string pathFilter = "",
        Func<RefsFilter, IReadOnlyList<IGitRef>>? getRefs = null,
        bool forceRefresh = true)
    {
        // An explicit repository/filter reload supersedes the reader still streaming old rows.
        CancelRefreshRevisions();
        _lastModule = module;
        _lastRevisionFilter = revisionFilter;
        _lastPathFilter = pathFilter;
        if (!selectedObjectId.IsZero)
        {
            SelectedId = selectedObjectId;
        }

        PerformRefreshRevisions(getRefs!, forceRefresh);
    }

    private void DeleteRef()
    {
        GitRevision? selectedRevision = LatestSelectedRevision;
        if (selectedRevision is null)
        {
            return;
        }

        InitiateRefAction(
            new GitRefListsForRevision(selectedRevision).GetDeletableRefs(CurrentBranch.Value),
            gitRef =>
            {
                if (gitRef.IsTag)
                {
                    UICommands.StartDeleteTagDialog(GetOwner(), gitRef.Name);
                }
                else if (gitRef.IsRemote)
                {
                    UICommands.StartDeleteRemoteBranchDialog(GetOwner(), gitRef.Name);
                }
                else
                {
                    UICommands.StartDeleteBranchDialog(GetOwner(), gitRef.Name);
                }
            },
            FormQuickGitRefSelector.QuickAction.Delete);
    }

    internal void RefreshRealizedRows()
    {
        foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
        {
            row.RefreshCells();
        }
    }

    /// <summary>
    ///  Selects and scrolls to the given revision, or retains it until the active load reaches it.
    /// </summary>
    public void SelectRevision(ObjectId objectId)
    {
        if (!SetSelectedRevision(objectId))
        {
            _pendingSelectedObjectIds = [objectId];
        }
    }

    // If clicking while loading, cancel load-select
    private void OnGridViewMouseDown(object? sender, PointerPressedEventArgs e)
    {
        PointerPointProperties properties = e.GetCurrentPoint(_gridView).Properties;
        if (properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
        {
            NavigateBackward();
            e.Handled = true;
        }
        else if (properties.PointerUpdateKind == PointerUpdateKind.XButton2Pressed)
        {
            NavigateForward();
            e.Handled = true;
        }

        if (properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && _maximizedColumn is not null && _lastVisibleResizableColumn is not null
            && FindColumnResizeTarget(e) is { } target)
        {
            ColumnProvider provider = target.Provider;
            RevisionRowControl row = target.Row;
            int maximizedIndex = _columnProviders.FindIndex(item => item.Column == _maximizedColumn);
            int lastIndex = _columnProviders.FindIndex(item => item.Column == _lastVisibleResizableColumn);
            double width = row.ColumnDefinitions[provider.Index].ActualWidth;
            double edge = row.ColumnDefinitions.Take(provider.Index + 1).Sum(column => column.ActualWidth);
            double rowOffset = row.TranslatePoint(default, _gridView)?.X ?? 0;

            // make resizing of the maximized column work and restore the settings afterwards
            _maximizedColumn.Width = new GridLength(row.ColumnDefinitions[maximizedIndex].ActualWidth); // None must be set before Fill
            _lastVisibleResizableColumn.Width = new GridLength(1, GridUnitType.Star);
            UpdateColumnLayouts();
            _gridView.PointerCaptureLost += OnGridViewMouseCaptureChanged;
            _ = new ColumnResizeSession(_gridView, pnlRevisionGrid, e, width, edge + rowOffset,
                provider.Column.MinimumWidth, row.Bounds.Width - edge + width - 1,
                resizedWidth =>
                {
                    provider.Column.Width = new GridLength(resizedWidth);
                    provider.OnColumnWidthChanged();
                    UpdateColumnLayouts();
                    _gridView.UpdateLayout();
                });

            void OnGridViewMouseCaptureChanged(object? ignoredSender, PointerCaptureLostEventArgs ignoredArgs)
            {
                // Avalonia capture-loss events bubble from descendants; the source observes only its own grid.
                if (!ReferenceEquals(ignoredArgs.Source, _gridView))
                {
                    return;
                }

                _gridView.PointerCaptureLost -= OnGridViewMouseCaptureChanged;
                _lastVisibleResizableColumn.Width = new GridLength(row.ColumnDefinitions[lastIndex].ActualWidth); // None must be set before Fill
                _maximizedColumn.Width = new GridLength(1, GridUnitType.Star);
                UpdateColumnLayouts();
            }
        }

        _pendingSelectedObjectIds = [];
    }

    // Framework constraint: hidden-header ListBox rows need DataGridView's six-pixel divider hit zone.
    private (ColumnProvider Provider, RevisionRowControl Row)? FindColumnResizeTarget(PointerEventArgs e)
    {
        foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
        {
            Avalonia.Point point = e.GetPosition(row);
            if (!new Rect(row.Bounds.Size).Contains(point))
            {
                continue;
            }

            double right = 0;
            foreach (ColumnProvider provider in _columnProviders)
            {
                right += row.ColumnDefinitions[provider.Index].ActualWidth;
                if (provider.Column.IsVisible && provider.Column.Resizable && Math.Abs(point.X - right) < 6)
                {
                    return (provider, row);
                }
            }
        }

        return null;
    }

    internal void UpdateColumnLayouts()
    {
        foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
        {
            row.ApplyColumnLayout();
        }
    }

    internal bool TryGetSuperProjectInfo([System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SuperProjectInfo? spi)
    {
        // If _superprojectCurrentCheckout is not yet calculated when the grid is shown,
        // a separate Refresh() will be invoked to update the row later.
        spi = _superprojectCurrentCheckout;
        return spi is not null;
    }

    private void OnGridViewDoubleClick(object? sender, TappedEventArgs e)
    {
        DoubleClickRevision?.Invoke(this, new DoubleClickRevisionEventArgs(GetSelectedRevisionOrDefault()));
        if (!DoubleClickDoesNotOpenCommitInfo)
        {
            ViewSelectedRevisions();
        }
    }

    private void OnGridViewMouseClick(object? sender, PointerReleasedEventArgs e)
    {
        // Avalonia supplies the row's visual source instead of DataGridView.HitTest coordinates.
        ListBoxItem? row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        _latestSelectedRowIndex = row is null ? -1 : _gridView.IndexFromContainer(row);

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            HighlightSelectedBranch();
        }
    }

    private void OnGridViewKeyDown(object? sender, KeyEventArgs e)
    {
        _rightClickedHitInfo = null;
        _contextMenuModifiers = e.KeyModifiers;

        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Home or Key.End && _revisions.Count > 0)
        {
            int index = e.Key == Key.Home ? 0 : _revisions.Count - 1;
            _gridView.SelectedItems?.Clear();
            _gridView.SelectedIndex = index;
            NativeListBoxRowScroll.ScrollIntoView(_gridView, _revisions[index]);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C)
        {
            IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
            if (selectedRevisions.Count > 0)
            {
                ClipboardUtil.TrySetText(string.Join(Environment.NewLine, selectedRevisions.Reverse().Select(revision => revision.ObjectId)));
            }

            e.Handled = true;
            return;
        }
    }

    private void _gridView_CellMouseEnter(object? sender, PointerEventArgs e)
    {
        if (sender is Control cell)
        {
            cell.Cursor = cell.Classes.Contains("revision-build-status-cell")
                && cell.DataContext is GitRevision { BuildStatus.Url: { } url }
                && !string.IsNullOrWhiteSpace(url)
                    ? new Cursor(StandardCursorType.Hand)
                    : null;
        }
    }

    private void OnGridViewCellMouseMove(object? sender, PointerEventArgs e)
    {
        if (sender is not Control cell)
        {
            return;
        }

        RevisionGridRefRenderer.RefLabelControl? hitInfo = GetHitInfo();
        _toolTipProvider.OnCellMouseMove(cell, e);
        _messageColumnProvider.SetHighlight(cell.Classes.Contains("revision-message-cell") ? cell : null, hitInfo);
        return;

        RevisionGridRefRenderer.RefLabelControl? GetHitInfo()
        {
            if (!cell.Classes.Contains("revision-message-cell") || cell.DataContext is not GitRevision revision)
            {
                return null;
            }

            return _messageColumnProvider.HitTest(GetRevisionIndex(revision), e.GetPosition(this));
        }
    }

    private void OnGridViewCellMouseLeave(object? sender, PointerEventArgs e)
    {
        if (!mainContextMenu.IsOpen && _rightClickedHitInfo is null)
        {
            ClearRefHighlight();
        }
    }

    private void ClearRefHighlight()
        => _messageColumnProvider.SetHighlight(cell: null, label: null);

    private void AttachOwnerWindow()
    {
        Window? ownerWindow = TopLevel.GetTopLevel(this) as Window;
        if (ReferenceEquals(_ownerWindow, ownerWindow))
        {
            return;
        }

        DetachOwnerWindow();
        _ownerWindow = ownerWindow;
        if (_ownerWindow is not null)
        {
            _ownerWindow.Deactivated += OnOwnerWindowDeactivated;
        }
    }

    private void DetachOwnerWindow()
    {
        if (_ownerWindow is not null)
        {
            _ownerWindow.Deactivated -= OnOwnerWindowDeactivated;
            _ownerWindow = null;
        }
    }

    private void OnOwnerWindowDeactivated(object? sender, EventArgs e)
        => _toolTipProvider.Hide();

    internal void UpdateLaneHighlightForRevision(IGitRef? gitRef, GitRevision? revision)
    {
        int rowIndex = revision is not null
            && _revisionGraph.TryGetRowIndex(revision.ObjectId, out int revisionRowIndex)
                ? revisionRowIndex
                : -1;
        UpdateLaneHighlight(gitRef, rowIndex);
    }

    private void UpdateLaneHighlight(IGitRef? gitRef, int rowIndex)
    {
        this.InvokeAndForget(() => _revisionGraphColumnProvider.SetHoverHighlightAsync(gitRef, rowIndex));
    }

    private void OnGridViewCellMouseDown(object? sender, PointerPressedEventArgs e)
    {
        try
        {
            PointerPointProperties properties = e.GetCurrentPoint(_gridView).Properties;
            _rightClickedHitInfo = null;
            _contextMenuModifiers = e.KeyModifiers;
            if (e.Source is not Visual source)
            {
                return;
            }

            GitRevision? revision = source.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .Select(control => control.DataContext)
                .OfType<GitRevision>()
                .FirstOrDefault();

            // Check if a ref label was clicked in the message column
            Control? messageCell = source.GetSelfAndVisualAncestors()
                .OfType<Control>()
                .FirstOrDefault(control => control.Classes.Contains("revision-message-cell"));
            RevisionGridRefRenderer.RefLabelControl? label = revision is not null && messageCell is not null
                ? _messageColumnProvider.HitTest(GetRevisionIndex(revision), e.GetPosition(this))
                : null;

            bool leftButton = properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed;
            if (leftButton
                && source.GetSelfAndVisualAncestors().OfType<BuildStatusColumnProvider.BuildStatusTextBlock>().Any())
            {
                return;
            }

            bool addRelatedRefToSelection = leftButton
                && e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && revision is not null
                && _gridView.SelectedItems is { Count: 1 } selectedItems
                && selectedItems.Contains(revision);
            if (addRelatedRefToSelection)
            {
                ScrollViewer? scrollViewer = _gridView.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
                Vector scrollOffset = scrollViewer?.Offset ?? default;
                if (label?.GitRef is { } gitRef)
                {
                    if (gitRef is NestledVirtualRef)
                    {
                        // Let the related ref be added to the selection afterwards in order to simulate standard Ctrl+click behavior.
                        // For this, let ListBox's native Ctrl+click processing select this revision again first.
                        _gridView.SelectedItems?.Clear();
                        Dispatcher.UIThread.Post(
                            () =>
                            {
                                GoToRelatedRef(gitRef, toggleSelection: true);
                                RestoreScrollOffset();
                            },
                            DispatcherPriority.Input);
                        return;
                    }

                    // Select the related ref.
                    GoToRelatedRef(gitRef);
                }
                else if (revision!.IsArtificial)
                {
                    // Diff with the previous revision as amend preview.
                    GoToRef("HEAD~1", showNoRevisionMsg: false);
                }
                else
                {
                    return;
                }

                // The related or the previous revision is now selected. Return early so that the ListBox's
                // native Ctrl+click processing adds the clicked row to the selection (instead of
                // toggling it off again, which would happen if we selected it here first).
                Dispatcher.UIThread.Post(RestoreScrollOffset, DispatcherPriority.Loaded);
                return;

                void RestoreScrollOffset()
                {
                    if (scrollViewer is not null)
                    {
                        scrollViewer.Offset = scrollOffset;
                    }
                }
            }

            if (properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed && revision is not null)
            {
                // DataGridView keeps its current cell on right-click; do not let ListBox move keyboard focus or its caret.
                e.Handled = true;
                _rightClickedHitInfo = label;
                _messageColumnProvider.SetHighlight(messageCell, label);
                int rowIndex = GetRevisionIndex(revision);
                if (_latestSelectedRowIndex == rowIndex
                    && IsValidRevisionIndex(_latestSelectedRowIndex)
                    && _gridView.SelectedItems?.Contains(revision) == true)
                {
                    return;
                }

                _latestSelectedRowIndex = rowIndex;
                _gridView.SelectedItems?.Clear();

                if (IsValidRevisionIndex(_latestSelectedRowIndex))
                {
                    _gridView.SelectedItem = revision;
                }
            }
        }
        catch (Exception)
        {
            // Checks for bounds seems not enough. See https://github.com/gitextensions/gitextensions/issues/8475
        }
    }

    public void ViewSelectedRevisions()
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        if (selectedRevisions.Count > 0 && !selectedRevisions[0].IsArtificial)
        {
            WinFormsShims.Form ProvideForm()
            {
                return new ModelessForm(new FormCommitDiff(UICommands, selectedRevisions[0].ObjectId));
            }

            UICommands.ShowModelessForm(GetOwner(), false, null, null, ProvideForm);
        }
        else if (selectedRevisions.Count == 0)
        {
            UICommands.StartCompareRevisionsDialog(GetOwner());
        }
    }

    /// <summary>Gets or replaces the context menu attached to revision rows.</summary>
    public ContextMenu? RevisionContextMenu
    {
        get => _gridView.ContextMenu;
        set => _gridView.ContextMenu = value;
    }

    private void CreateTagToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartCreateTagDialog(GetOwner(), revision);
        }
    }

    private void ResetCurrentBranchToHereToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return;
        }

        UICommands.DoActionOnRepo(() =>
        {
            using FormResetCurrentBranch form = FormResetCurrentBranch.Create(UICommands, revision);
            return form.ShowDialog(GetOwner()) == WinFormsShims.DialogResult.OK;
        });
    }

    private void ResetChangesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartResetChangesDialog(
            GetOwner(),
            Module.GetWorkTreeFiles(),
            onlyWorkTree: LatestSelectedRevision?.ObjectId == ObjectId.WorkTreeId);
        ArtificialChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCommitDialog(GetOwner());
    }

    #endregion

    private void ResetAnotherBranchToHereToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return;
        }

        UICommands.DoActionOnRepo(() =>
        {
            using FormResetAnotherBranch form = FormResetAnotherBranch.Create(UICommands, revision);
            return form.ShowDialog(GetOwner()) == WinFormsShims.DialogResult.OK;
        });
    }

    private void CreateNewBranchToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartCreateBranchDialog(GetOwner(), revision.ObjectId);
        }
    }

    internal static bool CanDropPatchFiles(IReadOnlyList<string> fileNames)
        => fileNames.Count > 0
            && fileNames.All(fileName => fileName.EndsWith(".patch", StringComparison.InvariantCultureIgnoreCase));

    private static string[] GetDroppedFileNames(IDataTransfer dataTransfer)
        => [.. (dataTransfer.TryGetFiles() ?? [])
            .Select(file => file.TryGetLocalPath())
            .OfType<string>()];

    /// <inheritdoc />
    public void ShowReflog()
    {
        if (!_filterInfo.ShowReflogReferences)
        {
            _filterInfo.ShowReflogReferences = true;
            RefreshFilteredRevisions();
        }
    }

    /// <inheritdoc />
    public void ShowAllBranches()
    {
        if (_filterInfo.IsShowAllBranchesChecked)
        {
            return;
        }

        _filterInfo.ByBranchFilter = false;
        _filterInfo.ShowCurrentBranchOnly = false;
        RefreshFilteredRevisions();
    }

    /// <inheritdoc />
    public void ShowFilteredBranches()
    {
        if (_filterInfo.IsShowFilteredBranchesChecked)
        {
            return;
        }

        // Must be able to set ByBranchFilter without a filter to edit it
        _filterInfo.ByBranchFilter = true;
        _filterInfo.ShowCurrentBranchOnly = false;
        RefreshFilteredRevisions();
    }

    /// <inheritdoc />
    public void ShowCurrentBranchOnly()
    {
        if (_filterInfo.IsShowCurrentBranchOnlyChecked)
        {
            return;
        }

        _filterInfo.ByBranchFilter = false;
        _filterInfo.ShowCurrentBranchOnly = true;
        RefreshFilteredRevisions();
    }

    public void SetLastRevisionToDisplayHash(string hash)
    {
        _filterInfo.LastRevisionToDisplayHash = hash;
    }

    /// <inheritdoc />
    public void ShowRevisionFilterDialog()
    {
        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        Window? ownerWindow = _ownerWindow;
        IGitModule module = commands.Module;
        using FormRevisionFilter form = new(commands, _filterInfo)
        {
            CanApply = () => IsCurrentDialogOwner(ownerWindow, commands, module),
        };
        if (form.ShowDialog(GetOwner()) == WinFormsShims.DialogResult.OK && IsCurrentDialogOwner(ownerWindow, commands, module))
        {
            RefreshFilteredRevisions();
        }
    }

    private void UpdateContextMenuItems(Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>>? filterRefs = null, Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>>? filterRefsByTracking = null)
    {
        GitRevision? revision = LatestSelectedRevision;
        bool hasCommands = TryGetUICommandsDirect(out IGitUICommands? commands);
        bool isBareRepository = hasCommands && commands!.Module.IsBareRepository();
        bool regularRevision = revision is { IsArtificial: false } && hasCommands && !isBareRepository;

        bool inTheMiddleOfBisect = hasCommands && commands!.Module.InTheMiddleOfBisect();
        SetVisible(markRevisionAsBadToolStripMenuItem, inTheMiddleOfBisect);
        SetVisible(markRevisionAsGoodToolStripMenuItem, inTheMiddleOfBisect);
        SetVisible(bisectSkipRevisionToolStripMenuItem, inTheMiddleOfBisect);
        SetVisible(stopBisectToolStripMenuItem, inTheMiddleOfBisect);
        sepBisect.IsVisible = inTheMiddleOfBisect;
        SetVisible(copyToClipboardToolStripMenuItem, revision is { IsArtificial: false });
        SetVisible(applyStashToolStripMenuItem, regularRevision && (revision!.IsStash || revision.IsAutostash));
        SetVisible(popStashToolStripMenuItem, regularRevision && revision!.IsStash);
        SetVisible(dropStashToolStripMenuItem, regularRevision && revision!.IsStash);
        sepStash.IsVisible = applyStashToolStripMenuItem.IsVisible
            || popStashToolStripMenuItem.IsVisible
            || dropStashToolStripMenuItem.IsVisible;

        checkoutBranchToolStripMenuItem.Items.Clear();
        tsmiPushBranch.Items.Clear();
        mergeBranchToolStripMenuItem.Items.Clear();
        renameBranchToolStripMenuItem.Items.Clear();
        deleteBranchToolStripMenuItem.Items.Clear();
        deleteTagToolStripMenuItem.Items.Clear();
        tsmiSelectInLeftPanel.Items.Clear();
        tsmiSelectInLeftPanel.Tag = null;
        _rebaseOnTopOf = null;
        _isCurrentRefMenuOwner = null;

        if (revision is { IsArtificial: false } && hasCommands)
        {
            PopulateRefMenus(revision!, commands!, filterRefs ?? (refs => refs), filterRefsByTracking ?? filterRefs ?? (refs => refs));
        }

        SetVisible(checkoutBranchToolStripMenuItem, regularRevision && checkoutBranchToolStripMenuItem.Items.Count > 0);
        SetVisible(tsmiPushBranch, regularRevision && tsmiPushBranch.Items.Count > 0);
        SetVisible(mergeBranchToolStripMenuItem, regularRevision && mergeBranchToolStripMenuItem.Items.Count > 0);
        SetVisible(rebaseOnToolStripMenuItem, regularRevision);
        SetVisible(resetCurrentBranchToHereToolStripMenuItem, regularRevision);
        SetVisible(tsmiSelectInLeftPanel, hasCommands && SelectInLeftPanel is not null && tsmiSelectInLeftPanel.Tag is string);
        SetVisible(resetChangesToolStripMenuItem, revision is { IsArtificial: true } && hasCommands && !isBareRepository);
        SetVisible(commitToolStripMenuItem, revision is { IsArtificial: true } && hasCommands && !isBareRepository);
        SetVisible(createNewBranchToolStripMenuItem, regularRevision);
        SetVisible(resetAnotherBranchToHereToolStripMenuItem, regularRevision);
        SetVisible(renameBranchToolStripMenuItem, renameBranchToolStripMenuItem.Items.Count > 0);
        bool isHeadOfCurrentBranch = revision is { IsArtificial: false } && hasCommands
            && revision!.Refs.Any(gitRef =>
                gitRef.CompleteName == GitRefName.RefsHeadsPrefix + commands!.Module.GetSelectedBranch());
        deleteBranchToolStripMenuItem.IsVisible = (!isBareRepository && deleteBranchToolStripMenuItem.Items.Count > 0) || isHeadOfCurrentBranch;
        deleteBranchToolStripMenuItem.IsEnabled = deleteBranchToolStripMenuItem.Items.Count > 0 && !isBareRepository;
        SetVisible(createTagToolStripMenuItem, revision is { IsArtificial: false } && hasCommands);
        SetVisible(deleteTagToolStripMenuItem, deleteTagToolStripMenuItem.Items.Count > 0);
        SetVisible(checkoutRevisionToolStripMenuItem, regularRevision);
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        SetVisible(
            revertCommitToolStripMenuItem,
            hasCommands
            && !isBareRepository
            && selectedRevisions.Count > 0
            && selectedRevisions.All(selectedRevision => !selectedRevision.IsArtificial));
        SetVisible(
            cherryPickCommitToolStripMenuItem,
            hasCommands
            && !isBareRepository
            && selectedRevisions.Count > 0
            && selectedRevisions.All(selectedRevision => !selectedRevision.IsArtificial));
        SetVisible(
            archiveRevisionToolStripMenuItem,
            hasCommands
            && selectedRevisions.Count is >= 1 and <= 2
            && selectedRevisions.All(selectedRevision => !selectedRevision.IsArtificial));
        SetVisible(openBuildReportToolStripMenuItem, !string.IsNullOrWhiteSpace(revision?.BuildStatus?.Url));
        SetVisible(openPullRequestPageStripMenuItem, !string.IsNullOrWhiteSpace(revision?.BuildStatus?.PullRequestUrl));
        SetVisible(manipulateCommitToolStripMenuItem, regularRevision);
        fixupCommitToolStripMenuItem.IsEnabled = regularRevision;
        editCommitWithFixupToolStripMenuItem.IsEnabled = regularRevision;
        squashCommitToolStripMenuItem.IsEnabled = regularRevision;
        amendCommitToolStripMenuItem.IsEnabled = regularRevision && commands!.Module.GitVersion.SupportAmendCommits;
        editCommitToolStripMenuItem.IsEnabled = regularRevision;
        rewordCommitToolStripMenuItem.IsEnabled = regularRevision;
        SetVisible(compareToolStripMenuItem, revision is not null);
        (ObjectId first, GitRevision? selected) = GetFirstAndSelected();
        openCommitsWithDiffToolMenuItem.IsEnabled = !first.IsZero && selected is not null;
        compareToBranchToolStripMenuItem.IsEnabled = selected is not null;
        compareWithCurrentBranchToolStripMenuItem.IsEnabled = selected is not null
            && hasCommands
            && !string.IsNullOrWhiteSpace(commands!.Module.GetSelectedBranch());
        selectAsBaseToolStripMenuItem.IsEnabled = selected is not null;
        compareToBaseToolStripMenuItem.IsEnabled = selected is not null && _baseCommitToCompare is not null;
        compareToWorkingDirectoryMenuItem.IsEnabled = selected is not null && selected.ObjectId != ObjectId.WorkTreeId;
        compareSelectedCommitsMenuItem.IsEnabled = !first.IsZero && selected is not null;
        tsmiOtherActions.IsVisible = false;

        sepCopy.IsVisible = copyToClipboardToolStripMenuItem.IsVisible;
        sepBranch.IsVisible = checkoutBranchToolStripMenuItem.IsVisible
            || tsmiPushBranch.IsVisible
            || mergeBranchToolStripMenuItem.IsVisible
            || rebaseOnToolStripMenuItem.IsVisible
            || resetCurrentBranchToHereToolStripMenuItem.IsVisible;
        sepBranchModification.IsVisible = createNewBranchToolStripMenuItem.IsVisible
            || renameBranchToolStripMenuItem.IsVisible
            || deleteBranchToolStripMenuItem.IsVisible;
        sepCommit.IsVisible = revertCommitToolStripMenuItem.IsVisible
            || cherryPickCommitToolStripMenuItem.IsVisible
            || archiveRevisionToolStripMenuItem.IsVisible
            || manipulateCommitToolStripMenuItem.IsVisible;
        sepCompare.IsVisible = compareToolStripMenuItem.IsVisible;
        sepNavigate.IsVisible = revision is not null;

        navigateToolStripMenuItem.IsVisible = revision is not null;
        viewToolStripMenuItem.IsVisible = hasCommands;
        MenuCommands.TriggerMenuChanged();
        if (hasCommands)
        {
            mainContextMenu.AddUserScripts(
                runScriptToolStripMenuItem,
                ExecuteCommand,
                script => script.AddToRevisionGridContextMenu,
                commands!);
        }
        else
        {
            mainContextMenu.RemoveUserScripts(runScriptToolStripMenuItem);
        }

        void SetVisible(MenuItem item, bool visible)
        {
            item.IsVisible = visible;
            item.IsEnabled = visible;
        }
    }

    private void PopulateRefMenus(GitRevision revision, IGitUICommands commands, Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefs, Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefsByTracking)
    {
        // A native menu item can dispatch its Click after Browse changes repositories.
        Window? ownerWindow = _ownerWindow;
        IGitModule module = commands.Module;
        _isCurrentRefMenuOwner = IsCurrentRefMenuOwner;
        GitRefListsForRevision refLists = new(revision);
        string currentBranchRef = GitRefName.RefsHeadsPrefix + module.GetSelectedBranch();
        IGitRef[] allBranches = [.. filterRefs(refLists.AllBranches)];
        IGitRef[] selectableRefs = [.. filterRefs(refLists.AllTags).Concat(allBranches)];
        tsmiSelectInLeftPanel.Tag = selectableRefs.FirstOrDefault()?.Name;
        if (selectableRefs.Length > 1)
        {
            foreach (IGitRef gitRef in selectableRefs)
            {
                AddBranchMenuItem(
                    tsmiSelectInLeftPanel,
                    gitRef,
                    (_, _) =>
                    {
                        mainContextMenu.Close();
                        if (IsCurrentRefMenuOwner())
                        {
                            SelectInLeftPanel?.Invoke(gitRef.Name);
                        }
                    });
            }
        }

        bool firstRemoteBranchForCheckout = false;
        foreach (IGitRef branch in allBranches)
        {
            if (branch.CompleteName != currentBranchRef)
            {
                if (!branch.IsRemote)
                {
                    firstRemoteBranchForCheckout = true;
                }
                else if (firstRemoteBranchForCheckout)
                {
                    checkoutBranchToolStripMenuItem.Items.Add(new ToolStripSeparator());
                    firstRemoteBranchForCheckout = false;
                }

                AddBranchMenuItem(
                    checkoutBranchToolStripMenuItem,
                    branch,
                    (_, _) =>
                    {
                        if (branch.IsRemote)
                        {
                            commands.StartCheckoutRemoteBranch(GetOwner(), branch.Name);
                        }
                        else
                        {
                            commands.StartCheckoutBranch(GetOwner(), branch.Name);
                        }
                    });
            }

            // skip remote branches - they can not be deleted this way
            if (!branch.IsRemote)
            {
                AddBranchMenuItem(
                    tsmiPushBranch,
                    branch,
                    (_, _) => commands.StartPushDialog(
                        GetOwner(),
                        pushOnShow: false,
                        forceWithLease: false,
                        out _,
                        branch.Name));
                AddBranchMenuItem(
                    renameBranchToolStripMenuItem,
                    branch,
                    (_, _) => commands.StartRenameDialog(GetOwner(), branch.Name));
                if (branch.CompleteName != currentBranchRef)
                {
                    AddBranchMenuItem(
                        deleteBranchToolStripMenuItem,
                        branch,
                        (_, _) => commands.StartDeleteBranchDialog(GetOwner(), branch.Name));
                }
            }
        }

        bool firstRemoteBranchForDelete = true;
        foreach (IGitRef branch in allBranches)
        {
            if (branch.IsRemote)
            {
                if (firstRemoteBranchForDelete)
                {
                    firstRemoteBranchForDelete = false;
                    if (deleteBranchToolStripMenuItem.Items.Count > 0)
                    {
                        deleteBranchToolStripMenuItem.Items.Add(new ToolStripSeparator());
                    }
                }

                AddBranchMenuItem(
                    deleteBranchToolStripMenuItem,
                    branch,
                    (_, _) => commands.StartDeleteRemoteBranchDialog(GetOwner(), branch.Name));
            }
        }

        foreach (IGitRef tag in filterRefs(refLists.AllTags))
        {
            AddBranchMenuItem(
                deleteTagToolStripMenuItem,
                tag,
                (_, _) => commands.StartDeleteTagDialog(GetOwner(), tag.Name));
        }

        bool currentBranchPointsToRevision = allBranches.Any(branch => branch.CompleteName == currentBranchRef);

        // For now there is no action that could be done on currentBranch
        IEnumerable<IGitRef> mergeRefs = filterRefs(refLists.AllTags).Concat(filterRefsByTracking(refLists.BranchesWithNoIdenticalRemotes))
            .Where(gitRef => gitRef.CompleteName != currentBranchRef);
        foreach (IGitRef gitRef in mergeRefs)
        {
            string mergeTarget = GetRefUnambiguousName(gitRef);
            AddBranchMenuItem(
                mergeBranchToolStripMenuItem,
                gitRef,
                (_, _) => commands.StartMergeBranchDialog(GetOwner(), mergeTarget));
            _rebaseOnTopOf ??= mergeTarget;
        }

        // if there is no branch to merge, then let user to merge selected commit into current branch
        if (mergeBranchToolStripMenuItem.Items.Count == 0 && !currentBranchPointsToRevision)
        {
            MenuItem mergeCommit = new() { Header = revision.Guid };
            AttachRefClick(mergeCommit, (_, _) => commands.StartMergeBranchDialog(GetOwner(), revision.Guid));
            mergeBranchToolStripMenuItem.Items.Add(mergeCommit);
            _rebaseOnTopOf = revision.Guid;
        }

        // if there is no branch to rebase on, then allow user to rebase on selected commit
        else if (_rebaseOnTopOf is null && !currentBranchPointsToRevision)
        {
            _rebaseOnTopOf = revision.Guid;
        }

        return;

        MenuItem AddBranchMenuItem(MenuItem menu, IGitRef gitRef, EventHandler<RoutedEventArgs> action)
        {
            MenuItem menuItem = new()
            {
                Header = gitRef.Name.Replace("_", "__", StringComparison.Ordinal),
                Icon = new Image
                {
                    Width = 16,
                    Height = 16,
                    Source = gitRef.IsRemote ? Properties.Images.BranchRemote : Properties.Images.BranchLocal,
                },
            };
            AttachRefClick(menuItem, action);
            menu.Items.Add(menuItem);
            return menuItem;
        }

        void AttachRefClick(MenuItem menuItem, EventHandler<RoutedEventArgs> action)
        {
            menuItem.Click += (sender, e) =>
            {
                // Native menu children do not bubble a second command through their parent.
                e.Handled = true;
                if (IsCurrentRefMenuOwner())
                {
                    action(sender, e);
                }
            };
        }

        bool IsCurrentRefMenuOwner() => IsCurrentDialogOwner(ownerWindow, commands, module);
    }

    // Avalonia controls have one logical parent; detach both collections before regrouping.
    private void ContextMenuOpening(object sender, CancelEventArgs e)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        // If a ref label was right-clicked, show a focused context menu for that ref
        //   If Shift is pressed or AppSettings.AlwaysShowAdvOpt, show the full context menu directly but filter the dropdowns to the clicked ref
        //   If Control is pressed, override Shift and AlwaysShowAdvOpt, e.g. for debug purposes
        bool focused = _rightClickedHitInfo is not null
            && (_contextMenuModifiers.HasFlag(KeyModifiers.Control)
                || !(_contextMenuModifiers.HasFlag(KeyModifiers.Shift) || AppSettings.AlwaysShowAdvOpt));
        IGitRef? clickedRef = _rightClickedHitInfo?.GitRef is NestledVirtualRef nestedRef
            ? nestedRef.TargetRef
            : _rightClickedHitInfo?.GitRef;
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefs = clickedRef is null
            ? refs => refs
            : refs => refs.Where(r => r == clickedRef);
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefsByTracking = clickedRef is null
            ? refs => refs
            : refs => refs.Where(r => r == clickedRef || r.IsTrackingRemote(clickedRef));
        copyToClipboardToolStripMenuItem.SetFilterRefsFunc(filterRefs);

        mainContextMenu.RemoveUserScripts(runScriptToolStripMenuItem);
        tsmiOtherActions.Items.Clear();
        mainContextMenu.Items.Clear();
        foreach ((Control item, bool advanced) in _contextMenuItems)
        {
            (focused && advanced ? tsmiOtherActions.Items : mainContextMenu.Items).Add(item);
        }

        UpdateContextMenuItems(filterRefs, filterRefsByTracking);
        tsmiOtherActions.IsVisible = focused;
        mainContextMenu.InvalidateMeasure();
    }

    private string GetRefUnambiguousName(IGitRef gitRef)
        => _ambiguousRefs?.Value.Contains(gitRef.Name) == true
            ? gitRef.CompleteName
            : gitRef.Name;

    private void RebaseOnToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        rebaseToolStripMenuItem.IsEnabled
            = rebaseInteractivelyToolStripMenuItem.IsEnabled
            = _rebaseOnTopOf is not null && selectedRevisions.Count == 1;
        rebaseWithAdvOptionsToolStripMenuItem.IsEnabled = _rebaseOnTopOf is not null
            && (selectedRevisions.Count == 1
                || (selectedRevisions.Count == 2 && selectedRevisions.All(r => !r.IsArtificial)));
    }

    private void ToolStripItemClickRebaseBranch(object sender, EventArgs e)
    {
        StartRebase(interactive: false);
    }

    private void StartRebase(bool interactive)
    {
        if (_rebaseOnTopOf is not { } rebaseTarget
            || _isCurrentRefMenuOwner is not { } isCurrent
            || !isCurrent())
        {
            return;
        }

        if (!MessageBoxes.ConfirmSuppressible(GetOwner(), _areYouSureRebase.Text, _rebaseConfirmTitle.Text, AppSettings.DontConfirmRebase, heading: interactive ? _rebaseBranchInteractive.Text : _rebaseBranch.Text)
            || !isCurrent())
        {
            return;
        }

        if (interactive)
        {
            UICommands.StartInteractiveRebase(GetOwner(), rebaseTarget);
        }
        else
        {
            UICommands.StartRebase(GetOwner(), rebaseTarget);
        }
    }

    private void OnRebaseInteractivelyClicked(object sender, EventArgs e)
    {
        StartRebase(interactive: true);
    }

    private void SelectCurrentRevision()
    {
        if (_headId is ObjectId headId)
        {
            SetSelectedRevision(headId);
        }
    }

    private bool GoToParent(bool firstParent, bool useHistory)
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return false;
        }

        if (useHistory && _parentChildNavigationHistory.HasPreviousParent)
        {
            _parentChildNavigationHistory.NavigateToPreviousParent(revision.ObjectId);
            return true;
        }

        GitRevision actualRevision = GetActualRevision(revision);
        IReadOnlyList<ObjectId>? parentIds = actualRevision.ParentIds;
        ObjectId parentId = firstParent
            ? parentIds?.FirstOrDefault() ?? default
            : parentIds?.LastOrDefault() ?? default;
        if (parentId.IsZero)
        {
            return false;
        }

        _parentChildNavigationHistory.NavigateToParent(revision.ObjectId, parentId);
        return true;
    }

    private bool GoToChild()
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return false;
        }

        if (_parentChildNavigationHistory.HasPreviousChild)
        {
            _parentChildNavigationHistory.NavigateToPreviousChild(revision.ObjectId);
            return true;
        }

        GitRevision? child = _revisions.FirstOrDefault(
            candidate => candidate.ParentIds?.Contains(revision.ObjectId) == true);
        if (child is null)
        {
            return false;
        }

        _parentChildNavigationHistory.NavigateToChild(revision.ObjectId, child.ObjectId);
        return true;
    }

    private void OnRebaseWithAdvOptionsClicked(object sender, EventArgs e)
    {
        if (_rebaseOnTopOf is { } rebaseTarget && _isCurrentRefMenuOwner?.Invoke() == true)
        {
            IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();

            // Rebase onto: define the lower boundary of commits range that will be rebased
            string from = selectedRevisions.Count == 2
                ? selectedRevisions[1].ObjectId.ToShortString()
                : string.Empty;
            UICommands.StartRebaseDialogWithAdvOptions(GetOwner(), rebaseTarget, from);
        }
    }

    private void CheckoutRevisionToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartCheckoutRevisionDialog(GetOwner(), revision.Guid);
        }
    }

    private void ArchiveRevisionToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        if (selectedRevisions.Count is (< 1 or > 2))
        {
            MessageBoxes.SelectOnlyOneOrTwoRevisions(GetOwner());
            return;
        }

        GitRevision mainRevision = selectedRevisions[0];
        GitRevision? diffRevision = selectedRevisions.Count == 2 ? selectedRevisions[1] : null;
        UICommands.StartArchiveDialog(GetOwner(), mainRevision, diffRevision);
    }

    internal void ToggleShowAuthorDate()
    {
        AppSettings.ShowAuthorDate.Value = !AppSettings.ShowAuthorDate;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleShowRemoteBranches()
    {
        AppSettings.ShowRemoteBranches.Value = !AppSettings.ShowRemoteBranches;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleShowArtificialCommits()
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = !AppSettings.RevisionGraphShowArtificialCommits;
        ReloadCurrentView();
    }

    internal void ToggleAuthorDateSort()
    {
        AppSettings.RevisionSortOrder.Value = AppSettings.RevisionSortOrder != RevisionSortOrder.AuthorDate
            ? RevisionSortOrder.AuthorDate
            : RevisionSortOrder.GitDefault;
        ReloadCurrentView();
    }

    internal void ToggleTopoOrder()
    {
        AppSettings.RevisionSortOrder.Value = AppSettings.RevisionSortOrder != RevisionSortOrder.Topology
            ? RevisionSortOrder.Topology
            : RevisionSortOrder.GitDefault;
        ReloadCurrentView();
    }

    /// <inheritdoc />
    public void ToggleShowReflogReferences()
    {
        _filterInfo.ShowReflogReferences = !_filterInfo.ShowReflogReferences;
        RefreshFilteredRevisions();
    }

    internal void ToggleShowStashes()
    {
        AppSettings.ShowStashes.Value = !AppSettings.ShowStashes;
        ReloadCurrentView();
    }

    internal void ToggleShowSuperprojectTags()
    {
        AppSettings.ShowSuperprojectTags.Value = !AppSettings.ShowSuperprojectTags;
        ReloadCurrentView();
    }

    internal void ShowSuperprojectBranches_ToolStripMenuItemClick()
    {
        AppSettings.ShowSuperprojectBranches.Value = !AppSettings.ShowSuperprojectBranches;
        ReloadCurrentView();
    }

    internal void ShowSuperprojectRemoteBranches_ToolStripMenuItemClick()
    {
        AppSettings.ShowSuperprojectRemoteBranches.Value = !AppSettings.ShowSuperprojectRemoteBranches;
        ReloadCurrentView();
    }

    private void RevertCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions(SortDirection.Ascending);
        foreach (GitRevision revision in revisions)
        {
            UICommands.StartRevertCommitDialog(GetOwner(), revision);
        }
    }

    private void CherryPickCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions(SortDirection.Descending);
        UICommands.StartCherryPickDialog(GetOwner(), revisions);
    }

    private void ApplyStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StashApply(GetOwner(), revision.ObjectId.ToString());
            ReloadCurrentView();
        }
    }

    private void PopStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        GitRevision? revision = LatestSelectedRevision;
        string? stashName = revision?.ReflogSelector;
        if (revision is not null && !string.IsNullOrEmpty(stashName))
        {
            if (StashSelection.IsCurrent(Module, stashName, revision.ObjectId))
            {
                UICommands.StashPop(GetOwner(), stashName);
            }

            ReloadCurrentView();
        }
    }

    private void DropStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        GitRevision? revision = LatestSelectedRevision;
        string? stashName = revision?.ReflogSelector;
        if (revision is null || string.IsNullOrEmpty(stashName) || !TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        Window? ownerWindow = _ownerWindow;
        IGitModule module = commands.Module;
        if (!AppSettings.DontConfirmStashDrop)
        {
            TaskDialogPage page = new()
            {
                Text = TranslatedStrings.AreYouSure,
                Caption = TranslatedStrings.StashDropConfirmTitle,
                Heading = TranslatedStrings.CannotBeUndone,
                Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
                Icon = TaskDialogIcon.Information,
                Verification = new TaskDialogVerificationCheckBox { Text = TranslatedStrings.DontShowAgain },
                SizeToContent = true,
            };
            TaskDialogButton result = TaskDialog.ShowDialog(GetOwner(), page);
            if (page.Verification.Checked)
            {
                AppSettings.DontConfirmStashDrop.Value = true;
            }

            if (result != TaskDialogButton.Yes)
            {
                return;
            }
        }

        if (!IsCurrentDialogOwner(ownerWindow, commands, module))
        {
            return;
        }

        if (StashSelection.IsCurrent(module, stashName, revision.ObjectId))
        {
            commands.StashDrop(GetOwner(), stashName);
        }

        if (IsCurrentDialogOwner(ownerWindow, commands, module))
        {
            ReloadCurrentView();
        }
    }

    private void FixupCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartFixupCommitDialog(GetOwner(), revision);
        }
    }

    private void EditCommitWithFixupToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is not { } revision || GetActualRevision(revision)?.FirstParentId is not { IsZero: false } parentRevision)
        {
            return;
        }

        using FormCommit form = new(UICommands, CommitKind.Fixup, revision);
        form.CommitCreated += OnFixupCommitCreated;
        form.ShowDialog(GetOwner());

        return;

        void OnFixupCommitCreated(object? sender, EventArgs e)
        {
            form.CommitCreated -= OnFixupCommitCreated;

            string rebaseCmd = Commands.Rebase(new Commands.RebaseOptions()
            {
                BranchName = parentRevision.ToString(),
                Interactive = true,
                AutoSquash = true,
                AutoStash = true,
                SupportRebaseMerges = Module.GitVersion.SupportRebaseMerges
            });

            using FormProcess formProcess = new(UICommands, arguments: rebaseCmd, Module.WorkingDir, input: null, useDialogSettings: true);

            formProcess.ShowDialog(form);
            PerformRefreshRevisions();
            ArtificialChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SquashCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartSquashCommitDialog(GetOwner(), revision);
        }
    }

    private void AmendCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is GitRevision revision)
        {
            UICommands.StartAmendCommitDialog(GetOwner(), revision);
        }
    }

    private void SelectInLeftPanel_Click(object? sender, EventArgs e)
    {
        Func<bool>? isCurrent = _isCurrentRefMenuOwner;
        string? gitRef = sender != tsmiSelectInLeftPanel && sender is MenuItem item
            ? item.Header?.ToString()
            : tsmiSelectInLeftPanel.Tag as string;
        mainContextMenu.Close();
        if (!string.IsNullOrEmpty(gitRef) && isCurrent?.Invoke() == true)
        {
            SelectInLeftPanel?.Invoke(gitRef);
        }
    }

    internal void ToggleShowRelativeDate()
    {
        AppSettings.RelativeDate.Value = !AppSettings.RelativeDate;
        ApplySettingsAndRefreshRows();
    }

    /// <summary>
    /// Gets the counter for artificial changes.
    /// </summary>
    /// <param name="objectId">The commit for which to get the count.</param>
    /// <returns>The count object if the commit is official and count is enabled.</returns>
    public ArtificialCommitChangeCount? GetChangeCount(ObjectId objectId)
        => objectId == ObjectId.WorkTreeId
            ? _workTreeChangeCount
            : objectId == ObjectId.IndexId
                ? _indexChangeCount
                : null;

    /// <summary>
    ///  Updates the Working directory and Commit index counters from one parsed status.
    /// </summary>
    public void UpdateArtificialCommitCount(IReadOnlyList<GitItemStatus>? status)
    {
        // Note that the count is updated also if AppSettings.ShowGitStatusForArtificialCommits is not set
        UpdateChangeCount(ObjectId.WorkTreeId, StagedStatus.WorkTree);
        UpdateChangeCount(ObjectId.IndexId, StagedStatus.Index);
        RefreshRealizedRows();

        void UpdateChangeCount(ObjectId objectId, StagedStatus staged)
        {
            ArtificialCommitChangeCount changeCount = GetChangeCount(objectId)
                ?? throw new InvalidOperationException($"Unexpected artificial revision id {objectId}.");
            changeCount.Update(status?.Where(item => item.Staged == staged).ToList());
        }
    }

    internal void ToggleDrawNonRelativesGray()
    {
        AppSettings.RevisionGraphDrawNonRelativesGray.Value = !AppSettings.RevisionGraphDrawNonRelativesGray;
        ApplySettingsAndRefreshRows();
    }

    private void MarkRevisionAsBadToolStripMenuItemClick(object sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Bad);
    }

    private void MarkRevisionAsGoodToolStripMenuItemClick(object sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Good);
    }

    private void BisectSkipRevisionToolStripMenuItemClick(object sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Skip);
    }

    private void ContinueBisect(GitBisectOption bisectOption)
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return;
        }

        ArgumentString command = Commands.ContinueBisect(bisectOption, revision.ObjectId);
        FormProcess.ShowDialog(GetOwner(), UICommands, arguments: command, Module.WorkingDir, input: null, useDialogSettings: false);
        ReloadCurrentView();
    }

    private void StopBisectToolStripMenuItemClick(object sender, EventArgs e)
    {
        FormProcess.ShowDialog(GetOwner(), UICommands, arguments: Commands.StopBisect(), Module.WorkingDir, input: null, useDialogSettings: true);
        ReloadCurrentView();
    }

    internal void ToggleShowGitNotes()
    {
        AppSettings.ShowGitNotes.Value = !AppSettings.ShowGitNotes;
        UpdateViewMenuChecks();
        ReloadCurrentView();
    }

    internal void ToggleShowSessionRefs()
    {
        AppSettings.ShowSessionRefs.Value = !AppSettings.ShowSessionRefs;
        ReloadCurrentView();
    }

    internal void ToggleShowGitNotesColumn()
    {
        AppSettings.ShowGitNotesColumn.Value = !AppSettings.ShowGitNotesColumn;
        ReloadCurrentView();
    }

    internal void ToggleHideMergeCommits()
    {
        AppSettings.HideMergeCommits.Value = !AppSettings.HideMergeCommits;
        PerformRefreshRevisions();
    }

    internal void ToggleShowCommitBodyInRevisionGrid()
    {
        AppSettings.ShowCommitBodyInRevisionGrid.Value = !AppSettings.ShowCommitBodyInRevisionGrid;
        ReloadCurrentView();
    }

    /// <inheritdoc />
    public void ToggleShowOnlyFirstParent()
    {
        _filterInfo.ShowOnlyFirstParent = !_filterInfo.ShowOnlyFirstParent;
        RefreshFilteredRevisions();
    }

    public void ToggleFullHistory()
    {
        AppSettings.FullHistoryInFileHistory.Value = !AppSettings.FullHistoryInFileHistory;
        PerformRefreshRevisions();
    }

    private void ApplySettingsAndRefreshRows()
    {
        ApplyColumnSettings();
        RefreshRealizedRows();
        UpdateViewMenuChecks();
    }

    private void ReloadCurrentView()
    {
        if (TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            ReloadRevisions(
                commands.Module,
                _lastRevisionFilter,
                SelectedRevision?.ObjectId ?? default,
                _lastPathFilter);
        }
    }

    public void ToggleSimplifyMerges()
    {
        AppSettings.SimplifyMergesInFileHistory.Value = !AppSettings.SimplifyMergesInFileHistory;
        PerformRefreshRevisions();
    }

    internal void ToggleBetweenArtificialAndHeadCommits()
    {
        ObjectId idToGoTo = GetIdToSelect();
        GoToRef(idToGoTo.IsZero ? null : idToGoTo.ToString(), showNoRevisionMsg: false);
        ToggledBetweenArtificialAndHeadCommits?.Invoke(this, EventArgs.Empty);
        return;

        ObjectId GetIdToSelect()
        {
            // Try up to 3 possibilities in the circle: WorkTree -> Index -> Head -> (WorkTree).
            ObjectId idToSelect = LatestSelectedRevision?.ObjectId ?? default;
            for (int i = 0; i < 3; ++i)
            {
                idToSelect = GetNextIdToSelect(idToSelect);
                if (idToSelect.IsZero)
                {
                    continue;
                }

                // WorkTree and Index are skipped if and only if we do retrieve the ChangeCount info (only for artificial) and HasChanges returns false.
                if (AppSettings.ShowGitStatusForArtificialCommits && (GetChangeCount(idToSelect)?.HasChanges is false))
                {
                    continue;
                }

                if (idToSelect == CurrentCheckout && AppSettings.RevisionGraphShowArtificialCommits
                    && !_revisions.Any(revision => revision.ObjectId == idToSelect))
                {
                    // HEAD is not in revision grid (filtered)
                    return ObjectId.WorkTreeId;
                }

                return idToSelect;
            }

            return CurrentCheckout;

            ObjectId GetNextIdToSelect(ObjectId id)
                => id == ObjectId.WorkTreeId ? ObjectId.IndexId
                 : id == ObjectId.IndexId ? CurrentCheckout
                 : ObjectId.WorkTreeId;
        }
    }

    private void RefreshSelection()
    {
        // Rebuilding cells during PointerPressed detaches the ref label before PointerReleased
        // can request its context menu. Selection and focus only need a repaint.
        foreach (RevisionRowControl row in _gridView.GetVisualDescendants().OfType<RevisionRowControl>())
        {
            row.RefreshAuthor();
            row.UpdateColorClasses();
            foreach (Visual visual in row.GetSelfAndVisualDescendants())
            {
                visual.InvalidateVisual();
            }
        }
    }

    internal void ToggleRevisionGraphColumn()
    {
        AppSettings.ShowRevisionGridGraphColumn.Value = !AppSettings.ShowRevisionGridGraphColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleAuthorAvatarColumn()
    {
        AppSettings.ShowAuthorAvatarColumn.Value = !AppSettings.ShowAuthorAvatarColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleAuthorNameColumn()
    {
        AppSettings.ShowAuthorNameColumn.Value = !AppSettings.ShowAuthorNameColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleDateColumn()
    {
        AppSettings.ShowDateColumn.Value = !AppSettings.ShowDateColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleObjectIdColumn()
    {
        AppSettings.ShowObjectIdColumn.Value = !AppSettings.ShowObjectIdColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleBuildStatusIconColumn()
    {
        ////Module.EffectiveSettings.BuildServer.ShowBuildIconInGrid.Value = !Module.EffectiveSettings.BuildServer.ShowBuildIconInGrid.Value;
        AppSettings.ShowBuildStatusIconColumn.Value = !AppSettings.ShowBuildStatusIconColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleBuildStatusTextColumn()
    {
        ////Module.EffectiveSettings.BuildServer.ShowBuildSummaryInGrid.Value = !Module.EffectiveSettings.BuildServer.ShowBuildSummaryInGrid.Value;
        AppSettings.ShowBuildStatusTextColumn.Value = !AppSettings.ShowBuildStatusTextColumn;
        ApplySettingsAndRefreshRows();
    }

    internal void ToggleShowTags()
    {
        AppSettings.ShowTags.Value = !AppSettings.ShowTags;
        ApplySettingsAndRefreshRows();
    }

    internal bool ExecuteCommand(Command cmd)
    {
        return ExecuteCommand((int)cmd);
    }

    private void HighlightSelectedBranch()
    {
        if (SelectedRevision is not GitRevision revision)
        {
            return;
        }

        HighlightBranch(revision.ObjectId);
    }

    private static void PerformFirstDropdownItemClick(object? sender, RoutedEventArgs e)
    {
        // Child Click bubbles through the parent in Avalonia; forwarding it would execute twice.
        if (ReferenceEquals(sender, e.Source)
            && sender is ToolStripMenuItem { Items.Count: 1 } item
            && item.Items[0] is MenuItem firstItem)
        {
            firstItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
    }

    private void GoToFirstParent()
        => GoToParent(firstParent: true, useHistory: false);

    private void GoToLastParent()
        => GoToParent(firstParent: false, useHistory: false);

    private void goToParentToolStripMenuItem_Click()
        => GoToParent(firstParent: true, useHistory: true);

    private void SelectNextForkPointAsDiffBase()
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions();
        if (revisions.Count == 0)
        {
            return;
        }

        GitRevision revision = revisions[^1];
        while (revision.IsArtificial && GetRevision(revision.FirstParentId) is GitRevision parent)
        {
            revision = parent;
        }

        while (GetRevision(revision.FirstParentId) is GitRevision previous
               && !revision.Refs.Any(gitRef => gitRef.IsHead || gitRef.IsRemote)
               && GetRevisionChildren(revision.ObjectId).Count == 1)
        {
            revision = previous;
        }

        SetSelectedRevision(revision.ObjectId, toggleSelection: false, updateNavigationHistory: false);
        foreach (GitRevision selectedRevision in revisions.Take(Math.Max(1, revisions.Count - 1)))
        {
            SetSelectedRevision(selectedRevision.ObjectId, toggleSelection: true, updateNavigationHistory: false);
        }
    }

    private void GoToMergeBase()
    {
        List<ObjectId> revisions = [.. GetSelectedRevisions().Select(revision => revision.ObjectId).Where(id => !id.IsArtificial)];
        bool hasArtificial = GetSelectedRevisions().Any(revision => revision.IsArtificial);

        // Artificial commits are replaced with HEAD
        // If only one revision is selected, compare to HEAD
        // => Fill with HEAD to if less than two normal revisions (it is OK to compare HEAD HEAD)
        ObjectId headId = Module.RevParse("HEAD");
        if (headId.IsZero || (revisions.Count == 0 && !hasArtificial))
        {
            return;
        }

        GitArgumentBuilder args = new("merge-base")
        {
            { revisions.Count > 2 || (revisions.Count == 2 && hasArtificial), "--octopus" },
            { revisions.Count < 1, headId.ToString() },
            { revisions.Count < 2, headId.ToString() },
            revisions
        };

        ExecutionResult result = Module.GitExecutable.Execute(args, throwOnErrorExit: false);

        // Not related histories: https://git-scm.com/docs/git-merge-base#Documentation/git-merge-base.txt---is-ancestor
        const int NoCommonAncestorsExitCode = 1;
        if (result.ExitCode == NoCommonAncestorsExitCode)
        {
            MessageBoxes.ShowError(this, _noMergeBaseCommit.Text);
            return;
        }

        result.ThrowIfErrorExit();
        string mergeBaseCommitId = result.StandardOutput.TrimEnd();
        if (string.IsNullOrWhiteSpace(mergeBaseCommitId))
        {
            MessageBoxes.ShowError(this, _noMergeBaseCommit.Text);
            return;
        }

        ObjectId commitId = ObjectId.Parse(mergeBaseCommitId);
        if (!SetSelectedRevision(commitId))
        {
            MessageBoxes.RevisionFilteredInGrid(this, commitId);
        }
    }

    private void goToChildToolStripMenuItem_Click()
        => GoToChild();

    public void GoToRef(string? refName, bool showNoRevisionMsg, bool toggleSelection = false)
    {
        if (string.IsNullOrEmpty(refName))
        {
            return;
        }

        if (DetachedHeadParser.TryParse(refName, out string? sha1))
        {
            refName = sha1;
        }

        ObjectId commitId = Module.RevParse(refName);
        if (!commitId.IsZero)
        {
            if (!SetSelectedRevision(commitId, toggleSelection) && showNoRevisionMsg)
            {
                MessageBoxes.RevisionFilteredInGrid(this, commitId);
            }
        }
        else if (showNoRevisionMsg)
        {
            MessageBoxes.ShowError(this, _noRevisionFoundError.Text);
        }
    }

    private void UpdateViewMenuChecks()
    {
        foreach (MenuCommand menuCommand in MenuCommands.NavigateMenuCommands.Concat(MenuCommands.ViewMenuCommands))
        {
            menuCommand.SetCheckForRegisteredMenuItems();
        }
    }

    private void GoToRelatedRef(IGitRef gitRef, Action<string>? handleGone = null, bool toggleSelection = false)
    {
        if (gitRef is NestledVirtualRef nestledRef)
        {
            if (nestledRef.TrackingBranchIsGone)
            {
                handleGone?.Invoke(nestledRef.MergeWith);
            }
            else
            {
                GoToRef(nestledRef.CompleteName, showNoRevisionMsg: true, toggleSelection);
            }
        }
        else if (_messageColumnProvider.GetAheadBehindData(gitRef.IsRemote, gitRef.CompleteName) is { } aheadBehindData)
        {
            if (aheadBehindData.AheadCount == AheadBehindData.Gone)
            {
                handleGone?.Invoke(gitRef.Name);
            }
            else
            {
                GoToRef(gitRef.IsRemote ? aheadBehindData.Branch : aheadBehindData.RemoteRef, showNoRevisionMsg: true, toggleSelection);
            }
        }
        else
        {
            GoToRef(gitRef.ObjectId.ToString(), showNoRevisionMsg: true, toggleSelection);
        }
    }

    internal bool TryGoToRelatedRef(IGitRef gitRef)
    {
        // If a tracking/tracked ref label was clicked in the message column, go to the tracking/tracked branch.
        ObjectId? selectedId = GetSelectedRevisionOrDefault()?.ObjectId;
        GoToRelatedRef(gitRef);
        return GetSelectedRevisionOrDefault()?.ObjectId != selectedId;
    }

    internal void SetFilterShortcutKeys(FilterToolBar filterBar)
        => filterBar.SetShortcutKeys((item, command) =>
            item.InputGesture = KeysMapper.ToKeyGesture(
                Hotkeys.FirstOrDefault(hotkey => hotkey.CommandCode == (int)command)?.KeyData));

    internal void SetShortcutKeys()
    {
        RefreshMenuShortcutKeys(Hotkeys);
        SetShortcutString(fixupCommitToolStripMenuItem, Command.CreateFixupCommit);
        SetShortcutString(squashCommitToolStripMenuItem, Command.CreateSquashCommit);
        SetShortcutString(amendCommitToolStripMenuItem, Command.CreateAmendCommit);
        SetShortcutString(selectAsBaseToolStripMenuItem, Command.SelectAsBaseToCompare);
        SetShortcutString(openCommitsWithDiffToolMenuItem, Command.OpenCommitsWithDifftool);
        SetShortcutString(compareToBaseToolStripMenuItem, Command.CompareToBase);
        SetShortcutString(compareToWorkingDirectoryMenuItem, Command.CompareToWorkingDirectory);
        SetShortcutString(compareSelectedCommitsMenuItem, Command.CompareSelectedCommits);
        SetShortcutString(commitToolStripMenuItem, FormBrowse.Command.Commit);
        SetShortcutString(rebaseWithAdvOptionsToolStripMenuItem, FormBrowse.Command.Rebase);
    }

    private void SetShortcutString(ToolStripMenuItem item, Command command)
        => item.InputGesture = KeysMapper.ToKeyGesture(
            Hotkeys.FirstOrDefault(hotkey => hotkey.CommandCode == (int)command)?.KeyData);

    private void SetShortcutString(ToolStripMenuItem item, FormBrowse.Command command)
    {
        IReadOnlyList<HotkeyCommand> hotkeys = GetHotkeys(FormBrowse.HotkeySettingsName);
        item.InputGesture = KeysMapper.ToKeyGesture(hotkeys.GetShortcutKey(command));
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(item, hotkeys.GetShortcutDisplay(command));
    }

    private void ShowFormDiff(ObjectId baseCommitSha, ObjectId headCommitSha, string baseCommitDisplayStr, string headCommitDisplayStr)
    {
        FormDiff diffForm = new(UICommands, baseCommitSha, headCommitSha, baseCommitDisplayStr, headCommitDisplayStr)
        {
            ShowInTaskbar = true
        };

        diffForm.Show();
    }

    private void CompareToBranchToolStripMenuItem_Click(object sender, EventArgs e)
    {
        GitRevision? headCommit = SelectedRevision;
        if (headCommit is null)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        Window? ownerWindow = _ownerWindow;
        using FormCompareToBranch form = new(commands, headCommit.ObjectId);
        if (form.ShowDialog(GetOwner()) == WinFormsShims.DialogResult.OK
            && IsCurrentDialogOwner(ownerWindow, commands, module))
        {
            Validates.NotNull(form.BranchName);
            ObjectId baseCommit = form.BranchCommit;
            if (baseCommit.IsZero)
            {
                MessageBoxes.ShowError(this, _noRevisionFoundError.Text);
                return;
            }

            ShowFormDiff(baseCommit, headCommit.ObjectId, form.BranchName, headCommit.Subject);
        }
    }

    private void CompareWithCurrentBranchToolStripMenuItem_Click(object sender, EventArgs e)
    {
        string currentBranch = Module.GetSelectedBranch();
        if (string.IsNullOrWhiteSpace(currentBranch) || CurrentCheckout.IsZero)
        {
            MessageBoxes.Show(this, "No branch is currently selected", TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        GitRevision? baseCommit = SelectedRevision;
        if (baseCommit is null)
        {
            return;
        }

        ShowFormDiff(baseCommit.ObjectId, CurrentCheckout, baseCommit.Subject, currentBranch);
    }

    private void selectAsBaseToolStripMenuItem_Click(object sender, EventArgs e)
    {
        _baseCommitToCompare = SelectedRevision;
        compareToBaseToolStripMenuItem.IsEnabled = _baseCommitToCompare is not null;
    }

    private void compareToBaseToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (_baseCommitToCompare is null)
        {
            MessageBoxes.Show(this, _baseForCompareNotSelectedError.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        GitRevision? headCommit = SelectedRevision;
        if (headCommit is null)
        {
            return;
        }

        ShowFormDiff(_baseCommitToCompare.ObjectId, headCommit.ObjectId, _baseCommitToCompare.Subject, headCommit.Subject);
    }

    private void compareToWorkingDirectoryMenuItem_Click(object sender, EventArgs e)
    {
        GitRevision? baseCommit = SelectedRevision;
        if (baseCommit is null)
        {
            return;
        }

        if (baseCommit.ObjectId == ObjectId.WorkTreeId)
        {
            MessageBoxes.Show(this, "Cannot diff working directory to itself", TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        ShowFormDiff(baseCommit.ObjectId, ObjectId.WorkTreeId, baseCommit.Subject, "Working directory");
    }

    private void compareSelectedCommitsMenuItem_Click(object sender, EventArgs e)
    {
        (ObjectId firstId, GitRevision? selected) = GetFirstAndSelected();

        if (selected is not null && !firstId.IsZero)
        {
            string firstSubject = GetRevision(firstId)?.Subject ?? "";
            ShowFormDiff(firstId, selected.ObjectId, firstSubject, selected.Subject);
        }
        else
        {
            MessageBoxes.Show(this, "You must have two commits selected to compare", TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        }
    }

    private void diffSelectedCommitsMenuItem_Click(object? sender, EventArgs e)
    {
        MenuItem? item = sender as MenuItem;
        if (item is not null)
        {
            // "main menu" clicked, cancel dropdown manually, invoke default difftool
            item.IsSubMenuOpen = false;
        }

        string? toolName = item?.Tag as string;
        DiffSelectedCommitsWithDifftool(toolName);
    }

    public void DiffSelectedCommitsWithDifftool(string? customTool = null)
    {
        (ObjectId first, GitRevision? selected) = GetFirstAndSelected();
        if (selected is not null)
        {
            Module.OpenWithDifftoolDirDiff(first.IsZero ? null : first.ToString(), selected.ObjectId.ToString(), customTool: customTool);
        }
    }

    private void getHelpOnHowToUseTheseFeaturesToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(
            GitUI.UserManual.UserManual.UrlFor("modify_history", "using-autosquash-rebase-feature"));
    }

    private void openBuildReportToolStripMenuItem_Click(object sender, EventArgs e)
    {
        OpenBuildReport(SelectedRevision);
    }

    private bool RenameSingleRef()
    {
        if (SelectedRevision is not GitRevision revision)
        {
            return false;
        }

        IReadOnlyList<IGitRef> refs = new GitRefListsForRevision(revision).GetRenameableLocalBranches();
        if (refs.Count != 1)
        {
            return false;
        }

        UICommands.StartRenameDialog(GetOwner(), refs[0].Name);
        return true;
    }

    private static void OpenBuildReport(GitRevision? revision)
        => OsShellUtil.OpenUrlInDefaultBrowser(revision?.BuildStatus?.Url);

    private void openPullRequestPageStripMenuItem_Click(object sender, EventArgs e)
    {
        string? url = SelectedRevision?.BuildStatus?.PullRequestUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            OsShellUtil.OpenUrlInDefaultBrowser(url);
        }
    }

    private void editCommitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LaunchRebase("e");
    }

    /// <summary>
    ///  Adds a batch to the shared graph model on the reader thread (like the WinForms grid
    ///  does), so rows are already shaped when the UI displays them.
    /// </summary>
    private void AddToGraph(IReadOnlyList<GitRevision> batch, CancellationToken cancellationToken)
    {
        lock (_revisionLoadLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (GitRevision revision in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Look up any refs associated with this revision
                if (_refsByObjectId is not null)
                {
                    revision.Refs = [.. _refsByObjectId[revision.ObjectId]];
                }

                _revisionGraph.Add(revision);
            }

            // Mark the current checkout and its ancestry as relative once its node has arrived;
            // without this every lane renders in the non-relative gray.
            if (!_headHighlighted && _headId is ObjectId headId && _revisionGraph.TryGetNode(headId, out _))
            {
                _revisionGraphColumnProvider.HighlightBranch(headId);
                _headHighlighted = true;
            }

            int lastRowIndex = _revisionGraph.Count - 1;
            _revisionGraph.CacheTo(lastRowIndex, lastRowIndex, cancellationToken);
        }
    }

    private void AppendRevisions(IReadOnlyList<GitRevision> batch, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        _revisions.AddRange(batch);

        // Avalonia observes the range notification, so append in place to preserve selection
        // and the virtualized list's scroll anchor while the reader streams new rows.
        SetPage(_gridView);
        FocusRevisionGridWhenShown();
        SelectPendingRevision();
    }

    private void OnLoadingCompleted(CancellationToken cancellationToken, ObjectId fallbackSelectionId = default, IReadOnlyList<ObjectId>? fallbackSelectionParents = null)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // Avalonia's observable stream preserves arrival order, while the original grid exposes
        // RevisionGraph's final scored order after artificial revisions have been inserted.
        GitRevision[] orderedRevisions = Enumerable.Range(0, _revisionGraph.Count)
            .Select(index => _revisionGraph.GetNodeForRow(index)?.GitRevision)
            .OfType<GitRevision>()
            .ToArray();
        if (!_revisions.SequenceEqual(orderedRevisions))
        {
            ApplyFinalRevisionOrder(orderedRevisions);
        }

        if (_revisions.Count == 0 && !_filterInfo.HasFilter)
        {
            // No revisions at all received without any filter
            SetPage(new EmptyRepoControl(_lastModule?.IsBareRepository() == true));
        }
        else
        {
            // There is a context to show something
            SetPage(_gridView);
            FocusRevisionGridWhenShown();

            // The graph rows straightened after the final CacheTo become visible only when the
            // realized row controls render again, so refresh the realized rows once at the end.
            UpdateVisibleGraphColumnWidth();
            RefreshRealizedRows();
        }

        _loadingControlText.IsVisible = false;
        lblLoadingStatus.Text = $"{_revisions.Count} revisions";

        // All revisions are loaded (but maybe not yet the grid)
        // objectIds that were not selected after revisions were loaded
        if (_pendingSelectedObjectIds.Count > 0
            && _pendingSelectedObjectIds[0] == fallbackSelectionId
            && !_revisions.Any(revision => _pendingSelectedObjectIds.Contains(revision.ObjectId))
            && fallbackSelectionParents is not null)
        {
            // Try to select the first of the parents
            foreach (ObjectId parentId in fallbackSelectionParents)
            {
                if (_revisions.Any(revision => revision.ObjectId == parentId))
                {
                    _pendingSelectedObjectIds = [parentId];
                    break;
                }
            }
        }

        SelectPendingRevision(loadingCompleted: true);

        // As fallback, select the first shown real commit or the first row (which exists here).
        if (_gridView.SelectedItem is null && _revisions.Count > 0)
        {
            _gridView.SelectedItem = _revisions.FirstOrDefault(revision => !revision.IsArtificial) ?? _revisions[0];
        }

        _isRefreshingRevisions = false;
    }

    private void ApplyFinalRevisionOrder(IReadOnlyList<GitRevision> orderedRevisions)
    {
        bool restoreFocus = _gridView.IsKeyboardFocusWithin;
        GitRevision? selectedRevision = _gridView.SelectedItem as GitRevision;
        GitRevision? latestSelectedRevision = LatestSelectedRevision;
        GitRevision[] selectedRevisions = [.. _gridView.SelectedItems?.OfType<GitRevision>() ?? []];
        HashSet<GitRevision> finalRevisions = new(orderedRevisions, ReferenceEqualityComparer.Instance);
        GitRevision? restoredPrimarySelection = selectedRevision is not null && finalRevisions.Contains(selectedRevision)
            ? selectedRevision
            : null;

        // Avalonia resets selection and focus when its items collection is replaced; the WinForms grid retains both.
        // Suppress transient empty selections so retained details and navigation see only the restored state.
        _gridView.SelectionChanged -= OnGridViewSelectionChanged;
        try
        {
            _revisions.Clear();
            _revisions.AddRange(orderedRevisions);
            _latestSelectedRowIndex = latestSelectedRevision is null ? -1 : GetRevisionIndex(latestSelectedRevision);

            if (restoredPrimarySelection is not null)
            {
                _gridView.SelectedItem = restoredPrimarySelection;
            }

            if (_gridView.SelectedItems is { } selectedItems)
            {
                foreach (GitRevision revision in selectedRevisions.Where(finalRevisions.Contains))
                {
                    if (!selectedItems.Contains(revision))
                    {
                        selectedItems.Add(revision);
                    }
                }
            }
        }
        finally
        {
            _gridView.SelectionChanged += OnGridViewSelectionChanged;
        }

        if (!ReferenceEquals(selectedRevision, restoredPrimarySelection)
            || selectedRevisions.Any(revision => !finalRevisions.Contains(revision)))
        {
            OnGridViewSelectionChanged(_gridView, EventArgs.Empty);
        }

        if (restoredPrimarySelection is not null)
        {
            NativeListBoxRowScroll.ScrollIntoView(_gridView, restoredPrimarySelection);
        }

        _focusGridWhenShown |= restoreFocus;
    }

    private void SelectPendingRevision(bool loadingCompleted = false)
    {
        if (_pendingSelectedObjectIds.Count == 0)
        {
            return;
        }

        GitRevision[] revisions = [.. _pendingSelectedObjectIds
            .Select(objectId => _revisions.FirstOrDefault(revision => revision.ObjectId == objectId))
            .OfType<GitRevision>()];
        if (!loadingCompleted && revisions.Length < _pendingSelectedObjectIds.Count)
        {
            return;
        }

        _pendingSelectedObjectIds = [];
        if (revisions.Length == 0)
        {
            return;
        }

        // RevisionDataGridView waits for every requested row and selects all matches together.
        // ListBox selection changes are synchronous, so publish the completed state once.
        _gridView.SelectionChanged -= OnGridViewSelectionChanged;
        try
        {
            _gridView.SelectedItems?.Clear();
            _gridView.SelectedItem = revisions[0];
            if (MultiSelect && _gridView.SelectedItems is { } selectedItems)
            {
                foreach (GitRevision revision in revisions.Skip(1).Distinct())
                {
                    if (!selectedItems.Contains(revision))
                    {
                        selectedItems.Add(revision);
                    }
                }
            }
        }
        finally
        {
            _gridView.SelectionChanged += OnGridViewSelectionChanged;
        }

        NativeListBoxRowScroll.ScrollIntoView(_gridView, revisions[0]);
        OnGridViewSelectionChanged(_gridView, EventArgs.Empty);
    }

    private void OnRevisionReaderError(Exception exception, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            CancelRefreshRevisions();
            _loadingControlText.IsVisible = false;
            lblLoadingStatus.Text = $"Failed to load revisions: {exception.Message}";
            SetPage(new ErrorControl());

            // Rethrow the exception on the UI thread
            ExceptionDispatchInfo.Throw(exception);
        }
    }

    private void rewordCommitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LaunchRebase("r");
    }

    private void LaunchRebase(string command)
    {
        if (LatestSelectedRevision is not GitRevision revision)
        {
            return;
        }

        ArgumentString rebaseCmd = Commands.Rebase(new Commands.RebaseOptions()
        {
            BranchName = GetActualRevision(revision).FirstParentId is { IsZero: false } fid ? fid.ToString() : null,
            Interactive = true,
            AutoStash = true,
            SupportRebaseMerges = Module.GitVersion.SupportRebaseMerges
        });

        using FormProcess formProcess = new(UICommands, arguments: rebaseCmd, Module.WorkingDir, input: null, useDialogSettings: true);

        // Cross-platform constraint: macOS sed does not accept the original GNU in-place/address syntax.
        GitProcessEnvironment.ConfigureSequenceEditor(formProcess.ProcessEnvVariables, Module.WorkingDir, command);

        formProcess.ShowDialog(GetOwner());
        ReloadCurrentView();
        ArtificialChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FocusRevisionGridWhenShown()
    {
        if (_focusGridWhenShown && CanFocusRevisionGridWhenShown?.Invoke() != false)
        {
            FocusRevisionGrid();
        }
    }

    private void UpdateVisibleGraphColumnWidth()
    {
        RevisionRowControl[] realizedRows =
        [
            .. _gridView.GetVisualDescendants().OfType<RevisionRowControl>(),
        ];
        ScrollContentPresenter? viewport = _gridView.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();

        // Virtualization realizes extra rows beyond the viewport. Like DataGridView.VisibleRowRange,
        // only intersecting rows (including partially visible endpoints) choose the graph width.
        RevisionRowControl[] visibleRows = viewport is { Bounds.Height: > 0 }
            ? [.. realizedRows.Where(row => row.TranslatePoint(default, viewport) is Avalonia.Point origin
                && origin.Y < viewport.Bounds.Height && origin.Y + row.Bounds.Height > 0)]
            : realizedRows;
        _revisionGraphColumnProvider.UpdateVisibleRange(
            visibleRows.Select(row => row.DataContext).OfType<GitRevision>());
        GridLength graphColumnGridLength = _revisionGraphColumnProvider.Column.Width;
        if (realizedRows.All(row => row.ColumnDefinitions[_revisionGraphColumnProvider.Index].Width == graphColumnGridLength))
        {
            return;
        }

        // UpdateVisibleRange already publishes the model width; recycled rows still retain
        // their old Grid allocation until it is applied, otherwise additional lanes are clipped.
        foreach (RevisionRowControl row in realizedRows)
        {
            row.ApplyColumnLayout();
        }
    }

    internal bool DrawGraphCell(
        DrawingContext context,
        GitRevision revision,
        RevisionGraphDrawStyle drawStyle,
        double rowHeight,
        Avalonia.Point renderOrigin,
        IReadOnlySet<ObjectId>? hoverHighlightedIds = null)
    {
        if (_headId is not ObjectId headId
            || !_revisionGraph.TryGetRowIndex(revision.ObjectId, out int rowIndex))
        {
            return false;
        }

        try
        {
            GraphRenderer.DrawItem(
                _revisionGraph.Config,
                context,
                rowIndex,
                Math.Max(1, (int)Math.Round(rowHeight)),
                _revisionGraph.GetSegmentsForRow,
                drawStyle,
                headId,
                hoverHighlightedIds,
                WinFormsTextMeasurer.GetRenderScaling(this),
                renderOrigin);
            return true;
        }
        catch (Exception exception)
        {
            // The reader can advance the row cache while layout is painting realized rows.
            // Keep the source painter's diagnostic instead of silently losing every graph node.
            System.Diagnostics.Trace.WriteLine(exception);
            return false;
        }
    }

    #region Drag/drop patch files on revision grid

    private void OnGridViewDragDrop(object? sender, DragEventArgs e)
    {
        string[] fileNames = GetDroppedFileNames(e.DataTransfer);
        if (fileNames.Length == 0 || !TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        Window? ownerWindow = _ownerWindow;
        IGitModule module = commands.Module;
        this.FindAncestorOfType<Window>()?.ForceActivate();

        if (fileNames.Length > 10)
        {
            // Some users need to be protected against themselves!
            MessageBoxes.Show(this, _droppingFilesBlocked.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        foreach (string fileName in fileNames)
        {
            if (!IsCurrentDialogOwner(ownerWindow, commands, module))
            {
                break;
            }

            if (fileName.EndsWith(".patch", StringComparison.InvariantCultureIgnoreCase))
            {
                // Start apply patch dialog for each dropped patch file...
                commands.StartApplyPatchDialog(GetOwner(), fileName);
            }
        }
    }

    private static void OnGridViewDragEnter(object? sender, DragEventArgs e)
    {
        if (CanDropPatchFiles(GetDroppedFileNames(e.DataTransfer)))
        {
            // Allow drop (copy, not move) patch files
            e.DragEffects = DragDropEffects.Copy;
            return;
        }

        // When a non-patch file is dragged, do not allow it
        e.DragEffects = DragDropEffects.None;
    }

    #endregion

    protected override bool ExecuteCommand(int cmd)
    {
        switch ((Command)cmd)
        {
            case Command.ToggleRevisionGraph: ToggleRevisionGraphColumn(); break;
            case Command.RevisionFilter: ShowRevisionFilterDialog(); break;
            case Command.ResetRevisionFilter: ResetAllFiltersAndRefresh(); break;
            case Command.ResetRevisionPathFilter: SetAndApplyPathFilter(string.Empty); break;
            case Command.ToggleAuthorDateCommitDate: ToggleShowAuthorDate(); break;
            case Command.ToggleShowRelativeDate: ToggleShowRelativeDate(); break;
            case Command.ToggleDrawNonRelativesGray: ToggleDrawNonRelativesGray(); break;
            case Command.ToggleShowGitNotes: ToggleShowGitNotes(); break;
            case Command.ToggleShowGitNotesColumn: ToggleShowGitNotesColumn(); break;
            case Command.ToggleHideMergeCommits: ToggleHideMergeCommits(); break;
            case Command.ToggleShowTags: ToggleShowTags(); break;
            case Command.ShowAllBranches: ShowAllBranches(); break;
            case Command.ShowCurrentBranchOnly: ShowCurrentBranchOnly(); break;
            case Command.ShowFilteredBranches: ShowFilteredBranches(); break;
            case Command.ShowReflogReferences: ToggleShowReflogReferences(); break;
            case Command.ShowRemoteBranches: ToggleShowRemoteBranches(); break;
            case Command.ShowFirstParent: ToggleShowOnlyFirstParent(); break;
            case Command.SelectCurrentRevision: SelectCurrentRevision(); break;
            case Command.GoToParent:
                return GoToParent(firstParent: true, useHistory: true);
            case Command.GoToFirstParent:
                return GoToParent(firstParent: true, useHistory: false);
            case Command.GoToLastParent: return GoToParent(firstParent: false, useHistory: false);
            case Command.GoToChild: return GoToChild();
            case Command.GoToCommit: MenuCommands.GotoCommitExecute(); break;
            case Command.GoToMergeBase: GoToMergeBase(); break;
            case Command.SelectNextForkPointAsDiffBase: SelectNextForkPointAsDiffBase(); break;
            case Command.NextQuickSearch: _quickSearchProvider.NextResult(down: true); break;
            case Command.PrevQuickSearch: _quickSearchProvider.NextResult(down: false); break;
            case Command.NavigateBackward:
            case Command.NavigateBackward_AlternativeHotkey: NavigateBackward(); break;
            case Command.NavigateForward:
            case Command.NavigateForward_AlternativeHotkey: NavigateForward(); break;
            case Command.ToggleBetweenArtificialAndHeadCommits: ToggleBetweenArtificialAndHeadCommits(); break;
            case Command.ToggleHighlightSelectedBranch: HighlightSelectedBranch(); break;
            case Command.SelectAsBaseToCompare: selectAsBaseToolStripMenuItem_Click(this, EventArgs.Empty); break;
            case Command.CompareToBase: compareToBaseToolStripMenuItem_Click(this, EventArgs.Empty); break;
            case Command.CreateFixupCommit: FixupCommitToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.CreateSquashCommit: SquashCommitToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.CreateAmendCommit: AmendCommitToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.OpenCommitsWithDifftool: DiffSelectedCommitsWithDifftool(); break;
            case Command.CompareToWorkingDirectory: compareToWorkingDirectoryMenuItem_Click(this, EventArgs.Empty); break;
            case Command.CompareToCurrentBranch: CompareWithCurrentBranchToolStripMenuItem_Click(this, EventArgs.Empty); break;
            case Command.CompareToBranch: CompareToBranchToolStripMenuItem_Click(this, EventArgs.Empty); break;
            case Command.CompareSelectedCommits: compareSelectedCommitsMenuItem_Click(this, EventArgs.Empty); break;
            case Command.DeleteRef: DeleteRef(); break;
            case Command.RenameRef: RenameRef(); break;
            default: return base.ExecuteCommand(cmd);
        }

        return true;
    }

    internal static double GetRowHeight(TemplatedControl control)
    {
        // RevisionDataGridView uses AppSettings.Font, not a bold ref/author cell's font.
        // Its Graphics.MeasureString result depends on the configured family and style.
        WinFormsShims.Font font = AppSettings.Font;
        double renderScale = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1;
        Avalonia.Size measured = WinFormsGraphicsTextMeasurer.MeasureSize("By", new FontFamily(font.Name),
            font.Italic ? FontStyle.Italic : FontStyle.Normal,
            font.Bold ? FontWeight.Bold : FontWeight.Normal,
            AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size),
            renderScale);
        return CalculateRowHeight(measured.Height, renderScale);
    }

    internal static double CalculateRowHeight(double measuredTextHeightDip, double renderScale)
    {
        if (!double.IsFinite(measuredTextHeightDip) || measuredTextHeightDip <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(measuredTextHeightDip));
        }

        if (!double.IsFinite(renderScale) || renderScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(renderScale));
        }

        // Keep the original physical-pixel truncation plus DpiUtil.Scale(9). Font metrics
        // come from the actual measurement boundary, never a universal em-padding guess.
        int measuredTextHeightPx = (int)(measuredTextHeightDip * renderScale);
        int spacingPx = (int)Math.Round(RowSpacing * renderScale);
        return (measuredTextHeightPx + spacingPx) / renderScale;
    }

    IReadOnlyList<GitRevision> IRevisionGridInfo.GetSelectedRevisions()
        => GetSelectedRevisions();

    ObjectId IRevisionGridInfo.CurrentCheckout => CurrentCheckout;

    string IRevisionGridInfo.GetCurrentBranch() => CurrentBranch.Value;

    bool ICheckRefs.Contains(ObjectId objectId)
        => _revisions.Any(revision => revision.ObjectId == objectId);

    private void LaunchBuildServerInfoFetchOperation(CancellationToken cancellationToken)
    {
        if (!ShowBuildServerInfo)
        {
            return;
        }

        _taskManager.FileAndForget(() => _buildServerWatcher.LaunchBuildServerInfoFetchOperationAsync().WaitAsync(cancellationToken));
    }

    // parity-scaffolding: exposes deterministic grid state to capture and behavior tests.
    internal TestAccessor GetTestAccessor() => new(this);

    /// <summary>One provider-shaped row recycled by the virtualizing panel.</summary>
    private sealed class RevisionRowControl : Grid
    {
        private readonly List<(ColumnProvider Provider, Control Cell)> _cells = [];
        private readonly RevisionGridControl _owner;
        private ScrollContentPresenter? _viewport;

        public RevisionRowControl(RevisionGridControl owner)
        {
            _owner = owner;
            Classes.Add("revision-row");
            AttachedToVisualTree += (_, _) =>
            {
                _viewport = this.FindAncestorOfType<ScrollContentPresenter>();
                if (_viewport is not null)
                {
                    _viewport.SizeChanged += OnViewportSizeChanged;
                }

                InvalidateMeasure();
                UpdateColorClasses();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                if (_viewport is not null)
                {
                    _viewport.SizeChanged -= OnViewportSizeChanged;
                    _viewport = null;
                }
            };

            foreach (ColumnProvider provider in owner._columnProviders)
            {
                ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = provider.Column.EffectiveWidth,
                    MinWidth = provider.Column.IsVisible
                        ? provider.Column.MinimumWidth
                        : 0,
                });
                Control cell = provider.CreateCell();

                // Avalonia ListBox has no CellMouseLeave event; wire the source handler on each retained cell.
                cell.PointerEntered += owner._gridView_CellMouseEnter;
                cell.PointerMoved += owner.OnGridViewCellMouseMove;
                cell.PointerExited += owner.OnGridViewCellMouseLeave;
                SetColumn(cell, provider.Index);
                Children.Add(cell);
                _cells.Add((provider, cell));
            }

            ApplyColumnLayout();
        }

        protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
        {
            double rowHeight = GetRowHeight(_owner);
            foreach ((ColumnProvider provider, _) in _cells)
            {
                if (provider is AvatarColumnProvider avatarColumnProvider)
                {
                    avatarColumnProvider.ApplyRowHeight(rowHeight);
                    ColumnDefinitions[provider.Index].Width = provider.Column.EffectiveWidth;
                }
            }

            // DataGridView fills only the visible viewport; horizontal overflow starts at
            // fixed column widths plus the fill column's minimum, never its caption width.
            // ScrollViewer measures its horizontal extent with an unbounded constraint.
            double minimumWidth = ColumnDefinitions.Sum(column => column.Width.IsAbsolute
                ? Math.Max(column.Width.Value, column.MinWidth)
                : column.MinWidth);
            double viewportWidth = double.IsFinite(availableSize.Width)
                ? availableSize.Width
                : _viewport?.Bounds.Width ?? 0;
            double rowWidth = Math.Max(minimumWidth, viewportWidth);
            base.MeasureOverride(new Avalonia.Size(rowWidth, availableSize.Height));
            return new Avalonia.Size(rowWidth, rowHeight);
        }

        private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
            {
                InvalidateMeasure();
            }
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);

            if (DataContext is GitRevision revision)
            {
                RefreshCells();
            }

            UpdateColorClasses();
        }

        public void RefreshCells()
        {
            if (DataContext is not GitRevision revision)
            {
                return;
            }

            foreach ((ColumnProvider provider, Control cell) in _cells)
            {
                provider.UpdateCell(cell, revision);
                int rowIndex = _owner._revisions.IndexOf(revision);
                _owner._toolTipProvider.UpdateCell(cell, provider.Index, rowIndex, revision);
            }

            UpdateColorClasses();
        }

        public void RefreshAuthor()
        {
            if (DataContext is GitRevision revision)
            {
                foreach ((ColumnProvider provider, Control cell) in _cells)
                {
                    if (provider is AuthorNameColumnProvider)
                    {
                        provider.UpdateCell(cell, revision);
                    }
                }
            }
        }

        public void ApplyColumnLayout()
        {
            foreach ((ColumnProvider provider, Control cell) in _cells)
            {
                ColumnDefinitions[provider.Index].Width = provider.Column.EffectiveWidth;
                bool isVisible = provider.Column.IsVisible;
                ColumnDefinitions[provider.Index].MinWidth = isVisible ? provider.Column.MinimumWidth : 0;
                cell.IsVisible = isVisible;
            }
        }

        public void UpdateColorClasses()
        {
            if (DataContext is not GitRevision revision)
            {
                Classes.Set("revision-authored", false);
                Classes.Set("revision-alternate", false);
                return;
            }

            bool isAuthored = AppSettings.HighlightAuthoredRevisions
                && !revision.IsArtificial
                && _owner._authorHighlighting.IsHighlighted(revision);
            Classes.Set("revision-authored", isAuthored);

            ListBoxItem? container = this.FindAncestorOfType<ListBoxItem>();
            int rowIndex = container is null ? -1 : _owner._gridView.IndexFromContainer(container);
            bool isAlternate = AppSettings.RevisionGraphDrawAlternateBackColor
                && rowIndex >= 0
                && rowIndex % 2 == 0;
            Classes.Set("revision-alternate", isAlternate);
            bool isSelected = container?.IsSelected == true;
            if (isSelected)
            {
                this[!BackgroundProperty] = new DynamicResourceExtension("GitExtensionsTransparentBrush");
            }
            else
            {
                // Avalonia template styles cannot reach recycled rows, so preserve the original color precedence here.
                string backgroundResourceKey = isAuthored
                    ? "GitExtensionsRevisionAuthoredBrush"
                    : isAlternate
                        ? "GitExtensionsRevisionAlternatingRowBrush"
                        : "GitExtensionsPanelBackgroundBrush";
                this[!BackgroundProperty] = new DynamicResourceExtension(backgroundResourceKey);
            }

            bool isSelectedAndFocused = isSelected
                && (_owner._gridView.IsKeyboardFocusWithin
                    || _owner._gridView.Classes.Contains("context-menu-open"));
            bool isNonRelativeGray = AppSettings.RevisionGraphDrawNonRelativesTextGray
                && rowIndex >= 0
                && !_owner._revisionGraph.IsRowRelative(rowIndex);
            foreach (TextBlock textBlock in this.GetVisualDescendants().OfType<TextBlock>()
                         .Where(textBlock => textBlock.Classes.Contains("revision-subject")
                             || textBlock.Classes.Contains("revision-body")
                             || textBlock.Classes.Contains("revision-author-cell")
                             || textBlock.Classes.Contains("revision-date-cell")
                             || textBlock.Classes.Contains("revision-object-id-cell")
                             || textBlock.Classes.Contains("revision-notes-cell")))
            {
                // The source passes the same CellStyle.ForeColor to subject and metadata
                // painters; inheriting the ListBox foreground misses non-relative rows.
                string resourceKey = !textBlock.Classes.Contains("revision-body")
                    ? isNonRelativeGray
                        ? isSelectedAndFocused
                            ? "GitExtensionsRevisionNonRelativeSelectedSubjectBrush"
                            : "GitExtensionsRevisionNonRelativeSubjectBrush"
                        : isSelectedAndFocused
                            ? "GitExtensionsRevisionSelectedSubjectBrush"
                            : "GitExtensionsKnownColorControlTextBrush"
                    : isNonRelativeGray
                        ? isSelected
                            ? "GitExtensionsRevisionNonRelativeSelectedBodyBrush"
                            : "GitExtensionsRevisionNonRelativeBodyBrush"
                        : isSelected
                            ? "GitExtensionsRevisionSelectedBodyBrush"
                            : "GitExtensionsKnownColorGrayTextBrush";
                textBlock[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(resourceKey);
            }
        }
    }

    internal readonly struct TestAccessor
    {
        private readonly RevisionGridControl _revisionGridControl;

        public TestAccessor(RevisionGridControl revisionGridControl)
        {
            _revisionGridControl = revisionGridControl;
        }

        public int VisibleRevisionCount => _revisionGridControl._gridView.ItemCount;

        public bool IsDataLoadComplete => !_revisionGridControl._isRefreshingRevisions;

        public bool IsRefreshingRevisions
        {
            get => _revisionGridControl._isRefreshingRevisions;
            set => _revisionGridControl._isRefreshingRevisions = value;
        }

        public RevisionGridToolTipProvider ToolTipProvider => _revisionGridControl._toolTipProvider;

        public void ClearSelection()
        {
            _revisionGridControl._gridView.SelectedItems?.Clear();
            _revisionGridControl._latestSelectedRowIndex = -1;
        }
    }

    public void OnRepositoryChanged()
    {
        // The revisions of the previous repository are of no interest any more. Cancel their load explicitly:
        // the refresh for the new repository would otherwise be dropped while this one is still running,
        // leaving the grid of the previous repository displayed indefinitely (#12792).
        CancelRefreshRevisions();

        _buildServerWatcher.OnRepositoryChanged();
    }
}
