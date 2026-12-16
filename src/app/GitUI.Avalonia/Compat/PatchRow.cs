using Avalonia.Controls;
using Avalonia.Media;
using GitExtensions.Extensibility.Git;

namespace GitUI.Compat;

// Avalonia recycles native rows and reapplies their three source columns when the patch changes.
internal sealed class PatchRow : Grid
{
    public PatchRow()
    {
        ColumnDefinitions = new ColumnDefinitions("*,70,50");
        MinWidth = 300;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Children.Clear();
        if (DataContext is not Patch patch)
        {
            return;
        }

        AddCell(patch.FileNameA, 0);
        AddCell(patch.ChangeType.ToString(), 1);
        AddCell(patch.FileType.ToString(), 2);
        ListGridLines.AddColumnDividers(this);
    }

    private void AddCell(string? text, int column)
    {
        TextBlock textBlock = new()
        {
            Text = text ?? string.Empty,
            Margin = new Avalonia.Thickness(3, 3),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        SetColumn(textBlock, column);
        Children.Add(textBlock);
    }
}
