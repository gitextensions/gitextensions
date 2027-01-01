using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitExtUtils.GitUI.Theming;
using GitUI.Theming;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUIPluginInterfaces;
using Windows.Win32;
using Windows.Win32.UI.Controls;

namespace GitUI.UserControls.RevisionGrid;

public sealed partial class RevisionDataGridView : DataGridView
{
    private enum RedrawMode
    {
        NoRedrawNeeded,
        RedrawOnly,
        RedrawWithClear,
    }

    private const int BackgroundThreadUpdatePeriod = 25;
    private const int MouseWheelDeltaTimeout = 1500; // Mouse wheel idle time in milliseconds after which unconsumed wheel delta will be dropped.
    private const int RowCountUpdateCoolDown = 300;

    private static readonly AccessibleDataGridViewTextBoxCell _accessibleDataGridViewTextBoxCell = new();

    private readonly SolidBrush _rowBackgroundBrush;
    private readonly SolidBrush _alternatingRowBackgroundBrush;
    private readonly SolidBrush _authoredHighlightBrush;
    private readonly SolidBrush _inactiveSelectionHighlightBrush;

    private readonly BackgroundUpdater _rowCountUpdater;
    private readonly BackgroundUpdater _visibleRowRangeUpdater;
    private readonly List<ColumnProvider> _columnProviders = [];
    private readonly TaskManager _taskManager = ThreadHelper.CreateTaskManager();
    private readonly CancellationTokenSequence _updateVisibleRowRangeSequence = new();

    internal RevisionGraph _revisionGraph = new();

    // Set while loading the revisions and data grid, see also ToBeSelectedObjectIds.
    private Lazy<IList<int>> _toBeSelectedGraphIndexesCache;
    private int _loadedToBeSelectedRevisionsCount = 0;

    // Identifies the current data load, incremented by MarkAsDataLoading() and MarkAsDataLoadingCancelled().
    // A load can be cancelled and superseded by a newer one (e.g. when the repository is switched
    // while the grid is still loading), so the completion of a load must be ignored unless it is
    // still the current one - otherwise the grid would be reported as loaded while it is not.
    private int _dataLoadId;

    private int _backgroundScrollTo;
    private long _lastMouseWheelTickCount; // Timestamp of the last vertical scroll via mouse wheel.
    private int _mouseWheelDeltaRemainder; // Corresponds to unconsumed scroll distance while scrolling via mouse wheel, see OnMouseWheel().
    private int _rowHeight; // Height of elements in the cache. Is equal to the control's row height.

    private VisibleRowRange _visibleRowRange;

    private Font _normalFont;
    private Font _boldFont;
    private Font _monospaceFont;

    private bool _revisionGraphDrawNonRelativesTextGray;
    private bool _highlightAuthoredRevisions;
    private bool _revisionGraphDrawAlternateBackColor;
    private Color _relativeNonSelectedSubjectColor;
    private Color _nonRelativeNonSelectedSubjectColor;
    private Color _nonRelativeSelectedSubjectColor;
    private Color _nonRelativeNonSelectedBodyColor;
    private Color _relativeSelectedBodyColor;
    private Color _nonRelativeSelectedBodyColor;

    /// <summary>
    /// Force refresh the gridview, set when revision graph is changed while loading revisions.
    /// </summary>
    private RedrawMode _redrawMode;

    /// <summary>
    /// Indicates whether 'interesting' rows in the data grid is currently being loaded.
    ///
    /// The property is set to true when all revisions have been read (including
    /// artificial commits that are inserted before HEAD) and the data grid rows for
    /// selected revisions have been loaded.
    ///
    /// Revisions are handled directly when git-log delivers them.
    /// All revisions are always saved.
    ///
    /// GridRows are loaded when needed, starting when revisions are loaded.
    /// If the top revision is selected then only the first rows need to be loaded.
    /// If one of the bottom rows are selected, all rows must be loaded.
    /// (https://github.com/gitextensions/gitextensions/wiki/Revision-Graph#revisiongraphrow describes this some.)
    /// So all grid rows are not forced to be loaded.
    /// The code now forces loading more rows to be able to select them.
    ///
    /// This property is intended to be used by tests.
    /// </summary>
    public bool IsDataLoadComplete { get; private set; } = true;

    public bool UpdatingVisibleRows { get; private set; }

    // _toBeSelectedGraphIndexesCache is init in Clear()
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
    public RevisionDataGridView()
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
    {
        InitFonts();

        _rowCountUpdater = new BackgroundUpdater(_taskManager, UpdateRowCountAsync, RowCountUpdateCoolDown);
        _visibleRowRangeUpdater = new BackgroundUpdater(_taskManager, UpdateVisibleRowRangeInternalAsync, BackgroundThreadUpdatePeriod);

        InitializeComponent();
        DoubleBuffered = true;

        _rowBackgroundBrush = new SolidBrush(AppColor.PanelBackground.GetThemeColor());
        _alternatingRowBackgroundBrush = new SolidBrush(_rowBackgroundBrush.Color.MakeDarkerBy(Application.IsDarkModeEnabled ? -0.018 : 0.025));
        _authoredHighlightBrush = new SolidBrush(AppColor.AuthoredHighlight.GetThemeColor());
        _inactiveSelectionHighlightBrush = new SolidBrush(AppColor.InactiveSelectionHighlight.GetThemeColor());

        // subject/body colors are hardcoded to be correct relative each other,
        // subject color should be emphasied compared to body, selected vs unselected etc.

        // relativeNonSelectedSubject: SystemColors.ControlText
        _relativeNonSelectedSubjectColor = Application.IsDarkModeEnabled
            ? SystemColors.ControlText
            : SystemColors.HighlightText;
        _nonRelativeNonSelectedSubjectColor = Application.IsDarkModeEnabled
            ? Color.FromArgb(192, 192, 192) // de-emphasised light grey on dark background
            : SystemColors.GrayText;
        _nonRelativeSelectedSubjectColor = Application.IsDarkModeEnabled
            ? Color.FromArgb(235, 235, 215) // near-white with warm tint on blue selection
            : Color.FromArgb(188, 188, 188);

        // relativeNonSelectedBody: SystemColors.GrayText
        _relativeSelectedBodyColor = Application.IsDarkModeEnabled
            ? Color.FromArgb(170, 170, 150) // warm mid-grey on blue selection
            : Color.FromArgb(188, 188, 188); // same as _nonRelativeSelectedSubjectColor
        _nonRelativeNonSelectedBodyColor = Application.IsDarkModeEnabled
            ? Color.FromArgb(130, 130, 130) // darker grey than subject, further de-emphasised
            : Color.FromArgb(152, 152, 152);
        _nonRelativeSelectedBodyColor = Application.IsDarkModeEnabled
            ? Color.FromArgb(170, 170, 150) // same as relativeSelectedBody — consistent on selection
            : Color.FromArgb(161, 161, 161);

        UpdateRowHeight();

        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        ColumnWidthChanged += (s, e) =>
        {
            if (e.Column.Tag is ColumnProvider provider)
            {
                provider.OnColumnWidthChanged(e);
            }
        };

        Scroll += (_, _) => UpdateVisibleRowRange();
        Resize += (_, _) => UpdateVisibleRowRange();
        GotFocus += (_, _) => InvalidateSelectedRows();
        LostFocus += (_, _) => InvalidateSelectedRows();

        CellPainting += OnCellPainting;
        CellFormatting += (_, e) =>
        {
            if (Columns[e.ColumnIndex].Tag is ColumnProvider provider)
            {
                GitRevision? revision = GetRevision(e.RowIndex);
                if (revision is not null)
                {
                    provider.OnCellFormatting(e, revision);
                }
            }
        };

        VirtualMode = true;
        Clear();

        return;

        void InitializeComponent()
        {
            ((ISupportInitialize)this).BeginInit();
            SuspendLayout();
            AllowUserToAddRows = false;
            AllowUserToDeleteRows = false;
            BackgroundColor = AppColor.PanelBackground.GetThemeColor();
            CellBorderStyle = DataGridViewCellBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = DataGridViewContentAlignment.MiddleLeft,
                BackColor = AppColor.PanelBackground.GetThemeColor(),
                ForeColor = SystemColors.ControlText,
                SelectionBackColor = SystemColors.Highlight,
                SelectionForeColor = SystemColors.HighlightText,
                WrapMode = DataGridViewTriState.False
            };
            Dock = DockStyle.Fill;
            GridColor = AppColor.PanelBackground.GetThemeColor();
            ReadOnly = true;
            RowHeadersVisible = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            StandardTab = true;
            ((ISupportInitialize)this).EndInit();
            ResumeLayout(false);
        }

        void InvalidateSelectedRows()
        {
            for (int index = 0; index < SelectedRows.Count; ++index)
            {
                InvalidateRow(SelectedRows[index].Index);
            }
        }
    }

    internal void CancelBackgroundTasks()
    {
        _columnProviders.Clear();
        _backgroundScrollTo = -1;
        _updateVisibleRowRangeSequence.CancelCurrent();
        _taskManager.JoinPendingOperations();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelBackgroundTasks();
        }

        base.Dispose(disposing);
    }

    internal AuthorRevisionHighlighting? AuthorHighlighting { get; set; }

    // Contains the object Id's that will be selected as soon as all of them have been loaded.
    // The object Id's are in the order in which they were originally selected.
    public IReadOnlyList<ObjectId> ToBeSelectedObjectIds { get; set; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public IReadOnlyList<ObjectId>? SelectedObjectIds
    {
        get
        {
            if (SelectedRows.Count == 0)
            {
                return null;
            }

            ObjectId[] data = new ObjectId[SelectedRows.Count];

            for (int i = 0; i < SelectedRows.Count; i++)
            {
                RevisionGraphRevision? row = _revisionGraph.GetNodeForRow(SelectedRows[i].Index);

                if (row?.GitRevision is not null)
                {
                    // NOTE returned collection has reverse order of SelectedRows
                    data[SelectedRows.Count - 1 - i] = row.GitRevision.ObjectId;
                }
            }

            return data;
        }
    }

    internal FrozenDictionary<string, Color> RemoteColors { get; set; } = FrozenDictionary<string, Color>.Empty;

    internal void AddColumn(ColumnProvider columnProvider)
    {
        _columnProviders.Add(columnProvider);

        columnProvider.Column.Tag = columnProvider;
        columnProvider.Column.CellTemplate = _accessibleDataGridViewTextBoxCell;

        Columns.Add(columnProvider.Column);
    }

    private Color GetForeground(bool isSelected, bool isFocused, bool isNonRelativeGray)
        => (isNonRelativeGray, isSelectedAndFocused: isSelected && isFocused) switch
        {
            // Unselected revisions of the currently checked out branch and all revisions reachable from HEAD
            (isNonRelativeGray: false, isSelectedAndFocused: false) => SystemColors.ControlText,

            // Selected revisions of the currently checked out branch and all revisions reachable from HEAD
            (isNonRelativeGray: false, isSelectedAndFocused: true) => _relativeNonSelectedSubjectColor,

            // All revisions not reachable from HEAD, revisions aren't selected
            (isNonRelativeGray: true, isSelectedAndFocused: false) => _nonRelativeNonSelectedSubjectColor,

            // (isNonRelativeGray: true, isSelected: true)
            _ => _nonRelativeSelectedSubjectColor
        };

    private Color GetCommitBodyForeground(bool isSelected, bool isNonRelativeGray)
        => (isNonRelativeGray, isSelected) switch
        {
            // Unselected revisions of the currently checked out branch and all revisions reachable from HEAD
            (isNonRelativeGray: false, isSelected: false) => SystemColors.GrayText,

            // Selected revisions of the currently checked out branch and all revisions reachable from HEAD
            (isNonRelativeGray: false, isSelected: true) => _relativeSelectedBodyColor,

            // All revisions not reachable from HEAD, revisions aren't selected
            (isNonRelativeGray: true, isSelected: false) => _nonRelativeNonSelectedBodyColor,

            // (isNonRelativeGray: true, isSelected: true)
            _ => _nonRelativeSelectedBodyColor
        };

    private Brush GetBackground(bool isSelected, bool isFocused, int rowIndex, GitRevision? revision)
    {
        if (isSelected)
        {
            return isFocused ? SystemBrushes.Highlight : _inactiveSelectionHighlightBrush;
        }

        if (_highlightAuthoredRevisions && revision?.IsArtificial is false && AuthorHighlighting?.IsHighlighted(revision) is true)
        {
            return _authoredHighlightBrush;
        }

        if (_revisionGraphDrawAlternateBackColor && rowIndex % 2 == 0)
        {
            return _alternatingRowBackgroundBrush;
        }

        return _rowBackgroundBrush;
    }

    private CellStyle? _cellStyle = null;
    private GitRevision? _revision = null;
    private bool _isSelected = false;
    private bool _isFocused = false;

    private void OnCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        DebugHelpers.Assert(_rowHeight != 0, "_rowHeight != 0");

        if (e.RowIndex < 0 ||
            e.RowIndex >= RowCount ||
            !e.State.HasFlag(DataGridViewElementStates.Visible))
        {
            return;
        }

        GitRevision? revision = GetRevision(e.RowIndex);
        bool isSelected = e.State.HasFlag(DataGridViewElementStates.Selected);
        if (revision != _revision || _isSelected != isSelected || _isFocused != Focused)
        {
            _revision = revision;
            _isSelected = isSelected;
            _isFocused = Focused;
            if (_revision is null)
            {
                _cellStyle = null;

                return;
            }

            Brush backBrush = GetBackground(_isSelected, _isFocused, e.RowIndex, _revision);
            bool isNonRelativeGray = _revisionGraphDrawNonRelativesTextGray && !RowIsRelative(e.RowIndex);
            Color foreColor = GetForeground(_isSelected, _isFocused, isNonRelativeGray);
            Color commitBodyForeColor = GetCommitBodyForeground(_isSelected, isNonRelativeGray);
            _cellStyle = new(backBrush, foreColor, commitBodyForeColor, _normalFont, _boldFont, _monospaceFont, RemoteColors);
        }

        if (_cellStyle is null)
        {
            e.Handled = false;
            return;
        }

        e.Graphics!.FillRectangle(_cellStyle.Value.BackBrush, e.CellBounds);

        e.Handled = true;

        if (Columns[e.ColumnIndex].Tag is ColumnProvider provider)
        {
            provider.OnCellPainting(e, _revision!, _rowHeight, _cellStyle.Value);
        }
    }

    /// <summary>
    /// Add revisions from the git log to the graph, including segments to parents.
    /// Update visible rows if needed.
    /// </summary>
    /// <param name="revisions">The revisions to add.</param>
    public void AddRange(IEnumerable<GitRevision> revisions)
    {
        foreach (GitRevision revision in revisions)
        {
            if (_revisionGraph.Add(revision))
            {
                _redrawMode = RedrawMode.RedrawWithClear;
            }

            if (ToBeSelectedObjectIds.Contains(revision.ObjectId))
            {
                ++_loadedToBeSelectedRevisionsCount;
            }
        }

        TriggerRowCountUpdate();
    }

    /// <summary>
    /// Insert workTree and index revisions to the graph, offset existing revisions.
    /// </summary>
    /// <param name="workTreeRev">The workTree revision to add.</param>
    /// <param name="indexRev">The index revision to add.</param>
    /// <param name="parents">Parent ids for the revision to find (and insert before).</param>
    public void Insert(GitRevision workTreeRev, GitRevision indexRev, IReadOnlyList<ObjectId> parents)
    {
        if (_loadedToBeSelectedRevisionsCount == 0
            && ToBeSelectedObjectIds.Count == 0
            && SelectedRows?.Count is > 0)
        {
            // (GraphIndex) selection in grid was 'premature'
            ToBeSelectedObjectIds = SelectedObjectIds ?? [];
            _loadedToBeSelectedRevisionsCount = ToBeSelectedObjectIds.Count;
            ResetGraphIndices();
        }

        // Insert at matching parent.
        if (_revisionGraph.Insert(workTreeRev, indexRev, parents))
        {
            _redrawMode = RedrawMode.RedrawWithClear;
        }

        if (ToBeSelectedObjectIds.Contains(workTreeRev.ObjectId))
        {
            ++_loadedToBeSelectedRevisionsCount;
        }

        if (ToBeSelectedObjectIds.Contains(indexRev.ObjectId))
        {
            ++_loadedToBeSelectedRevisionsCount;
        }

        TriggerRowCountUpdate();
    }

    public void Clear()
    {
        ThreadHelper.AssertOnUIThread();

        _updateVisibleRowRangeSequence.CancelCurrent();
        _backgroundScrollTo = -1;
        _redrawMode = RedrawMode.NoRedrawNeeded;
        _visibleRowRange = new VisibleRowRange(fromIndex: 0, count: 0);

        // Set rowcount to 0 first, to ensure it is not possible to select or redraw, since we are about to delete the data
        SetRowCount(0);
        _revisionGraph.Clear();
        ClearToBeSelected();

        // The graphdata is stored in one of the columnproviders, clear this last
        foreach (ColumnProvider columnProvider in _columnProviders)
        {
            columnProvider.Clear();
        }

        // Reload settings that will be used during drawing.
        // Theme related settings are only loaded at startup.
        _revisionGraphDrawNonRelativesTextGray = AppSettings.RevisionGraphDrawNonRelativesTextGray;

        _highlightAuthoredRevisions = AppSettings.HighlightAuthoredRevisions;
        _revisionGraphDrawAlternateBackColor = AppSettings.RevisionGraphDrawAlternateBackColor;

        // Redraw
        Invalidate(invalidateChildren: true);
    }

    public void ClearToBeSelected()
    {
        _loadedToBeSelectedRevisionsCount = 0;
        ToBeSelectedObjectIds = [];
        ResetGraphIndices();
    }

    public void EnsureRowVisible(int row)
    {
        int countVisible = DisplayedRowCount(includePartialRow: false);
        int firstVisible = FirstDisplayedScrollingRowIndex;
        if (row >= 0 && (row < firstVisible || firstVisible + countVisible <= row))
        {
            FirstDisplayedScrollingRowIndex = row;
        }
    }

    /// <summary>
    /// Returns if any of the to-be-selected was found in the loaded revisions but are not yet selected.
    /// </summary>
    public bool PendingToBeSelected => _loadedToBeSelectedRevisionsCount > 0;

    /// <summary>
    /// Set the first objectid in the parent list that is found in loaded revisions
    /// as the to-be-selected objectid in the grid.
    /// </summary>
    /// <param name="parents">List with parents to the objectid initially intended to be selected.</param>
    public void SetToBeSelectedFromParents(IEnumerable<ObjectId>? parents)
    {
        if (parents is null)
        {
            return;
        }

        foreach (ObjectId parentId in parents)
        {
            if (_revisionGraph.TryGetRowIndex(parentId, out int _))
            {
                ToBeSelectedObjectIds = new ObjectId[] { parentId };
                _loadedToBeSelectedRevisionsCount = ToBeSelectedObjectIds.Count;
                break;
            }
        }
    }

    /// <summary>
    ///  Completes the data load identified by <paramref name="dataLoadId"/>, selecting and scrolling to the
    ///  revisions which were requested to be selected.
    /// </summary>
    /// <param name="dataLoadId">
    ///  The id returned by the <see cref="MarkAsDataLoading"/> call which started the load.
    ///  The call is ignored if the load has meanwhile been superseded by a newer one.
    /// </param>
    public void LoadingCompleted(int dataLoadId)
    {
        if (dataLoadId != _dataLoadId)
        {
            // This load has been cancelled and superseded by a newer one, which owns the grid now.
            return;
        }

        if (_loadedToBeSelectedRevisionsCount < ToBeSelectedObjectIds.Count)
        {
            // All expected revisions not found, settle with partial (empty) match
            _loadedToBeSelectedRevisionsCount = ToBeSelectedObjectIds.Count;
        }

        _revisionGraph.LoadingCompleted();
        if (_revisionGraph.Count == 0)
        {
            MarkAsDataLoadingComplete(dataLoadId);
            return;
        }

        // Rows have not been selected yet
        this.InvokeAndForget(async () =>
        {
            if (dataLoadId != _dataLoadId)
            {
                return;
            }

            SetRowCountAndSelectRowsIfReady();

            if (_toBeSelectedGraphIndexesCache.Value.Count == 0)
            {
                // Nothing to select or interrupted
                LoadingFinishedWithRevisions();
                return;
            }

            int rowCount;

            // Wait for the periodic background thread to load the first selected grid row, stop if aborted
            int firstGraphIndex = _toBeSelectedGraphIndexesCache.Value[0];
            do
            {
                rowCount = RowCount;
                if (firstGraphIndex < rowCount)
                {
                    break;
                }

                // Scroll to currently last loaded row
                SetRowCount(rowCount);
                EnsureRowVisible(rowCount - 1);

                // Wait for background thread to load grid rows
                await Task.Delay(BackgroundThreadUpdatePeriod);

                if (dataLoadId != _dataLoadId)
                {
                    // Superseded while waiting, the rows belong to the newer load
                    return;
                }
            }
            while (_loadedToBeSelectedRevisionsCount > 0);

            // Scroll to first selected only if selection is not changed
            if (firstGraphIndex >= 0 && firstGraphIndex < rowCount && Rows[firstGraphIndex].Selected)
            {
                EnsureRowVisible(firstGraphIndex);
            }

            LoadingFinishedWithRevisions();
        });

        return;

        void LoadingFinishedWithRevisions()
        {
            if (dataLoadId != _dataLoadId)
            {
                return;
            }

            // As fallback, select the first shown real commit or the first row (which exists here)
            if (SelectedRows.Count == 0)
            {
                int index = GetFallbackRowIndexToSelect();
                Rows[index].Selected = true;
                CurrentCell = Rows[index].Cells[1];
                EnsureRowVisible(index);
            }

            MarkAsDataLoadingComplete(dataLoadId);
        }

        int GetFallbackRowIndexToSelect()
        {
            for (int index = 0; index < _revisionGraph.Count; ++index)
            {
                if (_revisionGraph.GetNodeForRow(index)?.GitRevision?.IsArtificial is false)
                {
                    return index;
                }
            }

            return 0;
        }
    }

    /// <summary>
    ///  Marks the data load identified by <paramref name="dataLoadId"/> as complete.
    /// </summary>
    /// <param name="dataLoadId">
    ///  The id returned by the <see cref="MarkAsDataLoading"/> call which started the load.
    ///  The call is ignored if the load has meanwhile been cancelled or superseded by a newer one.
    /// </param>
    public void MarkAsDataLoadingComplete(int dataLoadId)
    {
        if (dataLoadId != _dataLoadId)
        {
            // A completion which was still in flight when its load was cancelled must not mark the newer load as complete.
            return;
        }

        DebugHelpers.Assert(!IsDataLoadComplete, "The grid is already marked as 'data load complete'.");
        IsDataLoadComplete = true;
    }

    /// <summary>
    ///  Marks the grid as no longer loading data because the current load, if any, has been cancelled.
    /// </summary>
    /// <remarks>
    ///  A cancelled load never signals its completion, so this has to be done on its behalf.
    ///  Its id is invalidated, so that a completion which is still in flight is ignored.
    /// </remarks>
    public void MarkAsDataLoadingCancelled()
    {
        ++_dataLoadId;
        IsDataLoadComplete = true;
    }

    /// <summary>
    ///  Marks the grid as loading data, superseding any load which may still be in progress.
    /// </summary>
    /// <returns>The id identifying this load, to be passed to <see cref="LoadingCompleted"/>.</returns>
    public int MarkAsDataLoading()
    {
        IsDataLoadComplete = false;
        return ++_dataLoadId;
    }

    /// <summary>
    /// Checks whether the given hash is present in the graph.
    /// </summary>
    /// <param name="objectId">The hash to find.</param>
    /// <returns><see langword="true"/>, if the given hash if found; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="objectId"/> is <see langword="null"/>.</exception>
    public bool Contains(ObjectId objectId) => _revisionGraph.Contains(objectId);

    public bool RowIsRelative(int rowIndex)
    {
        return _revisionGraph.IsRowRelative(rowIndex);
    }

    public GitRevision? GetRevision(int rowIndex)
    {
        return _revisionGraph.GetNodeForRow(rowIndex)?.GitRevision;
    }

    private void SetRowCount(int count)
    {
        if (InvokeRequired)
        {
            // DO NOT INVOKE! The RowCount is fixed at other strategic points in time.
            // -Doing this in synch can lock up the application
            // -Doing this async causes the scroll bar to flicker and eats performance
            // -At first I was concerned that returning might lead to some cases where
            //  we have more items in the list than we're showing, but I'm pretty sure
            //  when we're done processing we'll update with the final count, so the
            //  problem will only be temporary, and not able to distinguish it from
            //  just git giving us data slowly.
            ////Invoke(new MethodInvoker(delegate { setRowCount(count); }));
            return;
        }

        UpdatingVisibleRows = true;

        try
        {
            if (CurrentCell is null)
            {
                RowCount = count;
                CurrentCell = null;
            }
            else
            {
                RowCount = count;
            }
        }
        finally
        {
            UpdatingVisibleRows = false;
            UpdateVisibleRowRange();
        }
    }

    /// <summary>
    /// Reset the calculated indices.
    /// </summary>
    private void ResetGraphIndices()
    {
        _toBeSelectedGraphIndexesCache = new Lazy<IList<int>>(CalculateGraphIndices);
        return;

        // Get the revision graph row indexes for the ToBeSelectedObjectIds.
        // (In filtering situations, all previous commits may no longer be in the grid).
        IList<int> CalculateGraphIndices()
        {
            List<int> toBeSelectedGraphIndexes = [];
            foreach (ObjectId objectId in ToBeSelectedObjectIds)
            {
                if (_revisionGraph.TryGetRowIndex(objectId, out int rowIndexToBeSelected))
                {
                    toBeSelectedGraphIndexes.Add(rowIndexToBeSelected);
                }
            }

            return toBeSelectedGraphIndexes;
        }
    }

    private void SelectRowsIfReady(int rowCount)
    {
        // Wait till we have all the row indexes to be selected
        if (_loadedToBeSelectedRevisionsCount == 0
            || _loadedToBeSelectedRevisionsCount < ToBeSelectedObjectIds.Count)
        {
            return;
        }

        // All grid rows must be loaded before they are shown
        if (_toBeSelectedGraphIndexesCache.Value.Any(i => i > rowCount - 1))
        {
            return;
        }

        // If updating selection, clear is required first
        ClearSelection();
        bool first = true;
        foreach (int index in _toBeSelectedGraphIndexesCache.Value)
        {
            Rows[index].Selected = true;

            if (first)
            {
                first = false;
                CurrentCell = Rows[index].Cells[Math.Min(1, Rows[index].Cells.Count - 1)];
            }
        }

        // The to-be-selected are handled. Prevent from selecting them again.
        ClearToBeSelected();
    }

    private void SetRowCountAndSelectRowsIfReady()
    {
        int rowCount = _revisionGraph.Count;
        if (RowCount < rowCount)
        {
            SetRowCount(rowCount);
            SelectRowsIfReady(rowCount);
        }
    }

    private void TriggerRowCountUpdate()
    {
        _rowCountUpdater.ScheduleExecution();
    }

    private async Task UpdateRowCountAsync()
    {
        await _taskManager.JoinableTaskFactory.SwitchToMainThreadAsync();
        SetRowCountAndSelectRowsIfReady();
    }

    private void UpdateVisibleRowRange()
    {
        if (LicenseManager.UsageMode == LicenseUsageMode.Designtime)
        {
            // TODO: Switch to IsDesignMode? See Github discussion in #8809
            // Don't run background operations in the designer.
            return;
        }

        if (_redrawMode == RedrawMode.RedrawWithClear)
        {
            // Always set _backgroundScrollTo in order to stop the background thread
            _backgroundScrollTo = -1;

            // The graph cache must be cleared at once
            foreach (ColumnProvider columnProvider in _columnProviders)
            {
                columnProvider.Clear();
            }
        }

        _visibleRowRangeUpdater.ScheduleExecution();
    }

    private async Task UpdateVisibleRowRangeInternalAsync()
    {
        if (!AppSettings.ShowRevisionGridGraphColumn
            || _columnProviders.Count == 0
            || _columnProviders[0] is not RevisionGraphColumnProvider revisionGraphColumnProvider)
        {
            return;
        }

        CancellationToken cancellationToken = _updateVisibleRowRangeSequence.Next();

        int fromIndex = Math.Max(0, FirstDisplayedScrollingRowIndex);
        int visibleRowCount = DisplayedRowCount(includePartialRow: true);
        visibleRowCount = Math.Min(_revisionGraph.Count - fromIndex, visibleRowCount);

        if (_redrawMode == RedrawMode.NoRedrawNeeded && _visibleRowRange.FromIndex == fromIndex && _visibleRowRange.Count == visibleRowCount)
        {
            return;
        }

        _redrawMode = RedrawMode.NoRedrawNeeded;
        VisibleRowRange visibleRowRange = new(fromIndex, visibleRowCount);
        _visibleRowRange = visibleRowRange;

        if (visibleRowCount == 0)
        {
            return;
        }

        try
        {
            // Preload the next page, too, in order to avoid delayed display of the graph when scrolling down
            int newBackgroundScrollTo = fromIndex + (2 * visibleRowCount) - 1;

            // We always want to set _backgroundScrollTo. Because we want the backgroundthread to stop working when we scroll up
            _backgroundScrollTo = newBackgroundScrollTo;

            int curCount;
            do
            {
                curCount = _revisionGraph.GetCachedCount();
                _revisionGraph.CacheTo(currentRowIndex: curCount, lastToCacheRowIndex: newBackgroundScrollTo, cancellationToken);

                // Take changes to _backgroundScrollTo and IsDataLoadComplete by another thread into account
                if (IsDataLoadComplete)
                {
                    _backgroundScrollTo = Math.Min(_backgroundScrollTo, _revisionGraph.Count - 1);
                }
            }
            while (curCount <= _backgroundScrollTo);

            cancellationToken.ThrowIfCancellationRequested();

            await revisionGraphColumnProvider.RenderGraphToCacheAsync(visibleRowRange, newBackgroundScrollTo, _rowHeight, cancellationToken);
        }
        catch (Exception exception)
        {
            _visibleRowRange = new VisibleRowRange(fromIndex: 0, count: 0);
            Trace.WriteLineIf(exception is not OperationCanceledException, exception);
        }
    }

    public void ApplySettings()
    {
        InitFonts();
        UpdateRowHeight();

        foreach (ColumnProvider columnProvider in _columnProviders)
        {
            columnProvider.ApplySettings();
        }

        Refresh();
    }

    public override void Refresh()
    {
        _redrawMode = RedrawMode.RedrawWithClear;
        UpdateVisibleRowRange();

        base.Refresh();
    }

    /// <summary>
    ///  Schedules a graph re-render without clearing the display cache, keeping the currently
    ///  cached display visible during re-rendering. Use this for lightweight state changes such
    ///  as hover highlighting, where the stale cache can be shown while the new render is computed.
    /// </summary>
    public void RequestRedrawWithoutClear()
    {
        if (_redrawMode < RedrawMode.RedrawOnly)
        {
            _redrawMode = RedrawMode.RedrawOnly;
        }

        _visibleRowRangeUpdater.ScheduleExecution();
    }

    private void UpdateRowHeight()
    {
        // TODO allow custom grid row spacing
        using Graphics g = Graphics.FromHwnd(Handle);
        _rowHeight = (int)g.MeasureString("By", _normalFont).Height + DpiUtil.Scale(9);
        //// + AppSettings.GridRowSpacing
        RowTemplate.Height = _rowHeight;
    }

    public GitRevision? GetRevision(ObjectId objectId)
    {
        return _revisionGraph.TryGetNode(objectId, out RevisionGraphRevision? node) ? node.GitRevision : null;
    }

    public int? TryGetRevisionIndex(ObjectId objectId)
    {
        return !objectId.IsZero && _revisionGraph.TryGetRowIndex(objectId, out int index) ? index : null;
    }

    public IReadOnlyList<ObjectId> GetRevisionChildren(ObjectId objectId)
    {
        // We do not need a lock here since we load the data from the first commit and walk through all
        // parents. Children are always loaded, since we start at the newest commit.
        // With lock, loading the commit info slows down terribly.
        if (_revisionGraph.TryGetNode(objectId, out RevisionGraphRevision? node))
        {
            List<ObjectId> children = [.. node.Children.Select(d => d.GitRevision!.ObjectId)];
            children.Reverse();
            return children;
        }

        return [];
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Home:
                if (RowCount != 0)
                {
                    ClearSelection();
                    Rows[0].Selected = true;
                    CurrentCell = Rows[0].Cells[1];
                }

                break;
            case Keys.End:
                if (RowCount != 0)
                {
                    ClearSelection();
                    Rows[RowCount - 1].Selected = true;
                    CurrentCell = Rows[RowCount - 1].Cells[1];
                }

                break;
            case Keys.Control | Keys.C:
                IReadOnlyList<ObjectId>? selectedObjectIds = SelectedObjectIds;
                if (selectedObjectIds?.Count is > 0)
                {
                    ClipboardUtil.TrySetText(string.Join(Environment.NewLine, selectedObjectIds));
                }

                break;
            default:
                base.OnKeyDown(e);
                break;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        HitTestInfo hit = HitTest(e.X, e.Y);

        if (hit.Type == DataGridViewHitTestType.None)
        {
            // Work around the fact that clicking in the space to the right of the last column does not
            // actually select the row. Instead, we test if the click would hit if done to the far left
            // of the row, and if so, pretend that's what happened.
            const int fakeX = 5;

            hit = HitTest(fakeX, e.Y);

            if (hit.Type == DataGridViewHitTestType.Cell && hit.RowIndex != -1)
            {
                base.OnMouseDown(new MouseEventArgs(e.Button, e.Clicks, fakeX, e.Y, e.Delta));
                return;
            }
        }

        base.OnMouseDown(e);

        // If clicking while loading, cancel load-select
        ClearToBeSelected();
    }

    /// <summary>
    ///  Occurs when a tooltip of the grid is about to be hidden, also if Windows hides it on its own,
    ///  e.g. after <see cref="ToolTip.AutoPopDelay"/>.
    /// </summary>
    public event EventHandler? ToolTipHiding;

    protected override unsafe void WndProc(ref Message m)
    {
        // The tooltip notifies the window of its tool, i.e. this grid
        if (m.Msg == (int)PInvoke.WM_NOTIFY && ((NMHDR*)m.LParam)->code == PInvoke.TTN_POP)
        {
            ToolTipHiding?.Invoke(this, EventArgs.Empty);
        }

        base.WndProc(ref m);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int maxRowIndex = RowCount - 1;
        if (maxRowIndex < 0)
        {
            return;
        }

        if (ModifierKeys.HasFlag(Keys.Shift))
        {
            int currentIndex = HorizontalScrollingOffset;
            int scrollLines = DpiUtil.Scale(32);

            HorizontalScrollingOffset = e.Delta switch
            {
                > 0 => Math.Max(0, currentIndex - scrollLines),
                < 0 => currentIndex + scrollLines,
                _ => HorizontalScrollingOffset
            };
        }
        else
        {
            // Reset unconsumed wheel delta when the mouse wheel is idle, because there are at least
            // two situations in which unconsumed wheel delta causes an issue:
            // - When switching back to a notched mouse wheel. Whenever the scroll direction is changed,
            //   unconsumed delta will reduce the absolute value of the total delta so that the threshold
            //   for scrolling one row is never reached on the first wheel rotation.
            // - When using a precision scrolling device, the unconsumed delta will offset the first scroll,
            //   which makes the user experience a subtle "lag" or "leap" at beginning of a scroll.
            long currentTickCount = Environment.TickCount64;
            if (currentTickCount - _lastMouseWheelTickCount > MouseWheelDeltaTimeout)
            {
                _mouseWheelDeltaRemainder = 0;
            }

            _lastMouseWheelTickCount = currentTickCount;

            int visibleCompleteRowsCount = _rowHeight > 0 ? Height / _rowHeight : 0;

            // The wheel might be configured to scroll more than one row at once.
            // Respect this by scaling MouseEventArgs.Delta accordingly.
            int scrollLines = SystemInformation.MouseWheelScrollLines;

            // Value of -1 indicates the "One screen at a time" mouse option.
            if (scrollLines == -1)
            {
                scrollLines = visibleCompleteRowsCount;
            }

            scrollLines = Math.Max(1, scrollLines);

            // Calculate the total wheel delta, which corresponds to the intended scrolling distance, from
            // MouseEventArgs.Delta, which is usually a multiple of SystemInformation.MouseWheelScrollDelta
            // for notched mouse wheels, but can be an arbitrary number in the case of precision scrolling
            // devices like free-spinning mouse wheels or touchpads.
            // Consume the total wheel delta in multiples of SystemInformation.MouseWheelScrollDelta, which
            // is the wheel delta threshold for scrolling one row, and save the remainder for consumption
            // during the next MouseWheel event.
            int totalWheelDelta = (scrollLines * e.Delta) + _mouseWheelDeltaRemainder;
            int wheelDeltaPerRow = SystemInformation.MouseWheelScrollDelta;
            _mouseWheelDeltaRemainder = totalWheelDelta % wheelDeltaPerRow;
            int rowDelta = -(totalWheelDelta - _mouseWheelDeltaRemainder) / wheelDeltaPerRow;
            if (rowDelta != 0)
            {
                int toRowIndex = Math.Clamp(FirstDisplayedScrollingRowIndex + rowDelta, 0, maxRowIndex);

                // Drop unconsumed wheel delta when reaching the upper or lower bound of the grid
                // to prevent the grid being stuck there for a moment.
                if (toRowIndex == 0 || toRowIndex + visibleCompleteRowsCount > maxRowIndex)
                {
                    _mouseWheelDeltaRemainder = 0;
                }

                try
                {
                    // This will raise the Scroll event.
                    FirstDisplayedScrollingRowIndex = toRowIndex;
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Tried to scroll to nonexistent row.
                }
            }
        }
    }

    [MemberNotNull(nameof(_normalFont))]
    [MemberNotNull(nameof(_boldFont))]
    [MemberNotNull(nameof(_monospaceFont))]
    private void InitFonts()
    {
        _normalFont = AppSettings.Font;
        _boldFont = new Font(_normalFont, FontStyle.Bold);
        _monospaceFont = AppSettings.MonospaceFont;
    }
}
