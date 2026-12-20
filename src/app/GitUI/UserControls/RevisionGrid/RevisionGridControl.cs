using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.ExceptionServices;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Utils;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitExtUtils.GitUI.Theming;
using GitUI.Avatars;
using GitUI.BuildServerIntegration;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.HelperDialogs;
using GitUI.Properties;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUIPluginInterfaces;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using ResourceManager.Hotkey;
using TaskDialog = System.Windows.Forms.TaskDialog;
using TaskDialogButton = System.Windows.Forms.TaskDialogButton;

namespace GitUI;

public enum RevisionGraphDrawStyle
{
    Normal,
    DrawNonRelativesGray,
    HighlightSelected
}

public enum SortDirection
{
    /// <summary>
    /// Sort from smallest to largest. For example, A to Z.
    /// </summary>
    Ascending,

    /// <summary>
    /// Sort from largest to smallest. For example, Z to A.
    /// </summary>
    Descending
}

[DefaultEvent("DoubleClick")]
public sealed partial class RevisionGridControl : GitModuleControl, ICheckRefs, IRevisionGridFilter, IRevisionGridInfo, IRevisionGridUpdate
{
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
    public event EventHandler<FilterChangedEventArgs>? FilterChanged;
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

    /// <summary>
    ///  Occurs whenever a user toggles between the artificial and the HEAD commits
    ///  via the navigation menu item or the shortcut command.
    /// </summary>
    public event EventHandler? ToggledBetweenArtificialAndHeadCommits;

    public static readonly string HotkeySettingsName = "RevisionGrid";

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

    private readonly IReadOnlyList<(ToolStripItem Item, bool Advanced)> _contextMenuItems;
    private readonly FilterInfo _filterInfo = new();
    private readonly NavigationHistory _navigationHistory = new();
    private readonly Control _loadingControlText;
    private readonly Control _loadingControlSpinner;
    private readonly RevisionGridToolTipProvider _toolTipProvider;
    private readonly QuickSearchProvider _quickSearchProvider;
    private readonly ParentChildNavigationHistory _parentChildNavigationHistory;
    private readonly AuthorRevisionHighlighting _authorHighlighting;
    private readonly Lazy<IndexWatcher> _indexWatcher;
    private readonly BuildServerWatcher _buildServerWatcher;
    private readonly System.Windows.Forms.Timer _selectionTimer;
    private readonly RevisionGraphColumnProvider _revisionGraphColumnProvider;
    private readonly MessageColumnProvider _messageColumnProvider;
    private readonly DataGridViewColumn? _maximizedColumn;
    private DataGridViewColumn? _lastVisibleResizableColumn;
    private readonly ArtificialCommitChangeCount _workTreeChangeCount = new();
    private readonly ArtificialCommitChangeCount _indexChangeCount = new();
    private readonly CancellationTokenSequence _customDiffToolsSequence = new();
    private readonly CancellationTokenSequence _refreshRevisionsSequence = new();

    // Cancellation must not race with a background write into the grid owned by the next load.
    private readonly Lock _revisionLoadLock = new();

    /// <summary>
    /// The set of ref names that are ambiguous.
    /// Any refs present in this collection should be displayed using their full name.
    /// </summary>
    private Lazy<IReadOnlyCollection<string>>? _ambiguousRefs;

    private int _suspendRefreshCounter;

    private IDisposable? _revisionSubscription;
    private GitRevision? _baseCommitToCompare;
    private string? _rebaseOnTopOf;
    private BranchDropDowns? _branchDropDowns;
    private bool _isRefreshingRevisions;
    private SuperProjectInfo? _superprojectCurrentCheckout;
    private int _latestSelectedRowIndex;

    // Tracks the ref label that was right-clicked so the context menu can offer ref-specific actions.
    private RefLabelHitInfo? _rightClickedHitInfo;

    /// <summary>
    /// A prefix to use in git log output for parsing file names for individual revisions
    /// </summary>
    private const string _objectIdPrefix = "????";

    // NOTE internal properties aren't serialised by the WinForms designer

    internal ObjectId CurrentCheckout { get; private set; }
    internal Lazy<string> CurrentBranch { get; private set; } = new(() => "");
    internal FilterInfo CurrentFilter => _filterInfo;
    internal bool ShowUncommittedChangesIfPossible { get; set; } = true;
    internal bool ShowBuildServerInfo { get; set; }
    internal bool DoubleClickDoesNotOpenCommitInfo { get; set; }

    /// <summary>
    /// The last selected commit in the grid (with related CommitInfo in Browse).
    /// </summary>
    internal ObjectId SelectedId { private get; set; }

    /// <summary>
    /// The first selected, the first commit in a diff.
    /// </summary>
    internal ObjectId FirstId { private get; set; }

    internal RevisionGridMenuCommands MenuCommands { get; }

    /// <summary>
    /// The (first) seen name for commits, for FileHistory with path filters.
    /// See BuildFilter() for limitations of commits included.
    /// The property is explicitly initialized by FileHistory.
    /// </summary>
    internal Dictionary<ObjectId, string>? FilePathByObjectId { get; set; } = null;

    internal Action<string>? SelectInLeftPanel { get;  set; } = null;

    internal void SetAheadBehindDataProvider(IAheadBehindDataProvider? provider)
        => _messageColumnProvider.SetAheadBehindDataProvider(provider);

    public RevisionGridControl()
        : this(commitDataManager: null)
    {
    }

    public RevisionGridControl(ICommitDataManager? commitDataManager)
    {
        InitializeComponent();
        openPullRequestPageStripMenuItem.AdaptImageLightness();
        InitializeComplete();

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

        _loadingControlText = new Label
        {
            Padding = DpiUtil.Scale(new Padding(7, 5, 7, 5)),
            BorderStyle = BorderStyle.None,
            ForeColor = SystemColors.InfoText,
            BackColor = SystemColors.Info,
            Font = AppSettings.Font,
            Visible = false,
            UseMnemonic = false,
            AutoSize = true,
            Text = _strLoading.Text
        };
        Controls.Add(_loadingControlText);

        _loadingControlSpinner = new WaitSpinner
        {
            BackColor = SystemColors.Window,
            Visible = false,
            Size = DpiUtil.Scale(new Size(50, 50))
        };
        Controls.Add(_loadingControlSpinner);

        // Delay raising the SelectionChanged event for a barely noticeable period to throttle
        // rapid changes, for example by holding the down arrow key in the revision grid.
        // 75ms is longer than the default keyboard repeat rate of 15 keypresses per second.
        _selectionTimer = new System.Windows.Forms.Timer(components!) { Interval = 75 };
        _selectionTimer.Tick += (_, e) =>
        {
            _selectionTimer.Stop();
            SelectionChanged?.Invoke(this, e);
        };

        _toolTipProvider = new RevisionGridToolTipProvider(_gridView);
        _toolTipProvider.ShowRevisionGridTooltips = AppSettings.ShowRevisionGridTooltips;

        _quickSearchProvider = new QuickSearchProvider(_gridView, () => Module.WorkingDir);

        // Parent-child navigation can expect that SetSelectedRevision is always successful since it always uses first-parents
        _parentChildNavigationHistory = new ParentChildNavigationHistory(commitId =>
        {
            if (!SetSelectedRevision(commitId))
            {
                MessageBoxes.RevisionFilteredInGrid(this, commitId);
            }
        });
        _authorHighlighting = new AuthorRevisionHighlighting();
        _indexWatcher = new Lazy<IndexWatcher>(() => new IndexWatcher(UICommandsSource));

        copyToClipboardToolStripMenuItem.SetRevisionFunc(() => GetSelectedRevisions());

        MenuCommands = new RevisionGridMenuCommands(this);
        HotkeysEnabled = true;

        // fill View context menu from MenuCommands
        FillMenuFromMenuCommands(MenuCommands.ViewMenuCommands, viewToolStripMenuItem);

        // fill Navigate context menu from MenuCommands
        FillMenuFromMenuCommands(MenuCommands.NavigateMenuCommands, navigateToolStripMenuItem);

        // Apply checkboxes changes also to FormBrowse main menu
        MenuCommands.TriggerMenuChanged();

        _gridView.ShowCellToolTips = false;
        _gridView.AuthorHighlighting = _authorHighlighting;

        _gridView.KeyPress += (_, e) => _quickSearchProvider.OnKeyPress(e);
        _gridView.MouseDown += OnGridViewMouseDown;
        _gridView.CellMouseDown += OnGridViewCellMouseDown;
        _gridView.CellMouseDoubleClick += OnGridViewDoubleClick;
        _gridView.MouseClick += OnGridViewMouseClick;
        _gridView.CellMouseMove += OnGridViewCellMouseMove;
        _gridView.CellMouseEnter += _gridView_CellMouseEnter;
        _gridView.CellMouseLeave += OnGridViewCellMouseLeave;
        mainContextMenu.Closed += (_, e) => ClearRefHighlight();

        // Allow to drop patch file on revision grid
        _gridView.AllowDrop = true;
        _gridView.DragEnter += OnGridViewDragEnter;
        _gridView.DragDrop += OnGridViewDragDrop;

        _buildServerWatcher = new BuildServerWatcher(revisionGrid: this, _gridView, revisionGridInfo: this, () => Module);

        GitRevisionSummaryBuilder gitRevisionSummaryBuilder = new();
        _revisionGraphColumnProvider = new RevisionGraphColumnProvider(_gridView._revisionGraph, gitRevisionSummaryBuilder);
        _gridView.AddColumn(_revisionGraphColumnProvider);
        _messageColumnProvider = new MessageColumnProvider(this, gitRevisionSummaryBuilder, commitDataManager);
        _gridView.AddColumn(_messageColumnProvider);
        _gridView.AddColumn(new NotesColumnProvider(this, commitDataManager));
        _gridView.AddColumn(new AvatarColumnProvider(_gridView, AvatarService.DefaultProvider, AvatarService.CacheCleaner));
        _gridView.AddColumn(new AuthorNameColumnProvider(this, _authorHighlighting));
        _gridView.AddColumn(new DateColumnProvider(this));
        _gridView.AddColumn(new CommitIdColumnProvider(this));
        _gridView.AddColumn(_buildServerWatcher.ColumnProvider);
        _maximizedColumn = _gridView.Columns.Cast<DataGridViewColumn>()
            .FirstOrDefault(column => column.Resizable == DataGridViewTriState.True && column.AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill);
    }

    internal void CancelBackgroundTasks()
    {
        _customDiffToolsSequence.CancelCurrent();
        CancelRefreshRevisions();
        _gridView.CancelBackgroundTasks();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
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
            //// _selectionTimer handled by this.components
            _branchDropDowns?.Dispose();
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
            //// _loadingControlSync handled by this.Controls
            //// _loadingControlAsync handled by this.Controls
            //// _navigationHistory not disposable

            components?.Dispose();

            if (!Controls.Contains(_gridView))
            {
                // Dispose _gridView explicitly since it won't be disposed automatically
                _gridView.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Reset the controls to the supplied content.
    /// This is used to remove spinners added when loading and to replace the gridview at errors.
    /// </summary>
    /// <param name="content">The content to show.</param>
    private void SetPage(Control content)
    {
        for (int i = Controls.Count - 1; i >= 0; i--)
        {
            Control oldControl = Controls[i];
            if (!oldControl.Equals(content))
            {
                Controls.RemoveAt(i);
            }
        }

        if (Controls.Count == 0)
        {
            Controls.Add(content);
        }
    }

    internal int DrawColumnText(DataGridViewCellPaintingEventArgs e, string text, Font font, Color color, Rectangle bounds, bool useEllipsis = true)
    {
        TextFormatFlags flags =
            TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine;

        if (useEllipsis)
        {
            flags |= TextFormatFlags.EndEllipsis;
        }

        Size size = TextRenderer.MeasureText(e.Graphics!, text, font, bounds.Size, flags);
        TextRenderer.DrawText(e.Graphics!, text, font, bounds, color, flags);

        _toolTipProvider.SetTruncation(e.ColumnIndex, e.RowIndex, truncated: size.Width > bounds.Width);

        return size.Width;
    }

    internal IndexWatcher IndexWatcher => _indexWatcher.Value;

    internal GitRevision? LatestSelectedRevision => IsValidRevisionIndex(_latestSelectedRowIndex) ? GetRevision(_latestSelectedRowIndex) : null;

    internal bool MultiSelect
    {
        get => _gridView.MultiSelect;
        set => _gridView.MultiSelect = value;
    }

    private static void FillMenuFromMenuCommands(IEnumerable<MenuCommand> menuCommands, ToolStripDropDownItem targetItem)
    {
        foreach (MenuCommand menuCommand in menuCommands)
        {
            ToolStripItem item = MenuCommand.CreateToolStripItem(menuCommand);

            if (item is ToolStripMenuItem menuItem)
            {
                menuCommand.RegisterMenuItem(menuItem);
            }

            targetItem.DropDownItems.Add(item);
        }
    }

    // returns " --find-renames=... --find-copies=..." according to app settings
    private static ArgumentString FindRenamesAndCopiesOpts()
    {
        return AppSettings.FollowRenamesInFileHistoryExactOnly
            ? " --find-renames=\"100%\" --find-copies=\"100%\""
            : " --find-renames --find-copies";
    }

    public void ResetAllFilters()
    {
        _filterInfo.ResetAllFilters();
    }

    public void ResetAllFiltersAndRefresh()
    {
        _filterInfo.ResetAllFilters();
        PerformRefreshRevisions();
    }

    public void SetAndApplyPathFilter(string filter)
    {
        _filterInfo.ByPathFilter = !string.IsNullOrWhiteSpace(filter);
        if (_filterInfo.ByPathFilter)
        {
            _filterInfo.PathFilter = filter;
        }

        PerformRefreshRevisions();
    }

    private void InitiateRefAction(IReadOnlyList<IGitRef>? gitRefs, Action<IGitRef> action, FormQuickGitRefSelector.QuickAction actionLabel)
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

        using FormQuickGitRefSelector dlg = new();
        dlg.Init(actionLabel, gitRefs);
        dlg.Location = GetQuickItemSelectorLocation();
        if (dlg.ShowDialog(ParentForm) != DialogResult.OK || dlg.SelectedRef is null)
        {
            return;
        }

        action(dlg.SelectedRef);
    }

    public Point GetQuickItemSelectorLocation()
    {
        Rectangle rect = _gridView.GetCellDisplayRectangle(0, _latestSelectedRowIndex, true);
        return PointToScreen(new Point(rect.Right, rect.Bottom));
    }

    #region Navigation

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

    #endregion

    public ContextMenuStrip MainContextMenu => mainContextMenu;

    public void DisableContextMenu()
    {
        _gridView.ContextMenuStrip = null;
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

    public void SetAndApplyBranchFilter(string filter)
    {
        _filterInfo.SetBranchFilter(filter);
        PerformRefreshRevisions();
    }

    /// <summary>
    ///  Applies a revision filter.
    /// </summary>
    /// <param name="filter">The filter to apply.</param>
    /// <exception cref="InvalidOperationException">Invalid 'diff contains' filter.</exception>
    public void SetAndApplyRevisionFilter(RevisionFilter filter)
    {
        bool changed = _filterInfo.Apply(filter);
        if (!changed)
        {
            return;
        }

        PerformRefreshRevisions();
    }

    public override void Refresh()
    {
        if (IsDisposed)
        {
            return;
        }

        // restore its resizable state
        _lastVisibleResizableColumn?.Resizable = DataGridViewTriState.True;

        _gridView.ApplySettings(); // columns could change their Resizable state, e.g. the BuildStatusColumnProvider

        base.Refresh();

        _toolTipProvider.Clear();

        // suppress the manual resizing of the last visible column because it will be resized when the maximized column is resized
        //// LINQ because the following did not work reliable:
        //// _lastVisibleResizableColumn = _gridView.Columns.GetLastColumn(DataGridViewElementStates.Visible | DataGridViewElementStates.Resizable, DataGridViewElementStates.None);
        _lastVisibleResizableColumn = _gridView.Columns.Cast<DataGridViewColumn>()
            .OrderBy(column => column.Index).Last(column => column.Visible && column.Resizable == DataGridViewTriState.True);
        _lastVisibleResizableColumn?.Resizable = DataGridViewTriState.False;
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        ShowLoading();
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        ReloadHotkeys();
        LoadCustomDifftools();

        FindForm()?.Deactivate += (_, _) => _toolTipProvider.Hide();
    }

    public new void Load()
    {
        if (!DesignMode)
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

        new CustomDiffMergeToolProvider().LoadCustomDiffMergeTools(Module, menus, components, isDiff: true, cancellationToken: _customDiffToolsSequence.Next());
    }

    public void CancelLoadCustomDifftools()
    {
        _customDiffToolsSequence.CancelCurrent();
    }

    /// <summary>
    /// Selects row containing revision matching <paramref name="commitId"/>.
    /// Returns whether the required revision was found and selected.
    /// </summary>
    /// <param name="commitId">Id of the revision to select.</param>
    /// <param name="toggleSelection">Toggle if the selected state for the revision.</param>
    /// <returns><c>true</c> if the required revision was found and selected, otherwise <c>false</c>.</returns>
    public bool SetSelectedRevision(ObjectId commitId, bool toggleSelection = false, bool updateNavigationHistory = true)
    {
        _gridView.ClearToBeSelected();
        if (_gridView.TryGetRevisionIndex(commitId) is not int index || index < 0 || index >= _gridView.RowCount)
        {
            return false;
        }

        if (commitId.IsZero)
        {
            throw new ArgumentException("Value cannot be a zero ObjectId.", nameof(commitId));
        }

        SetSelectedIndex(_gridView, index, toggleSelection);
        if (updateNavigationHistory)
        {
            _navigationHistory.Push(commitId);
        }

        return true;

        static void SetSelectedIndex(RevisionDataGridView gridView, int index, bool toggleSelection = false)
        {
            try
            {
                gridView.Select();

                // Prevent exception when changing of repository because the grid still contains no rows.
                if (index >= gridView.Rows.Count)
                {
                    return;
                }

                bool shallSelect;
                bool wasSelected = gridView.Rows[index].Selected;
                if (toggleSelection)
                {
                    // Toggle the selection, but do not deselect if it is the last one.
                    shallSelect = !wasSelected || gridView.SelectedRows.Count == 1;
                }
                else
                {
                    // Single select this line.
                    shallSelect = true;
                    if (!wasSelected || gridView.SelectedRows.Count > 1)
                    {
                        gridView.ClearSelection();
                        wasSelected = false;
                    }
                }

                if (wasSelected && shallSelect)
                {
                    gridView.EnsureRowVisible(index);
                    return;
                }

                gridView.Rows[index].Selected = shallSelect;

                // Set the first selected row as current.
                // Assigning _gridView.CurrentCell results in a single selection of that row.
                // So do not set row as current but make it visible at least.
                DataGridViewSelectedRowCollection selectedRows = gridView.SelectedRows;
                DataGridViewRow firstSelectedRow = selectedRows[0];
                if (selectedRows.Count == 1)
                {
                    gridView.CurrentCell = firstSelectedRow.Cells[1];
                }

                gridView.EnsureRowVisible(firstSelectedRow.Index);
            }
            catch (ArgumentException)
            {
                // Ignore if selection failed. Datagridview is not threadsafe
            }

            return;
        }
    }

    public GitRevision GetRevision(ObjectId objectId)
    {
        return _gridView.GetRevision(objectId)!;
    }

    private void HighlightBranch(ObjectId id)
    {
        _revisionGraphColumnProvider.RevisionGraphDrawStyle = RevisionGraphDrawStyle.HighlightSelected;
        _revisionGraphColumnProvider.HighlightBranch(id);
        _gridView.Update();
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
    {
        int rowCount = _gridView.RowCount;
        foreach (DataGridViewRow row in _gridView.SelectedRows)
        {
            if (row.Index < rowCount
                && GetRevision(row.Index) is GitRevision revision)
            {
                return revision;
            }
        }

        return null;
    }

    /// <summary>
    /// Get the selected revisions in the grid.
    /// Note that the parents may be rewritten if a filter is applied.
    /// </summary>
    /// <param name="direction">Sort direction if set.</param>
    /// <returns>The selected revisions.</returns>
    public IReadOnlyList<GitRevision> GetSelectedRevisions(SortDirection? direction = null)
    {
        IEnumerable<DataGridViewRow> rows = _gridView
            .SelectedRows
            .Cast<DataGridViewRow>()
            .Where(row => _gridView.RowCount > row.Index);

        if (direction.HasValue)
        {
            int d = direction.Value == SortDirection.Ascending ? 1 : -1;
            rows = rows.OrderBy(row => row.Index, (r1, r2) => d * (r1 - r2));
        }

        return rows
            .Select(row => GetRevision(row.Index))
            .WhereNotNull()
            .ToList();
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
        return _gridView.GetRevisionChildren(objectId);
    }

    private bool IsValidRevisionIndex(int index)
    {
        return index >= 0 && index < _gridView.RowCount;
    }

    private GitRevision? GetRevision(int row)
    {
        return _gridView.GetRevision(row);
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
        if (ParentsAreRewritten && !revision.IsArtificial)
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
                if (FindForm() is GitExtensionsFormBase form)
                {
                    form.ProcessHotkey(keyData);
                }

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
        rebaseWithAdvOptionsToolStripMenuItem.ShortcutKeyDisplayString = GetHotkeys(FormBrowse.HotkeySettingsName).GetShortcutDisplay(FormBrowse.Command.Rebase);
    }

    public void ReloadTranslation()
    {
        Translator.Translate(this, AppSettings.CurrentTranslation);
    }

    /// <summary>
    /// Show spinner (in the synchronous part of loading revisions
    /// and creating the control), or the "Loading..." text when first revision is
    /// handled and the grid is being updated.
    /// Note that these controls are removed by SetPage() when the grid is loaded.
    /// </summary>
    /// <param name="showSpinner">Show the spinner or the text controls.</param>
    private void ShowLoading(bool showSpinner = true)
    {
        _loadingControlSpinner.Visible = showSpinner;
        _loadingControlSpinner.Left = (ClientSize.Width - _loadingControlSpinner.Width) / 2;
        _loadingControlSpinner.Top = (ClientSize.Height - _loadingControlSpinner.Height) / 2;

        _loadingControlText.Visible = !showSpinner;
        _loadingControlText.Left = ClientSize.Width - _loadingControlSpinner.Width - SystemInformation.VerticalScrollBarWidth;

        _loadingControlSpinner.BringToFront();
        _loadingControlText.BringToFront();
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
        ThreadHelper.AssertOnUIThread();

        // Note: unlike CancelBackgroundTasks() this must not cancel _customDiffToolsSequence,
        // that would leave the custom difftool menu unpopulated.
        lock (_revisionLoadLock)
        {
            _refreshRevisionsSequence.CancelCurrent();
            _gridView.MarkAsDataLoadingCancelled();
        }

        // Stop the superseded reader from feeding revisions into the grid.
        _revisionSubscription?.Dispose();
        _revisionSubscription = null;

        _isRefreshingRevisions = false;
    }

    /// <summary>
    ///  Queries git for the new set of revisions and refreshes the grid.
    /// </summary>
    /// <exception cref="Exception"></exception>
    /// <param name="forceRefreshRefs">Refresh may be required as references may be changed.</param>
    public void PerformRefreshRevisions(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs = null!, bool forceRefreshRefs = false)
    {
        ThreadHelper.AssertOnUIThread();

        if (!CanRefresh)
        {
            Trace.WriteLine("Ignoring refresh as RefreshRevisions() is suspended.");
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
        finally
        {
            ResumeRefreshRevisions();
        }
    }

    private void PerformRefreshRevisionsCore(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs, bool forceRefreshRefs)
    {
        IGitModule capturedModule = Module;

        // Reset the "cache" for current branch
        CurrentBranch = new(() => Module.IsValidGitWorkingDir()
                  ? Module.GetSelectedBranch(emptyIfDetached: true)
                  : "");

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

        ILookup<ObjectId, IGitRef>? refsByObjectId = null;
        int dataLoadId = 0;
        bool firstRevisionReceived = false;
        bool headIsHandled = false;
        Dictionary<ObjectId, GitRevision>? stashesById = null;
        Dictionary<ObjectId, GitRevision>? untrackedByStashId = null;
        ILookup<ObjectId, GitRevision>? stashesByParentId = null;

        // getRefs (refreshing from Browse) is Lazy already, but not from RevGrid (updating filters etc)
        Lazy<IReadOnlyList<IGitRef>> getUnfilteredRefs = new(() => (getRefs ?? capturedModule.GetRefs)(RefsFilter.NoFilter));
        _ambiguousRefs = new(() => GitRef.GetAmbiguousRefNames(getUnfilteredRefs.Value));

        // Get the "main" stash commit, including the reflog selector
        Lazy<IReadOnlyCollection<GitRevision>> getStashRevs = new(() =>
            !AppSettings.ShowStashes || Module.IsBareRepository()
            ? []
            : new RevisionReader(capturedModule).GetStashes(cancellationToken));

        try
        {
            _revisionGraphColumnProvider.RevisionGraphDrawStyle
                = AppSettings.RevisionGraphDrawNonRelativesGray ? RevisionGraphDrawStyle.DrawNonRelativesGray : RevisionGraphDrawStyle.Normal;

            // Apply checkboxes changes also to FormBrowse main menu
            MenuCommands.TriggerMenuChanged();

            FilterChanged?.Invoke(this, new FilterChangedEventArgs(_filterInfo));

            _buildServerWatcher.CancelBuildStatusFetchOperation();

            _superprojectCurrentCheckout = null;

            IReadOnlyList<ObjectId>? currentlySelectedObjectIds = _gridView.SelectedObjectIds;
            _gridView.SuspendLayout();
            _gridView.SelectionChanged -= OnGridViewSelectionChanged;
            _gridView.ClearSelection();
            _gridView.Clear();
            _gridView.Enabled = true;
            _gridView.Focus();
            _gridView.SelectionChanged += OnGridViewSelectionChanged;
            dataLoadId = _gridView.MarkAsDataLoading();

            // Add the spinner controls, removed by SetPage()
            Controls.Add(_loadingControlSpinner);
            Controls.Add(_loadingControlText);
            ShowLoading();
            _gridView.ResumeLayout();

            Subject<IReadOnlyList<GitRevision>> observeRevisions = new();
            _revisionSubscription?.Dispose();
            _revisionSubscription = observeRevisions
                .ObserveOn(ThreadPoolScheduler.Instance)
                .Subscribe(OnRevisionRead, OnRevisionReaderError, OnRevisionReadCompleted);

            // Selected is null: Update to trigger reset the tabs etc.
            _selectionTimer.Stop();
            _selectionTimer.Start();

            cancellationToken.ThrowIfCancellationRequested();

            Lazy<IGitRef?> headRef = new(() =>
                !string.IsNullOrEmpty(CurrentBranch.Value)
                ? getUnfilteredRefs.Value.FirstOrDefault(i => i.CompleteName == $"{GitRefName.RefsHeadsPrefix}{CurrentBranch.Value}")
                : null);

            Lazy<ObjectId> currentCheckout = new(() =>
                headRef.Value?.ObjectId ?? capturedModule.GetCurrentCheckout());

            ObjectId previousCheckout = CurrentCheckout;

            bool showStashes = AppSettings.ShowStashes;

            // Evaluate GitRefs and current commit
            ThreadHelper.FileAndForget(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The git commands for the remote colors and the watchers must not delay painting the window.
                // The colors are loaded in parallel to reading the refs, they are required when the first revisions are painted.
                Task<FrozenDictionary<string, Color>> getRemoteColors = Task.Run(capturedModule.GetRemoteColors, cancellationToken);

                ThreadHelper.FileAndForget(() => IndexWatcher.ResetAsync(capturedModule, cancellationToken));

                ObjectId checkout = currentCheckout.Value;
                IReadOnlyList<IGitRef> unfilteredRefs = getUnfilteredRefs.Value;
                IGitRef? selectedHead = headRef.Value;

                // Exclude the 'stash' ref, it is specially handled when stashes are shown
                refsByObjectId = (showStashes
                    ? unfilteredRefs.Where(r => r.CompleteName != GitRefName.RefsStashPrefix)
                    : unfilteredRefs)
                    .Where(gitRef => !gitRef.ObjectId.IsZero)
                    .ToLookup(gitRef => gitRef.ObjectId);
                WithCurrentLoad(() =>
                {
                    // If HEAD changed, select the new checkout instead of the previous selection.
                    CurrentCheckout = checkout;
                    if (checkout != previousCheckout)
                    {
                        currentlySelectedObjectIds = checkout.IsZero
                            ? null
                            : new List<ObjectId> { checkout };
                    }

                    ResetNavigationHistory();
                    UpdateSelectedRef(capturedModule, unfilteredRefs, selectedHead);
                    _gridView.ToBeSelectedObjectIds = GetToBeSelectedRevisions(checkout, currentlySelectedObjectIds)!;
                    _gridView._revisionGraph.OnlyFirstParent = _filterInfo.ShowOnlyFirstParent;
                    _gridView._revisionGraph.HeadId = checkout;
                });

                try
                {
                    FrozenDictionary<string, Color> remoteColors = await getRemoteColors;

                    WithCurrentLoad(() => _gridView.RemoteColors = remoteColors);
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

                SuperProjectInfo? superprojectCheckout = await GetSuperprojectCheckoutAsync(capturedModule, noLocks: true);
                WithCurrentLoad(() => _superprojectCurrentCheckout = superprojectCheckout);
                if (firstRevisionReceived && superprojectCheckout is not null)
                {
                    // Revision may be displayed already, explicit refresh needed
                    await this.SwitchToMainThreadAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    _gridView.Invalidate();
                }
            });

            // Apply settings early, adapt column widths, etc.
            // The settings are stored in the common git directory, which is resolved by a git command.
            ThreadHelper.FileAndForget(async () =>
            {
                _ = capturedModule.GitCommonDirectory;
                await this.SwitchToMainThreadAsync(cancellationToken);
                Refresh();
            });

            if (!showStashes)
            {
                semaphoreUpdateGrid.Release();
            }
            else
            {
                ThreadHelper.FileAndForget(() =>
                {
                    try
                    {
                        // The stashes are listed by a git command, which must not delay painting the window
                        if (getStashRevs.Value.Count == 0)
                        {
                            return;
                        }

                        stashesById = getStashRevs.Value.ToDictionary(r => r.ObjectId);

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

                        stashesByParentId = getStashRevs.Value
                            .Where(r => !r.FirstParentId.IsZero)
                            .ToLookup(r => r.FirstParentId);

                        // "untracked" commits to insert (parent to "stash" commits)
                        Dictionary<ObjectId, ObjectId> untrackedIdByStashId = getStashRevs.Value
                            .Where(stash => stash.ParentIds!.Count >= 3)
                            .Take(AppSettings.MaxStashesWithUntrackedFiles.Value)
                            .ToDictionary(stash => stash.ObjectId, stash => stash.ParentIds![2]);
                        List<ObjectId> untrackedIds = [.. untrackedIdByStashId.Values.Distinct()];
                        Dictionary<ObjectId, GitRevision> untrackedRevs = new RevisionReader(capturedModule)
                            .GetRevisionsFromList(untrackedIds, cancellationToken)
                            .ToDictionary(r => r.ObjectId);
                        untrackedByStashId = untrackedIdByStashId
                            .Select(e => (e.Key, untrackedRevs.TryGetValue(e.Value, out GitRevision? rev) ? rev : null))
                            .Where(e => e.Item2 is not null)
                            .ToDictionary(e => e.Key, e => e.Item2!);

                        // Remove parents not included ("index" and empty "untracked" commits).
                        foreach (GitRevision stash in getStashRevs.Value)
                        {
                            stash.ParentIds = untrackedByStashId!.ContainsKey(stash.ObjectId)
                                ? [stash.FirstParentId, stash.ParentIds![2]]
                                : [stash.FirstParentId];
                        }
                    }
                    catch
                    {
                        stashesById = null;
                        stashesByParentId = null;
                        untrackedByStashId = null;
                        throw;
                    }
                    finally
                    {
                        // Allow add revisions to the grid
                        semaphoreUpdateGrid.Release();
                    }
                });
            }

            // Get info about all Git commits, update the grid
            ThreadHelper.FileAndForget(() =>
            {
                TaskManager.HandleExceptions(() =>
                {
                    RevisionReader reader = new(capturedModule);
                    string pathFilter = BuildPathFilter(_filterInfo.PathFilter);
                    WithCurrentLoad(() => ParentsAreRewritten = _filterInfo.HasRevisionFilter);

                    cancellationToken.ThrowIfCancellationRequested();
                    reader.GetLog(
                        observeRevisions,
                        _filterInfo.GetRevisionFilter(currentCheckout),
                        pathFilter,
                        AppSettings.ShowGitNotesColumn || AppSettings.ShowGitNotes,
                        ResourceManager.TranslatedStrings.Autostash,
                        cancellationToken);
                },
                ex => observeRevisions.OnError(ex));
            });

            // Initiate update left panel
            RevisionsLoading?.Invoke(this, new RevisionLoadEventArgs(this, UICommands, getUnfilteredRefs, getStashRevs, forceRefreshRefs));
        }
        catch
        {
            CancelRefreshRevisions();
            SetPage(new ErrorControl());
            throw;
        }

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
            WithCurrentLoad(() => FilePathByObjectId?.Clear());

            if (string.IsNullOrWhiteSpace(path))
            {
                return "";
            }

            // Manual arguments must be quoted if needed (internal paths are quoted)
            // except for simple arguments without any quotes or spaces
            path = path.Trim();
            bool multpleArgs = false;
            if (!path.Any(c => c == '"') && !path.Any(c => c == '\''))
            {
                if (!path.Any(c => c == ' '))
                {
                    path = path.Quote();
                }
                else
                {
                    multpleArgs = true;
                }
            }
            else if (path.Count(c => c == '"') + path.Count(c => c == '\'') > 2)
            {
                // Basic detection of multiple quoted strings (let the Git command fail for more advanced usage)
                multpleArgs = true;
            }

            if (!AppSettings.FollowRenamesInFileHistory

                // The command line can be very long for folders, just ignore.
                || path.EndsWith('/')
                || path.EndsWith("/\"")

                // --follow only accepts exactly one argument, error for all other
                || multpleArgs)
            {
                return path;
            }

            // git log --follow is not working as expected (see  https://stackoverflow.com/questions/46487476/git-log-follow-graph-skips-commits)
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
                path.QuoteIfNotQuotedAndNE()
            };

            HashSet<string?> setOfFileNames = [];

            foreach (string fileName in ParseFileNames(args, cancellationToken))
            {
                setOfFileNames.Add(fileName);
            }

            // Add path in case of no matches so result is never empty
            // This also occurs if Git detects more than one path argument
            string pathFilter = setOfFileNames.Count == 0
                ? path
                : string.Join("", setOfFileNames.Select(s => @$" ""{s}"""));

            // Windows commands have a max length of 32267 characters,
            // git-log command is normally around 200 characters.
            if (pathFilter.Length > 31000)
            {
                this.InvokeAndForget(()
                    => MessageBoxes.ShowError(
                        this,
                        $"Ignoring too long pathfilter ({pathFilter.Length}). (Are you trying to filter a folder?)",
                        "Cannot follow file renames"));
                return path;
            }

            return pathFilter;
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
                this.InvokeAndForget(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ShowLoading(showSpinner: false);
                }, cancellationToken: cancellationToken);
                semaphoreUpdateGrid.Wait(cancellationToken);
                semaphoreUpdateGrid.Wait(cancellationToken);
                firstRevisionReceived = true;
            }

            const int artificialCommitCount = 2;
            List<GitRevision> revisionsToDisplay = new(capacity: revisions.Count + getStashRevs.Value.Count + artificialCommitCount);

            foreach (GitRevision revision in revisions)
            {
                cancellationToken.ThrowIfCancellationRequested();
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

                                // Remove current stash from list of stashes to display
                                stashesById.Remove(stash.ObjectId);

                                if (untrackedByStashId!.TryGetValue(stash.ObjectId, out GitRevision? untracked))
                                {
                                    revisionsToDisplay.Add(untracked);
                                }
                            }
                        }
                    }
                }

                // Look up any refs associated with this revision
                revision.Refs = refsByObjectId![revision.ObjectId].AsReadOnlyList();

                if (!headIsHandled && (revision.ObjectId.Equals(CurrentCheckout) || CurrentCheckout.IsZero))
                {
                    // Insert artificial worktree/index just before HEAD (CurrentCheckout)
                    // If grid is filtered and HEAD not visible, insert in OnRevisionReadCompleted()
                    headIsHandled = true;
                    AddRevisions(revisionsToDisplay);
                    revisionsToDisplay.Clear();
                    AddArtificialRevisions();
                }

                revisionsToDisplay.Add(revision);
            }

            AddRevisions(revisionsToDisplay);
            return;
        }

        bool ShowArtificialRevisions()
        {
            return ShowUncommittedChangesIfPossible
                && AppSettings.RevisionGraphShowArtificialCommits
                && !Module.IsBareRepository();
        }

        // Add artificial revisions to the graph.
        bool AddArtificialRevisions(IReadOnlyList<ObjectId>? headParents = null)
        {
            if (!ShowArtificialRevisions())
            {
                return false;
            }

            string userName = Module.GetEffectiveSetting(SettingKeyString.UserName);
            string userEmail = Module.GetEffectiveSetting(SettingKeyString.UserEmail);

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
                ParentIds = CurrentCheckout.IsZero ? null : new[] { CurrentCheckout },
                Notes = ""
            };

            if (headParents is null)
            {
                // Add as normal commits at current position
                WithCurrentLoad(() => _gridView.AddRange([workTreeRev, indexRev]));
            }
            else
            {
                // Insert before headParents if they are found, otherwise first.
                WithCurrentLoad(() => _gridView.Insert(workTreeRev, indexRev, headParents));
            }

            return true;
        }

        void OnRevisionReaderError(Exception exception)
        {
            this.InvokeAndForget(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                CancelRefreshRevisions();
                SetPage(new ErrorControl());

                // Rethrow the exception on the UI thread
                ExceptionDispatchInfo.Throw(exception);
            });
        }

        void OnRevisionReadCompleted()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                // This load has been cancelled and superseded, the grid belongs to a newer load now.
                return;
            }

            if (!firstRevisionReceived && !FilterIsApplied())
            {
                ThreadHelper.FileAndForget(async () =>
                {
                    // No revisions at all received without any filter
                    await semaphoreUpdateGrid.WaitAsync(cancellationToken);

                    bool showArtificial = AddArtificialRevisions();
                    WithCurrentLoad(() => _gridView.LoadingCompleted(dataLoadId));

                    await this.SwitchToMainThreadAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (showArtificial)
                    {
                        // There is a context to show something
                        SetPage(_gridView);
                    }
                    else
                    {
                        SetPage(new EmptyRepoControl(Module.IsBareRepository()));
                    }

                    _isRefreshingRevisions = false;
                    RevisionsLoaded?.Invoke(this, new RevisionLoadEventArgs(this, UICommands, getUnfilteredRefs, getStashRevs, forceRefreshRefs));
                });
                return;
            }

            ThreadHelper.FileAndForget(async () =>
            {
                if (!firstRevisionReceived)
                {
                    await semaphoreUpdateGrid.WaitAsync(cancellationToken);
                }

                IReadOnlyList<ObjectId>? headParents = null;
                if (!headIsHandled && ShowArtificialRevisions())
                {
                    if (!CurrentCheckout.IsZero)
                    {
                        // Not found, so search for its parents
                        headParents = TryGetParents(Module, _filterInfo, CurrentCheckout).ToList();
                    }

                    // HEAD where to insert the artificial was not found
                    // (can occur when filtering or limiting number of loaded commits)
                    // Try to find the revision where to attach the artificial, first is not found
                    // null means that no matching should be done (just add), so use an empty list if no parents were found
                    AddArtificialRevisions(headParents ?? []);
                }

                // All revisions are loaded (but maybe not yet the grid)
                ObjectId? notSelected = null;
                WithCurrentLoad(() =>
                {
                    if (!_gridView.PendingToBeSelected && _gridView.ToBeSelectedObjectIds.Count > 0)
                    {
                        notSelected = _gridView.ToBeSelectedObjectIds[0];
                    }
                });

                if (notSelected is ObjectId notSelectedId)
                {
                    IReadOnlyList<ObjectId>? parents = null;

                    // Try to reuse headParents for parents to the commit to be selected
                    if (headParents is not null && notSelectedId == CurrentCheckout)
                    {
                        parents = headParents;
                    }
                    else if (headParents?.ToList().IndexOf(notSelectedId) is int index and >= 0)
                    {
                        parents = headParents.Skip(index + 1).ToList();
                    }
                    else if (!notSelectedId.IsArtificial)
                    {
                        // Ignore if the not selected is artificial, it is likely that the settings was changed
                        parents = TryGetParents(Module, _filterInfo, notSelectedId).ToList();
                    }

                    // Try to select the first of the parents
                    WithCurrentLoad(() => _gridView.SetToBeSelectedFromParents(parents));
                }

                WithCurrentLoad(() => _gridView.LoadingCompleted(dataLoadId));

                await this.SwitchToMainThreadAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                SetPage(_gridView);

                _isRefreshingRevisions = false;
                RevisionsLoaded?.Invoke(this, new RevisionLoadEventArgs(this, UICommands, getUnfilteredRefs, getStashRevs, forceRefreshRefs));

                await TaskScheduler.Default;

                if (ShowBuildServerInfo)
                {
                    await _buildServerWatcher.LaunchBuildServerInfoFetchOperationAsync();
                }
            });
        }

        static async Task<SuperProjectInfo?> GetSuperprojectCheckoutAsync(IGitModule gitModule, bool noLocks = false)
        {
            if (gitModule.SuperprojectModule is null)
            {
                return null;
            }

            SuperProjectInfo spi = new();
            (char code, ObjectId commit) = await gitModule.GetSuperprojectCurrentCheckoutAsync().ConfigureAwait(false);
            if (code == 'U')
            {
                // return local and remote hashes
                ConflictData array = await gitModule.SuperprojectModule.GetConflictAsync(gitModule.SubmodulePath)
                    .ConfigureAwaitRunInline();
                spi.ConflictBase = array.Base.ObjectId;
                spi.ConflictLocal = array.Local.ObjectId;
                spi.ConflictRemote = array.Remote.ObjectId;
            }
            else
            {
                spi.CurrentCommit = commit;
            }

            Dictionary<IGitRef, IGitItem?> refs = await gitModule.SuperprojectModule.GetSubmoduleItemsForEachRefAsync(gitModule.SubmodulePath, noLocks: noLocks);

            if (refs is not null)
            {
                spi.Refs = refs
                    .Where(a => a.Value is not null && !a.Value.ObjectId.IsZero)
                    .GroupBy(a => a.Value!.ObjectId)
                    .ToDictionary(gr => gr.Key, gr => gr.Select(a => a.Key).AsReadOnlyList());
            }

            return spi;
        }

#pragma warning disable CS1587 // XML comment is not placed on a valid language element
        /// <summary>
        /// Select initial revision(s) in the grid.
        /// Get the revision(s) currently selected in the grid, to be selected at next refresh.
        /// If SelectedId is set, select that revision instead.
        /// The SelectedId is the last selected commit in the grid (with related CommitInfo in Browse).
        /// The FirstId is first selected, the first commit in a diff.
        /// </summary>
        IReadOnlyList<ObjectId>? GetToBeSelectedRevisions(ObjectId currentCheckout, IReadOnlyList<ObjectId>? currentlySelectedObjectIds)
#pragma warning restore CS1587 // XML comment is not placed on a valid language element
        {
            if (!SelectedId.IsZero)
            {
                IReadOnlyList<ObjectId>? toBeSelectedObjectIds;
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

            return currentlySelectedObjectIds?.Count is > 0
                ? currentlySelectedObjectIds
                : currentCheckout.IsZero
                    ? []
                    : new ObjectId[] { currentCheckout };
        }

        static IEnumerable<ObjectId> TryGetParents(IGitModule module, FilterInfo filterInfo, ObjectId objectId)
        {
            // Limit the search to decrease command time (this may add seconds in big repos)
            // It is only the first that are considered interesting to select.
            GitArgumentBuilder args = new("rev-list")
            {
                $"--max-count=50",
                objectId
            };

            ExecutionResult result = module.GitExecutable.Execute(args, throwOnErrorExit: false);
            foreach (string line in result.StandardOutput.LazySplit('\n'))
            {
                if (ObjectId.TryParse(line, out ObjectId parentId))
                {
                    yield return parentId;
                }
            }
        }

        void AddRevisions(List<GitRevision> revisions)
        {
            const int batchSize = 1024;
            for (int offset = 0; offset < revisions.Count; offset += batchSize)
            {
                List<GitRevision> batch = revisions.GetRange(offset, Math.Min(batchSize, revisions.Count - offset));
                WithCurrentLoad(() => _gridView.AddRange(batch));
            }
        }

        void WithCurrentLoad(Action action)
        {
            lock (_revisionLoadLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                action();
            }
        }
    }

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

        return ParseFileNames(args, cancellationToken: default).FirstOrDefault();
    }

    private IEnumerable<string> ParseFileNames(GitArgumentBuilder args, CancellationToken cancellationToken)
    {
        ExecutionResult result = Module.GitExecutable.Execute(args, outputEncoding: GitModule.LosslessEncoding, throwOnErrorExit: false, cancellationToken: cancellationToken);

        if (!result.ExitedSuccessfully)
        {
            yield break;
        }

        LazyStringSplit lines = result.StandardOutput.LazySplit('\n');

        ObjectId currentObjectId = default;

        foreach (string? line in lines.Select(GitModule.ReEncodeFileNameFromLossless))
        {
            if (string.IsNullOrEmpty(line))
            {
                // empty line after sha
                continue;
            }

            if (line.StartsWith(_objectIdPrefix))
            {
                if (line.Length >= ObjectId.Sha1CharCount + _objectIdPrefix.Length
                    && ObjectId.TryParse(line, offset: _objectIdPrefix.Length, out ObjectId parsedId))
                {
                    currentObjectId = parsedId;
                }
                else
                {
                    // Parse error, ignore
                    currentObjectId = default;
                }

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

    #endregion

    /// <summary>
    /// The parents for commits are replaced with the parent in the graph (as all commits may not be included)
    /// See https://git-scm.com/docs/git-log#Documentation/git-log.txt---parents
    /// </summary>
    private bool ParentsAreRewritten { get; set; } = false;

    internal bool FilterIsApplied()
    {
        return _filterInfo.HasFilter;
    }

    #region Graph event handlers

    private void OnGridViewSelectionChanged(object? sender, EventArgs e)
    {
        _parentChildNavigationHistory.RevisionsSelectionChanged();

        if (_gridView.SelectedRows.Count > 0)
        {
            _latestSelectedRowIndex = _gridView.SelectedRows[0].Index;
        }

        _selectionTimer.Stop();
        _selectionTimer.Start();

        (ObjectId first, GitRevision? selected) = GetFirstAndSelected();

        compareToWorkingDirectoryMenuItem.Enabled = selected is not null && selected.ObjectId != ObjectId.WorkTreeId;
        compareWithCurrentBranchToolStripMenuItem.Enabled = !string.IsNullOrWhiteSpace(CurrentBranch.Value);
        compareSelectedCommitsMenuItem.Enabled = !first.IsZero && selected is not null;
        openCommitsWithDiffToolMenuItem.Enabled = !first.IsZero && selected is not null;

        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        HighlightRevisionsByAuthor(selectedRevisions);

        if (selectedRevisions.Count == 1 && selected is not null)
        {
            _navigationHistory.Push(selected.ObjectId);
        }
    }

    private void HighlightRevisionsByAuthor(in IReadOnlyList<GitRevision> selectedRevisions)
    {
        if (Parent is not null &&
            !_gridView.UpdatingVisibleRows &&
            _authorHighlighting.ProcessRevisionSelectionChange(Module, selectedRevisions))
        {
            _gridView.Invalidate();
        }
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
            gitRef => UICommands.StartRenameDialog(ParentForm, gitRef.Name),
            FormQuickGitRefSelector.QuickAction.Rename);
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
                    UICommands.StartDeleteTagDialog(ParentForm, gitRef.Name);
                }
                else if (gitRef.IsRemote)
                {
                    UICommands.StartDeleteRemoteBranchDialog(ParentForm, gitRef.Name);
                }
                else
                {
                    UICommands.StartDeleteBranchDialog(ParentForm, gitRef.Name);
                }
            },
            FormQuickGitRefSelector.QuickAction.Delete);
    }

    private void OnGridViewMouseDown(object? sender, MouseEventArgs e)
    {
        switch (e.Button)
        {
            case MouseButtons.XButton1: NavigateBackward(); break;
            case MouseButtons.XButton2: NavigateForward(); break;
            case MouseButtons.Left when _maximizedColumn is not null && _lastVisibleResizableColumn is not null:
                // make resizing of the maximized column work and restore the settings afterwards
                _gridView.MouseCaptureChanged += OnGridViewMouseCaptureChanged;
                _maximizedColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None; // None must be set before Fill
                _lastVisibleResizableColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                break;

                void OnGridViewMouseCaptureChanged(object? ignoredSender, EventArgs ignoredArgs)
                {
                    _gridView.MouseCaptureChanged -= OnGridViewMouseCaptureChanged;
                    _lastVisibleResizableColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None; // None must be set before Fill
                    _maximizedColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                }
        }
    }

    internal bool TryGetSuperProjectInfo([NotNullWhen(returnValue: true)] out SuperProjectInfo? spi)
    {
        // If _superprojectCurrentCheckout is not yet calculated when the grid is shown,
        // a separate Refresh() will be invoked to update the row later.
        spi = _superprojectCurrentCheckout;
        return spi is not null;
    }

    private void OnGridViewDoubleClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        // If a tracking/tracked ref label was clicked in the message column, go to the tracking/tracked branch.
        if (e.RowIndex >= 0 && e.ColumnIndex == _messageColumnProvider.Index)
        {
            Rectangle cellBounds = _gridView.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, cutOverflow: false);
            Point clientPoint = new(cellBounds.X + e.X, cellBounds.Y + e.Y);
            if (_messageColumnProvider.HitTest(e.RowIndex, clientPoint)?.GitRef is { } gitRef)
            {
                GoToRelatedRef(gitRef, handleGone: localBranch => UICommands.StartDeleteBranchDialog(this, localBranch));
                return;
            }
        }

        DoubleClickRevision?.Invoke(this, new DoubleClickRevisionEventArgs(GetSelectedRevisionOrDefault()));

        if (!DoubleClickDoesNotOpenCommitInfo)
        {
            ViewSelectedRevisions();
        }
    }

    private void OnGridViewMouseClick(object? sender, MouseEventArgs e)
    {
        DataGridView.HitTestInfo hti = _gridView.HitTest(e.X, e.Y);
        _latestSelectedRowIndex = hti.RowIndex;

        if (Control.ModifierKeys.HasFlag(Keys.Alt))
        {
            HighlightSelectedBranch();
        }
    }

    private void _gridView_CellMouseEnter(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex == _buildServerWatcher.ColumnProvider.Index)
        {
            GitRevision? revision = GetRevision(e.RowIndex);
            _gridView.Cursor = string.IsNullOrWhiteSpace(revision?.BuildStatus?.Url) ? Cursors.Default : Cursors.Hand;
        }
        else
        {
            _gridView.Cursor = Cursors.Default;
        }
    }

    private void OnGridViewCellMouseMove(object? sender, DataGridViewCellMouseEventArgs e)
    {
        (int rowIndex, RefLabelHitInfo? hitInfo) = GetHitInfo();

        _toolTipProvider.OnCellMouseMove(e, hitInfo);

        if (_messageColumnProvider.SetHighlight(rowIndex, hitInfo))
        {
            if (rowIndex < 0)
            {
                _gridView.Invalidate();
            }
            else
            {
                _gridView.InvalidateRow(e.RowIndex);
                UpdateLaneHighlight(hitInfo?.GitRef, e.RowIndex);
            }
        }

        _gridView.Cursor = hitInfo is not null ? Cursors.Hand : Cursors.Default;

        return;

        (int RowIndex, RefLabelHitInfo? HitInfo) GetHitInfo()
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _messageColumnProvider.Index)
            {
                return (-1, null);
            }

            Rectangle cellBounds = _gridView.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, cutOverflow: false);
            Point clientPoint = new(cellBounds.X + e.X, cellBounds.Y + e.Y);

            return (e.RowIndex, _messageColumnProvider.HitTest(e.RowIndex, clientPoint));
        }
    }

    private void OnGridViewCellMouseLeave(object? sender, DataGridViewCellEventArgs e)
    {
        if (!mainContextMenu.Visible)
        {
            ClearRefHighlight();
        }
    }

    private void ClearRefHighlight()
    {
        if (_messageColumnProvider.SetHighlight(-1, hitInfo: null))
        {
            _gridView.Invalidate();
            UpdateLaneHighlight(gitRef: null, rowIndex: -1);
        }

        if (_gridView.Cursor == Cursors.Hand)
        {
            _gridView.Cursor = Cursors.Default;
        }
    }

    private void UpdateLaneHighlight(IGitRef? gitRef, int rowIndex)
    {
        this.InvokeAndForget(async () =>
        {
            await _revisionGraphColumnProvider.SetHoverHighlightAsync(gitRef, rowIndex);
            _gridView.RequestRedrawWithoutClear();
        });
    }

    private void OnGridViewCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        try
        {
            if (e.Button == MouseButtons.Left && e.ColumnIndex == _buildServerWatcher.ColumnProvider.Index)
            {
                OpenBuildReport(GetRevision(e.RowIndex));
                return;
            }

            bool addRelatedRefToSelection = e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Control)
                && _gridView.SelectedRows is { Count: 1 } selectedRows && selectedRows[0].Index == e.RowIndex;
            if (e.Button != MouseButtons.Right && !addRelatedRefToSelection)
            {
                return;
            }

            // Check if a ref label was clicked in the message column
            RefLabelHitInfo? hitInfo = null;
            if (e.RowIndex >= 0 && e.ColumnIndex == _messageColumnProvider.Index)
            {
                Rectangle cellBounds = _gridView.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, cutOverflow: false);
                Point clientPoint = new(cellBounds.X + e.X, cellBounds.Y + e.Y);
                hitInfo = _messageColumnProvider.HitTest(e.RowIndex, clientPoint);
            }

            if (addRelatedRefToSelection)
            {
                int topRow = _gridView.FirstDisplayedScrollingRowIndex;

                if (hitInfo?.GitRef is { } gitRef)
                {
                    if (gitRef is NestledVirtualRef)
                    {
                        // Let the related ref be added to the selection afterwards in order to simulate standard Ctrl+click behavior.
                        // For this, let DataGridView's native Ctrl+click processing select this revision again first.
                        _gridView.ClearSelection();
                        BeginInvoke(() =>
                        {
                            GoToRelatedRef(gitRef, toggleSelection: true);
                            try
                            {
                                _gridView.FirstDisplayedScrollingRowIndex = topRow;
                            }
                            catch
                            {
                                // ignore
                            }
                        });
                        return;
                    }

                    // Select the related ref.
                    GoToRelatedRef(gitRef);
                }
                else if (GetRevision(e.RowIndex) is { IsArtificial: true })
                {
                    // Diff with the previous revision as amend preview.
                    GoToRef("HEAD~1", showNoRevisionMsg: false);
                }
                else
                {
                    return;
                }

                // The related or the previous revision is now selected. Return early so that the DataGridView's
                // native Ctrl+click processing adds the clicked row to the selection (instead of
                // toggling it off again, which would happen if we selected it here first).

                _gridView.FirstDisplayedScrollingRowIndex = topRow;

                return;
            }

            _rightClickedHitInfo = hitInfo;

            if (_latestSelectedRowIndex == e.RowIndex
                && _latestSelectedRowIndex < _gridView.Rows.Count
                && _gridView.Rows[_latestSelectedRowIndex].Selected)
            {
                return;
            }

            _latestSelectedRowIndex = e.RowIndex;
            _gridView.ClearSelection();

            if (IsValidRevisionIndex(_latestSelectedRowIndex))
            {
                _gridView.Rows[_latestSelectedRowIndex].Selected = true;
            }
        }
        catch (Exception)
        {
            // Checks for bounds seems not enough. See https://github.com/gitextensions/gitextensions/issues/8475
        }
    }

    #endregion

    public void ViewSelectedRevisions()
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        if (selectedRevisions.Count > 0 && !selectedRevisions[0].IsArtificial)
        {
            Form ProvideForm()
            {
                return new FormCommitDiff(UICommands, selectedRevisions[0].ObjectId);
            }

            UICommands.ShowModelessForm(ParentForm, false, null, null, ProvideForm);
        }
        else if (!selectedRevisions.Any())
        {
            UICommands.StartCompareRevisionsDialog(ParentForm);
        }
    }

    private void CreateTagToolStripMenuItemClick(object sender, EventArgs e)
    {
        GitRevision? revision = LatestSelectedRevision;

        UICommands.DoActionOnRepo(() =>
        {
            using FormCreateTag form = new(UICommands, revision?.ObjectId ?? default);
            return form.ShowDialog(ParentForm) == DialogResult.OK;
        });
    }

    private void ResetCurrentBranchToHereToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        UICommands.DoActionOnRepo(() =>
        {
            using FormResetCurrentBranch form = FormResetCurrentBranch.Create(UICommands, LatestSelectedRevision);
            return form.ShowDialog(ParentForm) == DialogResult.OK;
        });
    }

    private void ResetChangesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartResetChangesDialog(this, Module.GetWorkTreeFiles(), onlyWorkTree: LatestSelectedRevision?.ObjectId == ObjectId.WorkTreeId);
        ArtificialChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCommitDialog(this);
    }

    private void ResetAnotherBranchToHereToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        UICommands.DoActionOnRepo(() =>
        {
            using FormResetAnotherBranch form = FormResetAnotherBranch.Create(UICommands, LatestSelectedRevision);
            return form.ShowDialog(ParentForm) == DialogResult.OK;
        });
    }

    private void CreateNewBranchToolStripMenuItemClick(object sender, EventArgs e)
    {
        GitRevision? revision = LatestSelectedRevision;

        UICommands.DoActionOnRepo(() =>
        {
            using FormCreateBranch form = new(UICommands, revision?.ObjectId ?? default);
            return form.ShowDialog(ParentForm) == DialogResult.OK;
        });
    }

    public void ShowReflog()
    {
        if (_filterInfo.ShowReflogReferences)
        {
            return;
        }

        _filterInfo.ShowReflogReferences = true;

        PerformRefreshRevisions();
    }

    public void ShowAllBranches()
    {
        if (_filterInfo.IsShowAllBranchesChecked)
        {
            return;
        }

        _filterInfo.ByBranchFilter = false;
        _filterInfo.ShowCurrentBranchOnly = false;

        PerformRefreshRevisions();
    }

    public void ShowFilteredBranches()
    {
        if (_filterInfo.IsShowFilteredBranchesChecked)
        {
            return;
        }

        // Must be able to set ByBranchFilter without a filter to edit it
        _filterInfo.ByBranchFilter = true;
        _filterInfo.ShowCurrentBranchOnly = false;

        PerformRefreshRevisions();
    }

    public void ShowCurrentBranchOnly()
    {
        if (_filterInfo.IsShowCurrentBranchOnlyChecked)
        {
            return;
        }

        _filterInfo.ByBranchFilter = false;
        _filterInfo.ShowCurrentBranchOnly = true;

        PerformRefreshRevisions();
    }

    public void SetLastRevisionToDisplayHash(string hash)
    {
        _filterInfo.LastRevisionToDisplayHash = hash;
    }

    public void ShowRevisionFilterDialog()
    {
        using FormRevisionFilter form = new(UICommands, _filterInfo);
        if (form.ShowDialog(ParentForm) == DialogResult.OK)
        {
            PerformRefreshRevisions();
        }
    }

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
            && (ModifierKeys.HasFlag(Keys.Control)
                || !(ModifierKeys.HasFlag(Keys.Shift) || AppSettings.AlwaysShowAdvOpt));
        tsmiOtherActions.Visible = focused;
        tsmiOtherActions.DropDownItems.Clear();
        mainContextMenu.Items.Clear();
        foreach ((ToolStripItem item, bool advanced) in _contextMenuItems)
        {
            (focused && advanced ? tsmiOtherActions.DropDownItems : mainContextMenu.Items).Add(item);
        }

        IGitRef? clickedRef = _rightClickedHitInfo?.GitRef is NestledVirtualRef nestedRef
            ? nestedRef.TargetRef
            : _rightClickedHitInfo?.GitRef;
        _rightClickedHitInfo = null;
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefs = clickedRef is null
            ? refs => refs
            : refs => refs.Where(r => r == clickedRef);
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefsByTracking = clickedRef is null
            ? refs => refs
            : refs => refs.Where(r => r == clickedRef || r.IsTrackingRemote(clickedRef));
        copyToClipboardToolStripMenuItem.SetFilterRefsFunc(filterRefs);

        bool inTheMiddleOfBisect = Module.InTheMiddleOfBisect();
        SetContextMenuItemEnabled(markRevisionAsBadToolStripMenuItem, inTheMiddleOfBisect);
        SetContextMenuItemEnabled(markRevisionAsGoodToolStripMenuItem, inTheMiddleOfBisect);
        SetContextMenuItemEnabled(bisectSkipRevisionToolStripMenuItem, inTheMiddleOfBisect);
        SetContextMenuItemEnabled(stopBisectToolStripMenuItem, inTheMiddleOfBisect);
        SetContextMenuItemEnabled(sepBisect, inTheMiddleOfBisect);

        GitRevision revision = LatestSelectedRevision;
        PopulateBranchDropDowns(revision, filterRefs, filterRefsByTracking);

        bool bareRepositoryOrArtificial = Module.IsBareRepository() || revision.IsArtificial;
        SetContextMenuItemEnabled(rebaseOnToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(checkoutRevisionToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(revertCommitToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(cherryPickCommitToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(manipulateCommitToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(amendCommitToolStripMenuItem, !bareRepositoryOrArtificial && Module.GitVersion.SupportAmendCommits);

        SetContextMenuItemEnabled(copyToClipboardToolStripMenuItem, !revision.IsArtificial);
        SetContextMenuItemEnabled(createNewBranchToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(resetCurrentBranchToHereToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(resetAnotherBranchToHereToolStripMenuItem, !bareRepositoryOrArtificial);
        SetContextMenuItemEnabled(resetChangesToolStripMenuItem, revision.IsArtificial);
        SetContextMenuItemEnabled(commitToolStripMenuItem, revision.IsArtificial);
        SetContextMenuItemEnabled(archiveRevisionToolStripMenuItem, !revision.IsArtificial);
        SetContextMenuItemEnabled(createTagToolStripMenuItem, !revision.IsArtificial);

        bool showStash = !bareRepositoryOrArtificial && revision.IsStash;
        SetContextMenuItemEnabled(applyStashToolStripMenuItem, showStash || (!bareRepositoryOrArtificial && revision.IsAutostash));
        SetContextMenuItemEnabled(popStashToolStripMenuItem, showStash);
        SetContextMenuItemEnabled(dropStashToolStripMenuItem, showStash);

        SetContextMenuItemEnabled(openBuildReportToolStripMenuItem, !string.IsNullOrWhiteSpace(revision.BuildStatus?.Url));
        SetContextMenuItemEnabled(openPullRequestPageStripMenuItem, !string.IsNullOrWhiteSpace(revision.BuildStatus?.PullRequestUrl));

        mainContextMenu.AddUserScripts(runScriptToolStripMenuItem, ExecuteCommand, script => script.AddToRevisionGridContextMenu, UICommands);

        UpdateSeparators();
    }

    // Builds and assigns all branch/tag dropdowns for the given revision, filtered by filterRefs
    // (and by filterRefsByTracking for the merge items).
    // Called from ContextMenuOpening (with optional ref filter) and from each item's DropDownOpening
    // handler (with identity filter) so that ToolbarItemConverter can populate the dropdowns when
    // the items are hosted on a custom toolbar.
    private void PopulateBranchDropDowns(
        GitRevision revision,
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>>? filterRefs = null,
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>>? filterRefsByTracking = null)
    {
        filterRefs ??= refs => refs;
        filterRefsByTracking ??= filterRefs;

        // Reuse a single set of ContextMenuStrip instances rather than allocating new ones on every
        // open: assigning ToolStripMenuItem.DropDown does not dispose the previous DropDown, so
        // recreating them on each call leaked native menu handles and churned allocations on a hot path.
        BranchDropDowns dd = _branchDropDowns ??= new();
        dd.ClearItems();
        GitRefListsForRevision gitRefListsForRevision = new(revision);
        _rebaseOnTopOf = null;

        // For now there is no action that could be done on currentBranch
        string currentBranchRef = GitRefName.RefsHeadsPrefix + CurrentBranch.Value;

        PopulateTagItems(dd, filterRefs, gitRefListsForRevision);
        PopulateMergeItems(dd, filterRefsByTracking, gitRefListsForRevision, revision, currentBranchRef);

        IReadOnlyList<IGitRef> allBranches = [.. filterRefs(gitRefListsForRevision.AllBranches)];
        bool isHeadOfCurrentBranch = PopulateBranchActionItems(dd, allBranches, currentBranchRef);
        PopulateRemoteBranchDeleteItems(dd, allBranches);

        AssignBranchDropDowns(dd, revision, isHeadOfCurrentBranch);
    }

    private void PopulateTagItems(
        BranchDropDowns dd,
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefs,
        GitRefListsForRevision gitRefListsForRevision)
    {
        foreach (IGitRef head in filterRefs(gitRefListsForRevision.AllTags))
        {
            AddBranchMenuItem(dd.DeleteTag, head, delegate { UICommands.StartDeleteTagDialog(ParentForm, head.Name); });
            AddBranchMenuItem(dd.SelectInLeftPanel, head, SelectInLeftPanel_Click);

            string refUnambiguousName = GetRefUnambiguousName(head);
            ToolStripMenuItem mergeItem = AddBranchMenuItem(dd.MergeBranch, head,
                delegate { UICommands.StartMergeBranchDialog(ParentForm, refUnambiguousName); });
            mergeItem.Tag = refUnambiguousName;
        }
    }

    private void PopulateMergeItems(
        BranchDropDowns dd,
        Func<IEnumerable<IGitRef>, IEnumerable<IGitRef>> filterRefsByTracking,
        GitRefListsForRevision gitRefListsForRevision,
        GitRevision revision,
        string currentBranchRef)
    {
        bool currentBranchPointsToRevision = false;
        foreach (IGitRef head in filterRefsByTracking(gitRefListsForRevision.BranchesWithNoIdenticalRemotes))
        {
            if (head.CompleteName == currentBranchRef)
            {
                currentBranchPointsToRevision = !revision.IsArtificial;
            }
            else
            {
                ToolStripMenuItem toolStripItem = AddBranchMenuItem(dd.MergeBranch, head,
                    delegate { UICommands.StartMergeBranchDialog(ParentForm, GetRefUnambiguousName(head)); });

                _rebaseOnTopOf ??= (string?)toolStripItem.Tag;
            }
        }

        // if there is no branch to rebase on, then allow user to rebase on selected commit
        if (_rebaseOnTopOf is null && !currentBranchPointsToRevision)
        {
            _rebaseOnTopOf = revision.Guid;
        }

        // if there is no branch to merge, then let user to merge selected commit into current branch
        if (dd.MergeBranch.Items.Count == 0 && !currentBranchPointsToRevision)
        {
            ToolStripMenuItem toolStripItem = new(revision.Guid);
            toolStripItem.Click += delegate { UICommands.StartMergeBranchDialog(ParentForm, revision.Guid); };
            dd.MergeBranch.Items.Add(toolStripItem);
            _rebaseOnTopOf ??= toolStripItem.Tag as string;
        }
    }

    // Returns whether one of the branches is the head of the current branch.
    private bool PopulateBranchActionItems(BranchDropDowns dd, IReadOnlyList<IGitRef> allBranches, string currentBranchRef)
    {
        bool isHeadOfCurrentBranch = false;
        bool firstRemoteBranchForCheckout = false;
        foreach (IGitRef head in allBranches)
        {
            AddBranchMenuItem(dd.SelectInLeftPanel, head, SelectInLeftPanel_Click);

            if (!head.IsRemote)
            {
                isHeadOfCurrentBranch |= AddNonRemoteBranchItems(dd, head, currentBranchRef);
            }

            if (head.CompleteName != currentBranchRef)
            {
                AddCheckoutBranchItem(dd, head, ref firstRemoteBranchForCheckout);
            }
        }

        return isHeadOfCurrentBranch;
    }

    private bool AddNonRemoteBranchItems(BranchDropDowns dd, IGitRef head, string currentBranchRef)
    {
        // skip remote branches - they can not be deleted this way
        bool isCurrentBranch = head.CompleteName == currentBranchRef;
        if (!isCurrentBranch)
        {
            AddBranchMenuItem(dd.DeleteBranch, head, delegate { UICommands.StartDeleteBranchDialog(ParentForm, head.Name); });
        }

        AddBranchMenuItem(dd.Rename, head, delegate { UICommands.StartRenameDialog(ParentForm, head.Name); });
        AddBranchMenuItem(dd.PushBranch, head, (_, _) => UICommands.StartPushDialog(ParentForm, pushOnShow: false, forceWithLease: false, out _, head.Name));
        return isCurrentBranch;
    }

    private void AddCheckoutBranchItem(BranchDropDowns dd, IGitRef head, ref bool firstRemoteBranchForCheckout)
    {
        if (!head.IsRemote)
        {
            firstRemoteBranchForCheckout = true;
        }
        else if (firstRemoteBranchForCheckout)
        {
            dd.CheckoutBranch.Items.Add(new ToolStripSeparator());
            firstRemoteBranchForCheckout = false;
        }

        AddBranchMenuItem(dd.CheckoutBranch, head, delegate
        {
            if (head.IsRemote)
            {
                UICommands.StartCheckoutRemoteBranch(ParentForm, head.Name);
            }
            else
            {
                UICommands.StartCheckoutBranch(ParentForm, head.Name);
            }
        });
    }

    private void PopulateRemoteBranchDeleteItems(BranchDropDowns dd, IReadOnlyList<IGitRef> allBranches)
    {
        bool firstRemoteBranchForDelete = true;
        foreach (IGitRef head in allBranches)
        {
            if (head.IsRemote)
            {
                if (firstRemoteBranchForDelete)
                {
                    firstRemoteBranchForDelete = false;
                    if (dd.DeleteBranch.Items.Count > 0)
                    {
                        dd.DeleteBranch.Items.Add(new ToolStripSeparator());
                    }
                }

                AddBranchMenuItem(dd.DeleteBranch, head, delegate { UICommands.StartDeleteRemoteBranchDialog(ParentForm, head.Name); });
            }
        }
    }

    private void AssignBranchDropDowns(BranchDropDowns dd, GitRevision revision, bool isHeadOfCurrentBranch)
    {
        bool bareRepositoryOrArtificial = Module.IsBareRepository() || revision.IsArtificial;

        deleteTagToolStripMenuItem.DropDown = dd.DeleteTag;
        SetContextMenuItemEnabled(deleteTagToolStripMenuItem, dd.DeleteTag.Items.Count > 0);

        deleteBranchToolStripMenuItem.DropDown = dd.DeleteBranch;
        SetContextMenuItemEnabled(deleteBranchToolStripMenuItem, dd.DeleteBranch.Items.Count > 0 && !Module.IsBareRepository());
        if (isHeadOfCurrentBranch)
        {
            deleteBranchToolStripMenuItem.Visible = true;
        }

        checkoutBranchToolStripMenuItem.DropDown = dd.CheckoutBranch;
        SetContextMenuItemEnabled(checkoutBranchToolStripMenuItem, !bareRepositoryOrArtificial && HasEnabledDropDownItem(dd.CheckoutBranch));

        mergeBranchToolStripMenuItem.DropDown = dd.MergeBranch;
        SetContextMenuItemEnabled(mergeBranchToolStripMenuItem, !bareRepositoryOrArtificial && HasEnabledDropDownItem(dd.MergeBranch));

        tsmiPushBranch.DropDown = dd.PushBranch;
        SetContextMenuItemEnabled(tsmiPushBranch, !bareRepositoryOrArtificial && HasEnabledDropDownItem(dd.PushBranch));

        renameBranchToolStripMenuItem.DropDown = dd.Rename;
        SetContextMenuItemEnabled(renameBranchToolStripMenuItem, dd.Rename.Items.Count > 0);

        int selectInLeftPanelCount = dd.SelectInLeftPanel.Items.Count;
        SetContextMenuItemEnabled(tsmiSelectInLeftPanel, SelectInLeftPanel is not null && selectInLeftPanelCount > 0);
        tsmiSelectInLeftPanel.DropDown = selectInLeftPanelCount > 1 ? dd.SelectInLeftPanel : null;
        if (selectInLeftPanelCount > 0)
        {
            tsmiSelectInLeftPanel.Tag = dd.SelectInLeftPanel.Items[0].Text;
        }
    }

    // Holds the seven branch/tag dropdown menus reused across calls to PopulateBranchDropDowns.
    // Reusing these instances (instead of allocating new ones on every open) avoids leaking native
    // menu handles, since assigning ToolStripMenuItem.DropDown does not dispose the previous DropDown.
    private sealed class BranchDropDowns : IDisposable
    {
        public ContextMenuStrip DeleteTag { get; } = new();
        public ContextMenuStrip DeleteBranch { get; } = new();
        public ContextMenuStrip CheckoutBranch { get; } = new();
        public ContextMenuStrip MergeBranch { get; } = new();
        public ContextMenuStrip PushBranch { get; } = new();
        public ContextMenuStrip Rename { get; } = new();
        public ContextMenuStrip SelectInLeftPanel { get; } = new();

        private IEnumerable<ContextMenuStrip> AllMenus => [DeleteTag, DeleteBranch, CheckoutBranch, MergeBranch, PushBranch, Rename, SelectInLeftPanel];

        // Disposes and removes all items from every menu, ready for repopulation.
        public void ClearItems()
        {
            foreach (ContextMenuStrip menu in AllMenus)
            {
                foreach (ToolStripItem item in menu.Items.Cast<ToolStripItem>().ToArray())
                {
                    item.Dispose();
                }

                menu.Items.Clear();
            }
        }

        public void Dispose()
        {
            foreach (ContextMenuStrip menu in AllMenus)
            {
                menu.Dispose();
            }
        }
    }

    private void BranchDropDownOpening(object? sender, EventArgs e)
    {
        GitRevision? revision = LatestSelectedRevision;
        if (revision is null)
        {
            return;
        }

        PopulateBranchDropDowns(revision);
    }

    private static void SetContextMenuItemEnabled(ToolStripItem item, bool isEnabled)
    {
        // NOTE we have to set 'enabled' in order to filter separators because
        // setting 'visible' to true sets some internal flag, yet the property still returns
        // false, presumably because the menu item is not actually yet visible on screen.
        item.Visible = isEnabled;
        item.Enabled = isEnabled;
    }

    private static bool HasEnabledDropDownItem(ToolStrip item)
    {
        return item.Items.Count != 0 && item.Items.Cast<ToolStripItem>().Any(i => i.Enabled);
    }

    private void UpdateSeparators()
    {
        bool seenItem = false;
        foreach (ToolStripItem item in mainContextMenu.Items.Cast<ToolStripItem>())
        {
            if (item is ToolStripSeparator separator)
            {
                separator.Visible = seenItem;
                seenItem = false;
            }
            else if (item.Enabled)
            {
                seenItem = true;
            }
        }
    }

    private static ToolStripMenuItem AddBranchMenuItem(ContextMenuStrip menu, IGitRef gitRef, EventHandler action)
    {
        ToolStripMenuItem menuItem = new(gitRef.Name)
        {
            Image = gitRef.IsRemote ? Images.BranchRemote : Images.BranchLocal
        };
        menuItem.Click += action;
        menu.Items.Add(menuItem);
        return menuItem;
    }

    private string GetRefUnambiguousName(IGitRef gitRef)
    {
        return _ambiguousRefs!.Value.Contains(gitRef.Name)
            ? gitRef.CompleteName
            : gitRef.Name;
    }

    private void RebaseOnToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        rebaseToolStripMenuItem.Enabled
            = rebaseInteractivelyToolStripMenuItem.Enabled
            = _rebaseOnTopOf is not null && selectedRevisions.Count == 1;
        rebaseWithAdvOptionsToolStripMenuItem.Enabled = _rebaseOnTopOf is not null
            && (selectedRevisions.Count == 1
                || (selectedRevisions.Count == 2 && selectedRevisions.All(r => !r.IsArtificial)));
    }

    private void ToolStripItemClickRebaseBranch(object sender, EventArgs e)
    {
        if (_rebaseOnTopOf is null)
        {
            return;
        }

        if (MessageBoxes.ConfirmSuppressible(this, _areYouSureRebase.Text, _rebaseConfirmTitle.Text, AppSettings.DontConfirmRebase, heading: _rebaseBranch.Text))
        {
            UICommands.StartRebase(ParentForm, _rebaseOnTopOf);
        }
    }

    private void OnRebaseInteractivelyClicked(object sender, EventArgs e)
    {
        if (_rebaseOnTopOf is null)
        {
            return;
        }

        if (MessageBoxes.ConfirmSuppressible(this, _areYouSureRebase.Text, _rebaseConfirmTitle.Text, AppSettings.DontConfirmRebase, heading: _rebaseBranchInteractive.Text))
        {
            UICommands.StartInteractiveRebase(ParentForm, _rebaseOnTopOf);
        }
    }

    private void OnRebaseWithAdvOptionsClicked(object sender, EventArgs e)
    {
        if (_rebaseOnTopOf is not null)
        {
            IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
            string from;
            if (selectedRevisions.Count == 2)
            {
                // Rebase onto: define the lower boundary of commits range that will be rebased
                from = selectedRevisions[1].ObjectId.ToShortString();
            }
            else
            {
                from = string.Empty;
            }

            UICommands.StartRebaseDialogWithAdvOptions(ParentForm, _rebaseOnTopOf, from);
        }
    }

    private void CheckoutRevisionToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is not null)
        {
            UICommands.StartCheckoutRevisionDialog(ParentForm, LatestSelectedRevision.Guid);
        }
    }

    private void ArchiveRevisionToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> selectedRevisions = GetSelectedRevisions();
        if (selectedRevisions.Count is > 2)
        {
            MessageBoxes.Show(this, "Select only one or two revisions. Abort.", "Archive revision", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        GitRevision? mainRevision = selectedRevisions.Count > 0 ? selectedRevisions[0] : null;
        GitRevision? diffRevision = selectedRevisions.Count == 2 ? selectedRevisions[1] : null;

        UICommands.StartArchiveDialog(ParentForm, mainRevision, diffRevision);
    }

    internal void ToggleShowAuthorDate()
    {
        AppSettings.ShowAuthorDate.Value = !AppSettings.ShowAuthorDate;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleShowRemoteBranches()
    {
        AppSettings.ShowRemoteBranches.Value = !AppSettings.ShowRemoteBranches;
        MenuCommands.TriggerMenuChanged();
        _gridView.Invalidate();
    }

    internal void ToggleShowArtificialCommits()
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = !AppSettings.RevisionGraphShowArtificialCommits;
        PerformRefreshRevisions();
    }

    internal void ToggleAuthorDateSort()
    {
        AppSettings.RevisionSortOrder.Value = AppSettings.RevisionSortOrder != RevisionSortOrder.AuthorDate ? RevisionSortOrder.AuthorDate : RevisionSortOrder.GitDefault;
        PerformRefreshRevisions();
    }

    internal void ToggleTopoOrder()
    {
        AppSettings.RevisionSortOrder.Value = AppSettings.RevisionSortOrder != RevisionSortOrder.Topology ? RevisionSortOrder.Topology : RevisionSortOrder.GitDefault;
        PerformRefreshRevisions();
    }

    public void ToggleShowReflogReferences()
    {
        _filterInfo.ShowReflogReferences = !_filterInfo.ShowReflogReferences;
        PerformRefreshRevisions();
    }

    internal void ToggleShowStashes()
    {
        AppSettings.ShowStashes.Value = !AppSettings.ShowStashes;
        PerformRefreshRevisions();
    }

    internal void ToggleShowSuperprojectTags()
    {
        AppSettings.ShowSuperprojectTags.Value = !AppSettings.ShowSuperprojectTags;
        PerformRefreshRevisions();
    }

    internal void ShowSuperprojectBranches_ToolStripMenuItemClick()
    {
        AppSettings.ShowSuperprojectBranches.Value = !AppSettings.ShowSuperprojectBranches;
        PerformRefreshRevisions();
    }

    internal void ShowSuperprojectRemoteBranches_ToolStripMenuItemClick()
    {
        AppSettings.ShowSuperprojectRemoteBranches.Value = !AppSettings.ShowSuperprojectRemoteBranches;
        PerformRefreshRevisions();
    }

    private void RevertCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions(SortDirection.Ascending);
        foreach (GitRevision rev in revisions)
        {
            UICommands.StartRevertCommitDialog(ParentForm, rev);
        }
    }

    private void CherryPickCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions(SortDirection.Descending);
        UICommands.StartCherryPickDialog(ParentForm, revisions);
    }

    private void ApplyStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StashApply(this, LatestSelectedRevision!.ObjectId.ToString());
        PerformRefreshRevisions();
    }

    private void PopStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        string? stashName = LatestSelectedRevision!.ReflogSelector;
        if (string.IsNullOrEmpty(stashName))
        {
            return;
        }

        UICommands.StashPop(this, stashName);
        PerformRefreshRevisions();
    }

    private void DropStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        string? stashName = LatestSelectedRevision!.ReflogSelector;
        if (string.IsNullOrEmpty(stashName))
        {
            return;
        }

        using (new WaitCursorScope())
        {
            TaskDialogButton result;
            if (AppSettings.DontConfirmStashDrop)
            {
                result = TaskDialogButton.Yes;
            }
            else
            {
                TaskDialogPage page = new()
                {
                    Text = TranslatedStrings.AreYouSure,
                    Caption = TranslatedStrings.StashDropConfirmTitle,
                    Heading = TranslatedStrings.CannotBeUndone,
                    Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
                    Icon = TaskDialogIcon.Information,
                    Verification = new TaskDialogVerificationCheckBox
                    {
                        Text = TranslatedStrings.DontShowAgain
                    },
                    SizeToContent = true
                };

                result = TaskDialog.ShowDialog(Handle, page);

                if (page.Verification.Checked)
                {
                    AppSettings.DontConfirmStashDrop.Value = true;
                }
            }

            if (result == TaskDialogButton.Yes)
            {
                UICommands.StashDrop(this, stashName);
                PerformRefreshRevisions();
            }
        }
    }

    private void FixupCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        UICommands.StartFixupCommitDialog(ParentForm, LatestSelectedRevision);
    }

    private void EditCommitWithFixupToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is not { } revision || GetActualRevision(revision)?.FirstParentId is not { IsZero: false } parentRevision)
        {
            return;
        }

        using FormCommit form = new(UICommands, CommitKind.Fixup, revision);
        form.CommitCreated += OnFixupCommitCreated;
        form.ShowDialog(ParentForm);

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
        if (LatestSelectedRevision is null)
        {
            return;
        }

        UICommands.StartSquashCommitDialog(ParentForm, LatestSelectedRevision);
    }

    private void AmendCommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        UICommands.StartAmendCommitDialog(ParentForm, LatestSelectedRevision);
    }

    private void SelectInLeftPanel_Click(object? sender, EventArgs e)
    {
        mainContextMenu.Close();
        string? gitRef = sender != tsmiSelectInLeftPanel && sender is ToolStripMenuItem item ? item.Text : (string?)tsmiSelectInLeftPanel.Tag;
        SelectInLeftPanel?.Invoke(gitRef!);
    }

    internal void ToggleShowRelativeDate()
    {
        AppSettings.RelativeDate.Value = !AppSettings.RelativeDate;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    #region Artificial commit change counters

    /// <summary>
    /// Gets the counter for artificial changes.
    /// </summary>
    /// <param name="objectId">The commit for which to get the count.</param>
    /// <returns>The count object if the commit is official and count is enabled.</returns>
    public ArtificialCommitChangeCount? GetChangeCount(ObjectId objectId)
    {
        return objectId == ObjectId.WorkTreeId
            ? _workTreeChangeCount
            : objectId == ObjectId.IndexId
                ? _indexChangeCount
                : null;
    }

    public void UpdateArtificialCommitCount(IReadOnlyList<GitItemStatus>? status)
    {
        // Note that the count is updated also if AppSettings.ShowGitStatusForArtificialCommits is not set
        UpdateChangeCount(ObjectId.WorkTreeId, status);
        UpdateChangeCount(ObjectId.IndexId, status);

        _gridView.Invalidate();
        return;

        void UpdateChangeCount(ObjectId objectId, IReadOnlyList<GitItemStatus>? status)
        {
            DebugHelpers.Assert(objectId == ObjectId.WorkTreeId || objectId == ObjectId.IndexId,
                $"Unexpected Git object id {objectId}");
            ArtificialCommitChangeCount? changeCount = GetChangeCount(objectId);
            Validates.NotNull(changeCount);
            StagedStatus staged = objectId == ObjectId.WorkTreeId ? StagedStatus.WorkTree : StagedStatus.Index;
            List<GitItemStatus>? items = status?.Where(item => item.Staged == staged).ToList();
            changeCount.Update(items);
        }
    }

    #endregion

    internal void ToggleDrawNonRelativesGray()
    {
        AppSettings.RevisionGraphDrawNonRelativesGray.Value = !AppSettings.RevisionGraphDrawNonRelativesGray;
        MenuCommands.TriggerMenuChanged();
        _gridView.Refresh();
    }

    #region Bisect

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
        if (LatestSelectedRevision is null)
        {
            return;
        }

        string? command = Commands.ContinueBisect(bisectOption, LatestSelectedRevision.ObjectId);
        FormProcess.ShowDialog(ParentForm, UICommands, arguments: command, Module.WorkingDir, input: null, useDialogSettings: false);
        PerformRefreshRevisions();
    }

    private void StopBisectToolStripMenuItemClick(object sender, EventArgs e)
    {
        FormProcess.ShowDialog(ParentForm, UICommands, arguments: Commands.StopBisect(), Module.WorkingDir, input: null, useDialogSettings: true);
        PerformRefreshRevisions();
    }

    #endregion

    internal void ToggleShowGitNotes()
    {
        AppSettings.ShowGitNotes.Value = !AppSettings.ShowGitNotes;
        PerformRefreshRevisions();
    }

    internal void ToggleShowSessionRefs()
    {
        AppSettings.ShowSessionRefs.Value = !AppSettings.ShowSessionRefs;
        PerformRefreshRevisions();
    }

    internal void ToggleShowGitNotesColumn()
    {
        AppSettings.ShowGitNotesColumn.Value = !AppSettings.ShowGitNotesColumn;
        PerformRefreshRevisions();
    }

    internal void ToggleHideMergeCommits()
    {
        AppSettings.HideMergeCommits.Value = !AppSettings.HideMergeCommits;
        PerformRefreshRevisions();
    }

    internal void ToggleShowCommitBodyInRevisionGrid()
    {
        AppSettings.ShowCommitBodyInRevisionGrid.Value = !AppSettings.ShowCommitBodyInRevisionGrid;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    public void ToggleShowOnlyFirstParent()
    {
        _filterInfo.ShowOnlyFirstParent = !_filterInfo.ShowOnlyFirstParent;
        PerformRefreshRevisions();
    }

    public void ToggleFullHistory()
    {
        AppSettings.FullHistoryInFileHistory.Value = !AppSettings.FullHistoryInFileHistory;
        PerformRefreshRevisions();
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

                if (idToSelect == CurrentCheckout && AppSettings.RevisionGraphShowArtificialCommits && _gridView.GetRevision(idToSelect) is null)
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

    #region Column visibilities

    internal void ToggleRevisionGraphColumn()
    {
        AppSettings.ShowRevisionGridGraphColumn.Value = !AppSettings.ShowRevisionGridGraphColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleAuthorAvatarColumn()
    {
        AppSettings.ShowAuthorAvatarColumn.Value = !AppSettings.ShowAuthorAvatarColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleAuthorNameColumn()
    {
        AppSettings.ShowAuthorNameColumn.Value = !AppSettings.ShowAuthorNameColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleDateColumn()
    {
        AppSettings.ShowDateColumn.Value = !AppSettings.ShowDateColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleObjectIdColumn()
    {
        AppSettings.ShowObjectIdColumn.Value = !AppSettings.ShowObjectIdColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleBuildStatusIconColumn()
    {
        ////Module.EffectiveSettings.BuildServer.ShowBuildIconInGrid.Value = !Module.EffectiveSettings.BuildServer.ShowBuildIconInGrid.Value;
        AppSettings.ShowBuildStatusIconColumn.Value = !AppSettings.ShowBuildStatusIconColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal void ToggleBuildStatusTextColumn()
    {
        ////Module.EffectiveSettings.BuildServer.ShowBuildSummaryInGrid.Value = !Module.EffectiveSettings.BuildServer.ShowBuildSummaryInGrid.Value;
        AppSettings.ShowBuildStatusTextColumn.Value = !AppSettings.ShowBuildStatusTextColumn;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    #endregion

    internal void ToggleShowTags()
    {
        AppSettings.ShowTags.Value = !AppSettings.ShowTags;
        MenuCommands.TriggerMenuChanged();
        Refresh();
    }

    internal bool ExecuteCommand(Command cmd)
    {
        return ExecuteCommand((int)cmd);
    }

    private void HighlightSelectedBranch()
    {
        GitRevision? revision = GetSelectedRevisionOrDefault();
        if (revision is null)
        {
            return;
        }

        HighlightBranch(revision.ObjectId);
        Refresh();
    }

    private static void PerformFirstDropdownItemClick(object sender, EventArgs e)
    {
        ToolStripMenuItem item = (ToolStripMenuItem)sender;

        if (item.DropDown is not null && item.DropDown.Items.Count == 1)
        {
            item.DropDown.Items[0].PerformClick();
        }
    }

    private void GoToFirstParent()
    {
        GitRevision? r = LatestSelectedRevision;
        if (r?.HasParent is true)
        {
            _parentChildNavigationHistory.NavigateToParent(r.ObjectId, r.FirstParentId);
        }
    }

    private void GoToLastParent()
    {
        GitRevision? r = LatestSelectedRevision;
        if (r?.HasParent is true)
        {
            _parentChildNavigationHistory.NavigateToParent(r.ObjectId, r.ParentIds![^1]);
        }
    }

    private void goToParentToolStripMenuItem_Click()
    {
        GitRevision? r = LatestSelectedRevision;
        if (r is not null)
        {
            if (_parentChildNavigationHistory.HasPreviousParent)
            {
                _parentChildNavigationHistory.NavigateToPreviousParent(r.ObjectId);
            }
            else if (r.HasParent)
            {
                _parentChildNavigationHistory.NavigateToParent(r.ObjectId, r.FirstParentId);
            }
        }
    }

    private void SelectNextForkPointAsDiffBase()
    {
        IReadOnlyList<GitRevision> revisions = GetSelectedRevisions();
        if (revisions.Count == 0)
        {
            return;
        }

        GitRevision revision = revisions[^1];
        while (revision!.IsArtificial)
        {
            revision = GetRevision(revision.FirstParentId)!;
        }

        do
        {
            GitRevision? prevRev = GetRevision(revision.FirstParentId);
            if (prevRev == null)
            {
                break;
            }

            revision = prevRev;
        }
        while (!revision.Refs.Any(r => r.IsHead || r.IsRemote) && GetRevisionChildren(revision.ObjectId).Count == 1);

        SetSelectedRevision(revision.ObjectId, toggleSelection: false, updateNavigationHistory: false);
        foreach (GitRevision selectedRevision in revisions.Take(Math.Max(1, revisions.Count - 1)))
        {
            SetSelectedRevision(selectedRevision.ObjectId, toggleSelection: true, updateNavigationHistory: false);
        }
    }

    private void GoToMergeBase()
    {
        // Artificial commits are replaced with HEAD
        // If only one revision is selected, compare to HEAD
        // => Fill with HEAD to if less than two normal revisions (it is OK to compare HEAD HEAD)
        List<ObjectId> revisions = [.. GetSelectedRevisions().Select(i => i.ObjectId).Where(i => !i.IsArtificial)];
        bool hasArtificial = GetSelectedRevisions().Any(i => i.IsArtificial);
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

        ExecutionResult result = UICommands.Module.GitExecutable.Execute(args, throwOnErrorExit: false);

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
    {
        GitRevision? r = LatestSelectedRevision;
        if (r is not null)
        {
            IReadOnlyList<ObjectId> children = GetRevisionChildren(r.ObjectId);

            if (_parentChildNavigationHistory.HasPreviousChild)
            {
                _parentChildNavigationHistory.NavigateToPreviousChild(r.ObjectId);
            }
            else if (children.Any())
            {
                _parentChildNavigationHistory.NavigateToChild(r.ObjectId, children[0]);
            }
        }
    }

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
            MessageBoxes.Show(this, _noRevisionFoundError.Text, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
    }

    internal void SetFilterShortcutKeys(FilterToolBar filterBar)
    {
        filterBar.SetShortcutKeys(SetShortcutString);
    }

    internal void SetShortcutKeys()
    {
        SetShortcutString(fixupCommitToolStripMenuItem, Command.CreateFixupCommit);
        SetShortcutString(squashCommitToolStripMenuItem, Command.CreateSquashCommit);
        SetShortcutString(amendCommitToolStripMenuItem, Command.CreateAmendCommit);
        SetShortcutString(selectAsBaseToolStripMenuItem, Command.SelectAsBaseToCompare);
        SetShortcutString(openCommitsWithDiffToolMenuItem, Command.OpenCommitsWithDifftool);
        SetShortcutString(compareToBaseToolStripMenuItem, Command.CompareToBase);
        SetShortcutString(compareToWorkingDirectoryMenuItem, Command.CompareToWorkingDirectory);
        SetShortcutString(compareSelectedCommitsMenuItem, Command.CompareSelectedCommits);
        SetShortcutString(commitToolStripMenuItem, FormBrowse.Command.Commit);
    }

    private void SetShortcutString(ToolStripMenuItem item, Command command)
    {
        item.ShortcutKeyDisplayString = GetShortcutKeyDisplayString(command);
    }

    private void SetShortcutString(ToolStripMenuItem item, FormBrowse.Command command)
    {
        item.ShortcutKeyDisplayString = GetHotkeys(FormBrowse.HotkeySettingsName).GetShortcutDisplay(command);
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
        GitRevision? headCommit = GetSelectedRevisionOrDefault();
        if (headCommit is null)
        {
            return;
        }

        using FormCompareToBranch form = new(UICommands, headCommit.ObjectId);
        if (form.ShowDialog(ParentForm) == DialogResult.OK)
        {
            Validates.NotNull(form.BranchName);
            ObjectId baseCommit = Module.RevParse(form.BranchName);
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
        if (string.IsNullOrWhiteSpace(CurrentBranch.Value) || CurrentCheckout.IsZero)
        {
            MessageBoxes.Show(this, "No branch is currently selected", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        GitRevision? baseCommit = GetSelectedRevisionOrDefault();
        if (baseCommit is null)
        {
            return;
        }

        ShowFormDiff(baseCommit.ObjectId, CurrentCheckout, baseCommit.Subject, CurrentBranch.Value);
    }

    private void selectAsBaseToolStripMenuItem_Click(object sender, EventArgs e)
    {
        _baseCommitToCompare = GetSelectedRevisionOrDefault();
        compareToBaseToolStripMenuItem.Enabled = _baseCommitToCompare is not null;
    }

    private void compareToBaseToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (_baseCommitToCompare is null)
        {
            MessageBoxes.Show(this, _baseForCompareNotSelectedError.Text, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        GitRevision? headCommit = GetSelectedRevisionOrDefault();
        if (headCommit is null)
        {
            return;
        }

        ShowFormDiff(_baseCommitToCompare.ObjectId, headCommit.ObjectId, _baseCommitToCompare.Subject, headCommit.Subject);
    }

    private void compareToWorkingDirectoryMenuItem_Click(object sender, EventArgs e)
    {
        GitRevision? baseCommit = GetSelectedRevisionOrDefault();
        if (baseCommit is null)
        {
            return;
        }

        if (baseCommit.ObjectId == ObjectId.WorkTreeId)
        {
            MessageBoxes.Show(this, "Cannot diff working directory to itself", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            MessageBoxes.Show(this, "You must have two commits selected to compare", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void diffSelectedCommitsMenuItem_Click(object? sender, EventArgs e)
    {
        ToolStripMenuItem? item = sender as ToolStripMenuItem;
        if (item?.DropDownItems != null)
        {
            // "main menu" clicked, cancel dropdown manually, invoke default difftool
            item.HideDropDown();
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

    private void getHelpOnHowToUseTheseFeaturesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(
            UserManual.UserManual.UrlFor("modify_history", "using-autosquash-rebase-feature"));
    }

    private void openBuildReportToolStripMenuItem_Click(object sender, EventArgs e)
    {
        OpenBuildReport(GetSelectedRevisionOrDefault());
    }

    private void OpenBuildReport(GitRevision? revision)
    {
        if (string.IsNullOrWhiteSpace(revision?.BuildStatus?.Url))
        {
            return;
        }

        OsShellUtil.OpenUrlInDefaultBrowser(revision.BuildStatus.Url);
    }

    private void openPullRequestPageStripMenuItem_Click(object sender, EventArgs e)
    {
        GitRevision? revision = GetSelectedRevisionOrDefault();
        if (string.IsNullOrWhiteSpace(revision?.BuildStatus?.PullRequestUrl))
        {
            return;
        }

        OsShellUtil.OpenUrlInDefaultBrowser(revision.BuildStatus.PullRequestUrl);
    }

    private void editCommitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LaunchRebase("e");
    }

    private void rewordCommitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LaunchRebase("r");
    }

    private void LaunchRebase(string command)
    {
        if (LatestSelectedRevision is null)
        {
            return;
        }

        string rebaseCmd = Commands.Rebase(new Commands.RebaseOptions()
        {
            BranchName = GetActualRevision(LatestSelectedRevision)?.FirstParentId is { IsZero: false } fid ? fid.ToString() : null,
            Interactive = true,
            AutoStash = true,
            SupportRebaseMerges = Module.GitVersion.SupportRebaseMerges
        });

        using FormProcess formProcess = new(UICommands, arguments: rebaseCmd, Module.WorkingDir, input: null, useDialogSettings: true);

        const string envVarNameGitSequenceEditor = "GIT_SEQUENCE_EDITOR";
        formProcess.ProcessEnvVariables.Add(envVarNameGitSequenceEditor, string.Format("sed -i -re '0,/pick/s//{0}/'", command));
        formProcess.ProcessEnvVariables.ForwardEnvironmentVariableToWsl(Module.WorkingDir, envVarNameGitSequenceEditor);

        formProcess.ShowDialog(ParentForm);
        PerformRefreshRevisions();
        ArtificialChanged?.Invoke(this, EventArgs.Empty);
    }

    #region Drag/drop patch files on revision grid

    private void OnGridViewDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is Array fileNameArray)
        {
            FindForm()?.ForceActivate();

            if (fileNameArray.Length > 10)
            {
                // Some users need to be protected against themselves!
                MessageBoxes.Show(this, _droppingFilesBlocked.Text, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            foreach (object fileNameObject in fileNameArray)
            {
                string? fileName = fileNameObject as string;

                if (!string.IsNullOrEmpty(fileName) && fileName.EndsWith(".patch", StringComparison.InvariantCultureIgnoreCase))
                {
                    // Start apply patch dialog for each dropped patch file...
                    UICommands.StartApplyPatchDialog(ParentForm, fileName);
                }
            }
        }
    }

    private static void OnGridViewDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is Array fileNameArray)
        {
            foreach (object fileNameObject in fileNameArray)
            {
                string? fileName = fileNameObject as string;

                if (!string.IsNullOrEmpty(fileName) && fileName.EndsWith(".patch", StringComparison.InvariantCultureIgnoreCase))
                {
                    // Allow drop (copy, not move) patch files
                    e.Effect = DragDropEffects.Copy;
                }
                else
                {
                    // When a non-patch file is dragged, do not allow it
                    e.Effect = DragDropEffects.None;
                    return;
                }
            }
        }
    }

    #endregion

    #region Hotkey commands

    protected override bool ExecuteCommand(int cmd)
    {
        switch ((Command)cmd)
        {
            case Command.ToggleRevisionGraph: ToggleRevisionGraphColumn(); break;
            case Command.RevisionFilter: ShowRevisionFilterDialog(); break;
            case Command.ResetRevisionFilter: ResetAllFiltersAndRefresh(); break;
            case Command.ResetRevisionPathFilter: SetAndApplyPathFilter(""); break;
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
            case Command.ToggleBetweenArtificialAndHeadCommits: ToggleBetweenArtificialAndHeadCommits(); break;
            case Command.SelectCurrentRevision:
                if (!SetSelectedRevision(CurrentCheckout))
                {
                    MessageBoxes.RevisionFilteredInGrid(this, CurrentCheckout);
                }

                break;
            case Command.GoToCommit: MenuCommands.GotoCommitExecute(); break;
            case Command.GoToParent: goToParentToolStripMenuItem_Click(); break;
            case Command.GoToFirstParent: GoToFirstParent(); break;
            case Command.GoToLastParent: GoToLastParent(); break;
            case Command.SelectNextForkPointAsDiffBase: SelectNextForkPointAsDiffBase(); break;
            case Command.GoToMergeBase: GoToMergeBase(); break;
            case Command.GoToChild: goToChildToolStripMenuItem_Click(); break;
            case Command.ToggleHighlightSelectedBranch: HighlightSelectedBranch(); break;
            case Command.NextQuickSearch: _quickSearchProvider.NextResult(down: true); break;
            case Command.PrevQuickSearch: _quickSearchProvider.NextResult(down: false); break;
            case Command.NavigateBackward:
            case Command.NavigateBackward_AlternativeHotkey: NavigateBackward(); break;
            case Command.NavigateForward:
            case Command.NavigateForward_AlternativeHotkey: NavigateForward(); break;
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

    #endregion

    #region IRevisionGridInfo

    IReadOnlyList<GitRevision> IRevisionGridInfo.GetSelectedRevisions()
        => GetSelectedRevisions();

    ObjectId IRevisionGridInfo.CurrentCheckout => CurrentCheckout;

    string IRevisionGridInfo.GetCurrentBranch() => CurrentBranch.Value;

    #endregion

    bool ICheckRefs.Contains(ObjectId objectId) => _gridView.Contains(objectId);

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor
    {
        private readonly RevisionGridControl _revisionGridControl;

        public TestAccessor(RevisionGridControl revisionGridControl)
        {
            _revisionGridControl = revisionGridControl;
        }

        public int VisibleRevisionCount => _revisionGridControl._gridView.RowCount;

        public bool IsDataLoadComplete =>
            _revisionGridControl._gridView.IsDataLoadComplete;

        public bool IsRefreshingRevisions
        {
            get => _revisionGridControl._isRefreshingRevisions;
            set => _revisionGridControl._isRefreshingRevisions = value;
        }

        public RevisionGridToolTipProvider ToolTipProvider => _revisionGridControl._toolTipProvider;

        public void ClearSelection()
        {
            _revisionGridControl._gridView.ClearSelection();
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
