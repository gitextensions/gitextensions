using Avalonia.Controls;
using Avalonia.VisualTree;
using GitUIPluginInterfaces;

namespace GitUI.Compat;

internal sealed record RevisionGridCellState(int ColumnIndex, int RowIndex, GitRevision Revision)
{
    internal static bool IsTruncated(Control cell)
    {
        TextBlock? textBlock = cell as TextBlock ?? cell.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
        return textBlock?.TextLayout.TextLines.Any(line => line.HasCollapsed || line.HasOverflowed) == true;
    }
}
