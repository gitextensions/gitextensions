using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUIPluginInterfaces;

namespace GitUI;

internal sealed class RevisionGridToolTipProvider
{
    private const int _autoPopDelayMilliseconds = short.MaxValue;

    private Control? _toolTip;
    private Control? _autoPopCell;
    private readonly DispatcherTimer _autoPopTimer = new() { Interval = TimeSpan.FromMilliseconds(_autoPopDelayMilliseconds) };
    private readonly Dictionary<(int ColumnIndex, int RowIndex), bool> _isTruncatedByCellPos = [];
    private readonly RevisionGridControl _gridView;
    private int _previousRowIndex = -1;
    private int _previousColumnIndex = -1;
    private object? _previousHighlight = null;
    private readonly Dictionary<Control, RevisionGridCellState> _cellStates = [];

    public RevisionGridToolTipProvider(RevisionGridControl gridView)
    {
        _gridView = gridView;
        _autoPopTimer.Tick += (_, _) => Hide();
    }

    public bool ShowRevisionGridTooltips { get; set; }

    /// <summary>
    /// Hides the tooltip.
    /// </summary>
    /// <returns><see langword="true"/> if the tooltip was shown.</returns>
    public bool Hide()
    {
        _autoPopTimer.Stop();
        _autoPopCell = null;
        bool wasShown = IsShown;
        if (_toolTip is not null)
        {
            ToolTip.SetIsOpen(_toolTip, false);
        }

        foreach (Control cell in _cellStates.Keys)
        {
            ToolTip.SetIsOpen(cell, false);
        }

        _toolTip = null;

        return wasShown;
    }

    /// <summary>
    ///  Whether the tooltip is displayed. Avalonia opens the tooltip of each cell, so this is read from their open state.
    /// </summary>
    private bool IsShown
        => (_toolTip is not null && ToolTip.GetIsOpen(_toolTip)) || _cellStates.Keys.Any(ToolTip.GetIsOpen);

    // Avalonia's virtualized grid reports the realized cell and revision instead of DataGridView coordinates.
    public void OnCellMouseMove(Control cell, PointerEventArgs e)
    {
        if (!_cellStates.TryGetValue(cell, out RevisionGridCellState? state) || state is null)
        {
            return;
        }

        ColumnProvider provider = _gridView.ColumnProviders[state.ColumnIndex];
        if (provider is MessageColumnProvider messageProvider)
        {
            if (_gridView.GetRevisionIndex(state.Revision) != state.RowIndex)
            {
                return;
            }

            IGitRef? gitRef = messageProvider.HitTest(state.RowIndex, e.GetPosition(_gridView))?.GitRef;
            if (gitRef is not null)
            {
                if (gitRef.Equals(_previousHighlight))
                {
                    return;
                }

                _previousHighlight = gitRef;
                _previousRowIndex = -1;
                UpdateToolTip(highlightRef: gitRef);
                return;
            }
        }

        object? highlight = provider is not MessageColumnProvider
            && (e.Source as Control) is { } source && !ReferenceEquals(source, cell)
            ? ToolTip.GetTip(source)
            : null;
        if (highlight is not null)
        {
            if (ReferenceEquals(highlight, _previousHighlight))
            {
                return;
            }

            _previousHighlight = highlight;
            _previousRowIndex = -1;
            UpdateToolTip(highlight);
            return;
        }

        _previousHighlight = null;
        SetTruncation(state.ColumnIndex, state.RowIndex, RevisionGridCellState.IsTruncated(cell));

        if (!ShowRevisionGridTooltips)
        {
            ToolTip.SetTip(cell, null);
            return;
        }

        // Always generated tooltip text of first column (graph) because it **really** depends of the pixel hovered
        if (state.ColumnIndex != 0 && _previousRowIndex == state.RowIndex && _previousColumnIndex == state.ColumnIndex)
        {
            return;
        }

        _previousRowIndex = state.RowIndex;
        _previousColumnIndex = state.ColumnIndex;
        UpdateToolTip();

        return;

        void UpdateToolTip(object? highlightToolTip = null, IGitRef? highlightRef = null)
        {
            string newText = GetToolTipText(highlightToolTip, highlightRef);
            object? tip = string.IsNullOrEmpty(newText) ? null : newText;

            // Do not deactivate the tooltip to force it to be shown again: deactivating resets its
            // state, so the new text would only appear once the initial delay elapsed - and as the
            // graph column builds its text for every hovered pixel, that delay would restart with
            // nearly every mouse move. Windows updates the text of a displayed tooltip in place.
            if (!Equals(ToolTip.GetTip(cell), tip))
            {
                ToolTip.SetTip(cell, tip);
            }

            _toolTip = tip is null ? null : cell;
        }

        string GetToolTipText(object? highlightToolTip, IGitRef? highlightRef)
        {
            try
            {
                if (highlightToolTip?.ToString() is { Length: > 0 } highlightText)
                {
                    return highlightText;
                }

                if (provider.TryGetToolTip(e.GetPosition(cell).X, state.Revision, highlightRef, out string? toolTip)
                    && !string.IsNullOrWhiteSpace(toolTip))
                {
                    return toolTip;
                }

                if (_isTruncatedByCellPos.TryGetValue((state.ColumnIndex, state.RowIndex), out bool showToolTip)
                    && showToolTip)
                {
                    return GetCellText(cell);
                }
            }
            catch (Exception ex)
            {
                // Ignore exception when fetching tooltip. It's not worth crashing for.
                Trace.WriteLine(ex);
            }

            // no tooltip unless always active or truncated
            return "";
        }
    }

    public void Clear()
    {
        Hide();

        // Retained controls must not outlive their recycled rows after a repository reload.
        foreach (Control cell in _cellStates.Keys)
        {
            ToolTip.SetTip(cell, null);
            cell.PropertyChanged -= ToolTipIsOpenChanged;
        }

        _cellStates.Clear();
        _isTruncatedByCellPos.Clear();

        // A row index no longer identifies the same revision, so the memorized cell must not
        // suppress the update of the tooltip for the cell the pointer is resting on.
        _previousRowIndex = -1;
        _previousColumnIndex = -1;
        _previousHighlight = null;
    }

    public void SetTruncation(int columnIndex, int rowIndex, bool truncated)
    {
        _isTruncatedByCellPos[(columnIndex, rowIndex)] = truncated;
    }

    public void UpdateCell(Control cell, int columnIndex, int rowIndex, GitRevision revision)
    {
        if (!_cellStates.TryGetValue(cell, out RevisionGridCellState? previous))
        {
            cell.PropertyChanged += ToolTipIsOpenChanged;
        }
        else if (previous.ColumnIndex != columnIndex || previous.RowIndex != rowIndex || !ReferenceEquals(previous.Revision, revision))
        {
            // Virtualization can replace a commit while retaining both control and position.
            // Its next hover must not reuse the previous commit's cached tooltip/highlight.
            ToolTip.SetIsOpen(cell, false);
            ToolTip.SetTip(cell, null);
        }

        // Portable column painters refresh each cell's tooltip, unlike the source's
        // shared ToolTip. Even an unchanged row needs its next hover regenerated.
        _previousRowIndex = -1;
        _previousColumnIndex = -1;
        _previousHighlight = null;
        _cellStates[cell] = new RevisionGridCellState(columnIndex, rowIndex, revision);
        SetTruncation(columnIndex, rowIndex, RevisionGridCellState.IsTruncated(cell));
    }

    // Avalonia can raise a closing event while creating an open tooltip. Track its actual open property.
    private void ToolTipIsOpenChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ToolTip.IsOpenProperty || sender is not Control cell)
        {
            return;
        }

        if (ToolTip.GetIsOpen(cell))
        {
            _toolTip = cell;
            _autoPopCell = cell;
            _autoPopTimer.Stop();
            _autoPopTimer.Start();
        }
        else if (ReferenceEquals(_autoPopCell, cell))
        {
            _autoPopTimer.Stop();
            _autoPopCell = null;
        }
    }

    private static string GetCellText(Control cell)
    {
        TextBlock? textBlock = cell as TextBlock ?? cell.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
        return textBlock?.Text ?? "";
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(RevisionGridToolTipProvider provider)
    {
        public Control? ToolTip => provider._toolTip;
        public bool IsShown => provider.IsShown;
        public RevisionGridControl GridView => provider._gridView;
        public int PreviousRowIndex => provider._previousRowIndex;
        public string? GetToolTipText()
            => ToolTip is { } cell ? Avalonia.Controls.ToolTip.GetTip(cell)?.ToString() : null;
    }
}
