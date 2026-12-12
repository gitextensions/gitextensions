using Avalonia.Controls;
using Avalonia.Media;

namespace GitUI.Compat;

internal sealed class PatchGridRow : Grid
{
    private readonly PatchGrid _owner;

    public PatchGridRow(PatchGrid owner)
    {
        _owner = owner;
        MinWidth = 700;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Children.Clear();
        if (DataContext is not PatchFile patchFile)
        {
            return;
        }

        ColumnDefinitions = new ColumnDefinitions(
            _owner.IsManagingRebase
                ? "82,82,0,*,150,140,110"
                : "82,0,70,*,150,140,0");
        AddCell(patchFile.Status, 0, patchFile.IsNext ? Brushes.OrangeRed : null);
        AddCell(patchFile.Action, 1, null, _owner.IsManagingRebase);
        AddCell(patchFile.Name, 2, null, !_owner.IsManagingRebase);
        AddCell(patchFile.Subject, 3);
        AddCell(patchFile.Author, 4);
        AddCell(patchFile.Date, 5);
        AddCell(patchFile.ObjectId.IsZero ? string.Empty : patchFile.ObjectId.ToString(), 6, null, _owner.IsManagingRebase);
    }

    private void AddCell(string? text, int column, IBrush? foreground = null, bool visible = true)
    {
        // Avalonia needs explicit single-line display text; the tooltip retains the original cell value.
        TextBlock textBlock = new()
        {
            Text = (text ?? string.Empty).ReplaceLineEndings(string.Empty),
            Margin = new Avalonia.Thickness(6, 4),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            IsVisible = visible,
        };
        if (foreground is not null)
        {
            textBlock.Foreground = foreground;
        }

        ToolTip.SetTip(textBlock, string.IsNullOrEmpty(text) ? null : text);
        ToolTip.AddToolTipOpeningHandler(textBlock, (_, e) =>
        {
            // Avalonia needs an explicit clipping check for the original grid's automatic cell tooltips.
            e.Handled = !textBlock.TextLayout.TextLines.Any(line => line.HasCollapsed);
        });
        SetColumn(textBlock, column);
        Children.Add(textBlock);
    }
}
