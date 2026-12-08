using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.NBugReports;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUI.UserControls.RevisionGrid.Graph.Rendering;
using GitUIPluginInterfaces;

namespace GitUI.UserControls.RevisionGrid.Columns;

internal sealed class RevisionGraphColumnProvider : ColumnProvider, IDisposable
{
    private readonly LaneInfoProvider _laneInfoProvider;
    private readonly RevisionGraph _revisionGraph;
    private readonly GraphCache _graphDisplayCache = new();
    private readonly GraphCache _graphRenderCache = new();

    private int _columnWidth = 0;

    /// <summary>
    ///  Set by <see cref="Clear"/> (UI thread) to reset <see cref="_graphRenderCache"/> at the start of the next render pass
    ///  (background thread). Resetting it at once could interfere with a render pass in progress.
    /// </summary>
    private volatile bool _renderCacheResetRequested;

    private VisibleRowRange _cachedVisibleRange;
    private readonly HoverHighlightCalculator _hoverHighlight;

    public RevisionGraphColumnProvider(RevisionGraph revisionGraph, IGitRevisionSummaryBuilder gitRevisionSummaryBuilder)
        : base("Graph")
    {
        _revisionGraph = revisionGraph;
        _laneInfoProvider = new LaneInfoProvider(new LaneNodeLocator(_revisionGraph), gitRevisionSummaryBuilder);
        _hoverHighlight = new HoverHighlightCalculator(_revisionGraph, () => _cachedVisibleRange);

        Column = new DataGridViewTextBoxColumn
        {
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            Resizable = DataGridViewTriState.False,
            MinimumWidth = GraphRenderer.LaneWidth
        };
    }

    public RevisionGraphDrawStyle RevisionGraphDrawStyle { get; set; }

    public override void OnCellPainting(DataGridViewCellPaintingEventArgs e, GitRevision revision, int rowHeight, in CellStyle style)
    {
        try
        {
            DrawGraphCellFromCache(e.RowIndex, rowHeight, e.CellBounds, e.Graphics!);
        }
        catch (Exception ex)
        {
            // Consume the exception since it does not bubble up to our handlers
            Trace.Write(ex);
#if DEBUG
            BugReportInvoker.LogError(ex);
#endif
        }
    }

    private void DrawGraphCellFromCache(int rowIndex, int rowHeight, Rectangle cellBounds, Graphics graphics)
    {
        // Draws the required row from the cache if available.

        int height = _graphDisplayCache.Capacity * rowHeight;
        int width = Column.Width;

        if (width <= 0 || height <= 0)
        {
            // Nothing to be drawn
            return;
        }

        int offsetToHead = rowIndex - _graphDisplayCache.HeadRow;
        if (offsetToHead < 0 || offsetToHead >= _graphDisplayCache.Count)
        {
            // Item not in the cache
            return;
        }

        Rectangle cellRect = new(
            0,
            _graphDisplayCache.GetCacheRow(rowIndex) * rowHeight,
            width,
            rowHeight);

        graphics.DrawImage(
            _graphDisplayCache.GraphBitmap!,
            cellBounds,
            cellRect,
            GraphicsUnit.Pixel);
    }

    public async Task RenderGraphToCacheAsync(VisibleRowRange range, int toRowIndex, int rowHeight, CancellationToken cancellationToken)
    {
        DataGridView? control = Column.DataGridView;
        if (control is null)
        {
            return;
        }

        RenderGraphToCache(range, toRowIndex, rowHeight);

        await control.SwitchToMainThreadAsync(cancellationToken);

        if (_renderCacheResetRequested)
        {
            // Cleared during this render pass, so the rendered rows may be outdated. The next pass renders them again.
            return;
        }

        _graphDisplayCache.CopyFrom(_graphRenderCache);

        cancellationToken.ThrowIfCancellationRequested();

        if (Column.Width != _columnWidth)
        {
            Column.Width = _columnWidth;
        }

        control.InvalidateColumn(Column.Index);
    }

    private void RenderGraphToCache(VisibleRowRange range, int toRowIndex, int rowHeight)
    {
        _cachedVisibleRange = range;

        if (_renderCacheResetRequested)
        {
            _renderCacheResetRequested = false;
            _graphRenderCache.Reset();
        }

        int width = CalculateGraphColumnWidth(range);
        if (_columnWidth != width)
        {
            _columnWidth = width;
            _graphRenderCache.Reset();
        }

        if (_hoverHighlight.ConsumeIsDirty())
        {
            // Hover state changed since last render. Reset so all rows re-render with new highlight.
            _graphRenderCache.Reset();
        }

        int fromRowIndex = Math.Max(0, range.FromIndex - range.Count);
        _graphRenderCache.AdjustCapacity(range.Count * 3);
        int height = _graphRenderCache.Capacity * rowHeight;
        _graphRenderCache.Allocate(Math.Max(_columnWidth, GraphRenderer.LaneWidth * 3), height);

        for (int rowIndex = fromRowIndex; rowIndex <= toRowIndex; ++rowIndex)
        {
            RenderRowToCache(rowIndex, rowHeight);
        }
    }

    private void RenderRowToCache(int rowIndex, int rowHeight)
    {
        // Renders the required row into _graphRenderCache.GraphBitmap if the row is available and not yet cached.
        // Only rows which could be rendered completely are added to the cache. The others are rendered again in the next pass.

        int capacity = _graphRenderCache.Capacity;
        int offsetToHead = rowIndex - _graphRenderCache.HeadRow;
        if (_graphRenderCache.Count > 0 && offsetToHead >= 0 && offsetToHead < _graphRenderCache.Count)
        {
            // Item already in the cache
            return;
        }

        if (_graphRenderCache.Count > 0 && offsetToHead < 0 && -offsetToHead < capacity)
        {
            // Scroll back, make the current row the head row.
            // Render backwards, so that the rendered rows are adjacent to the current head row.
            int endRow = _graphRenderCache.HeadRow;
            int startRow = endRow;
            while (startRow > rowIndex && TryRenderRow(startRow - 1, GetSlot(startRow - 1)))
            {
                --startRow;
            }

            int renderedCount = endRow - startRow;
            if (renderedCount > 0)
            {
                _graphRenderCache.HeadRow = startRow;
                _graphRenderCache.Count = Math.Min(_graphRenderCache.Count + renderedCount, capacity);
                _graphRenderCache.Head = (_graphRenderCache.Head + capacity - renderedCount) % capacity;
            }
        }
        else if (_graphRenderCache.Count > 0 && offsetToHead > 0 && offsetToHead <= 2 * (capacity - 1))
        {
            // Scroll forward
            int startRow = _graphRenderCache.HeadRow + _graphRenderCache.Count; // all rows before have already been rendered
            int endRow = startRow;
            while (endRow <= rowIndex && TryRenderRow(endRow, GetSlot(endRow)))
            {
                ++endRow;
            }

            _graphRenderCache.Count += endRow - startRow;
            int neededHeadAdjustment = Math.Max(0, _graphRenderCache.Count - capacity);
            _graphRenderCache.Count -= neededHeadAdjustment;
            _graphRenderCache.HeadRow += neededHeadAdjustment;
            _graphRenderCache.Head = (_graphRenderCache.Head + neededHeadAdjustment) % capacity;
        }
        else if (TryRenderRow(rowIndex, _graphRenderCache.Head))
        {
            // Start or restart the cache with this row
            _graphRenderCache.HeadRow = rowIndex;
            _graphRenderCache.Count = 1;
        }

        return;

        // The slot of a row adjacent to the cached rows. The slots of the head and the tail rows are reused when the cache is full.
        int GetSlot(int row) => (((_graphRenderCache.Head + row - _graphRenderCache.HeadRow) % capacity) + capacity) % capacity;

        // Renders the row into the slot if the row and the rows it depends on are available.
        bool TryRenderRow(int row, int slot)
        {
            // Check IsLoadingCompleted before reading Count, which is final then
            int? finalRowCount = _revisionGraph.IsLoadingCompleted ? _revisionGraph.Count : null;
            if (!GraphRenderer.CanDrawItem(_revisionGraph.Config, row, finalRowCount, _revisionGraph.GetSegmentsForRow))
            {
                return false;
            }

            int x = ColumnLeftMargin;
            int cellWidth = _columnWidth - ColumnLeftMargin;
            Rectangle laneRect = new(x, slot * rowHeight, cellWidth, rowHeight);

            using Region newClip = new(laneRect);
            _graphRenderCache.GraphBitmapGraphics!.Clip = newClip;

            _graphRenderCache.GraphBitmapGraphics.RenderingOrigin = new Point(x, laneRect.Y);

            GraphRenderer.DrawItem(_revisionGraph.Config, _graphRenderCache.GraphBitmapGraphics, row, rowHeight, _revisionGraph.GetSegmentsForRow, RevisionGraphDrawStyle, _revisionGraph.HeadId, _hoverHighlight.HighlightedIds);
            return true;
        }
    }

    public override void ApplySettings()
    {
        Column.Visible = AppSettings.ShowRevisionGridGraphColumn;
    }

    public override void Clear()
    {
        _renderCacheResetRequested = true;
        _graphDisplayCache.Reset();
        _hoverHighlight.Clear();
    }

    public void HighlightBranch(ObjectId id)
    {
        _revisionGraph.HighlightBranch(id);
    }

    /// <summary>
    ///  Updates the hover highlight to show only the ancestry of the
    ///  <paramref name="gitRef"/> and tracked remote or the tracking local.
    ///  Debounces before computing, cancelling any prior pending computation when called again.
    ///  Set <see langword="null"/> to clear hover highlighting.
    /// </summary>
    /// <param name="gitRef">The ref to highlight, or <see langword="null"/> to clear.</param>
    /// <param name="rowIndex">
    ///  The row index of the hovered ref label, limits the search to the visible range.
    /// </param>
    public Task SetHoverHighlightAsync(IGitRef? gitRef, int rowIndex = -1)
        => _hoverHighlight.SetAsync(gitRef, rowIndex);

    private int CalculateGraphColumnWidth(in VisibleRowRange range)
    {
        int maxLaneCount = range.Max(index => _revisionGraph.GetSegmentsForRow(index)?.GetLaneCount()) ?? 0;
        int visibleLaneCount = Math.Min(maxLaneCount, GraphRenderer.MaxLanes);
        int lanesWidth = GraphRenderer.LaneWidth * visibleLaneCount;
        return ColumnLeftMargin + Math.Max(lanesWidth, Column.MinimumWidth);
    }

    public override bool TryGetToolTip(DataGridViewCellMouseEventArgs e, GitRevision revision, [NotNullWhen(returnValue: true)] out string? toolTip)
    {
        if (e.X >= ColumnLeftMargin && GraphRenderer.LaneWidth >= 0 && e.RowIndex >= 0)
        {
            int lane = (e.X - ColumnLeftMargin) / GraphRenderer.LaneWidth;
            toolTip = _laneInfoProvider.GetLaneInfo(e.RowIndex, lane);
            return true;
        }

        toolTip = default;
        return false;
    }

    public void Dispose() => _hoverHighlight.Dispose();

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        internal TestAccessor(RevisionGraphColumnProvider revisionGraphColumnProvider)
        {
            RevisionGraphColumnProvider = revisionGraphColumnProvider;
        }

        internal RevisionGraphColumnProvider RevisionGraphColumnProvider { get; }

        internal GraphCache GraphCache => RevisionGraphColumnProvider._graphRenderCache;

        /// <summary>
        ///  The width of the rendered graph. If it changes, the render cache is reset.
        /// </summary>
        internal int ColumnWidth => RevisionGraphColumnProvider._columnWidth;

        internal HoverHighlightCalculator.TestAccessor HoverHighlight
            => RevisionGraphColumnProvider._hoverHighlight.GetTestAccessor();

        internal void RenderGraphToCache(VisibleRowRange range, int toRowIndex, int rowHeight)
            => RevisionGraphColumnProvider.RenderGraphToCache(range, toRowIndex, rowHeight);

        internal void RenderRowToCache(int rowIndex, int rowHeight)
            => RevisionGraphColumnProvider.RenderRowToCache(rowIndex, rowHeight);
    }
}
