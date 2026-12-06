using Avalonia.Controls;

namespace GitUI;

internal static class TableLayoutPanelExtensions
{
    /// <summary>
    ///  Adjusts the width of the required column to the largest value from the supplied set.
    /// </summary>
    /// <param name="table">The grid to adjust.</param>
    /// <param name="columnIndex">The index of the column to resize.</param>
    /// <param name="controls">A set of controls to choose the widest from.</param>
    internal static void AdjustWidthToSize(this Grid table, int columnIndex, params Control[] controls)
    {
        foreach (Control control in controls)
        {
            control.Measure(Avalonia.Size.Infinity);
        }

        // Avalonia includes the control's margins in its desired size.
        double requiredWidth = controls.Max(control => control.DesiredSize.Width);
        IEnumerable<Grid> linkedTables = controls.Select(control => control.Parent).OfType<Grid>().Append(table).Distinct();
        foreach (Grid linkedTable in linkedTables)
        {
            foreach (Control child in linkedTable.Children)
            {
                int firstColumn = Grid.GetColumn(child);
                int span = Grid.GetColumnSpan(child);
                if (firstColumn + span != columnIndex + 1)
                {
                    continue;
                }

                ColumnDefinition[] preceding = [.. linkedTable.ColumnDefinitions.Skip(firstColumn).Take(span - 1)];
                if (preceding.Any(column => !column.Width.IsAbsolute))
                {
                    continue;
                }

                // WinForms measures the table's children before applying the shared column width.
                child.Measure(Avalonia.Size.Infinity);
                requiredWidth = Math.Max(requiredWidth, child.DesiredSize.Width - preceding.Sum(column => column.Width.Value));
            }
        }

        table.ColumnDefinitions[columnIndex].Width = new GridLength(requiredWidth);
    }
}
