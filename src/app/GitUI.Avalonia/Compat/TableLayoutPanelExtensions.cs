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
        table.ColumnDefinitions[columnIndex].Width = new GridLength(requiredWidth);
    }
}
