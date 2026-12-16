using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Supplies the cell rules missing from Avalonia list templates. Data grids stop at the
///  last row, while ListView column dividers continue through the unused viewport.
/// </summary>
public static class ListGridLines
{
    /// <summary>
    ///  Adds the inner column borders without taking space from the data or handling input.
    /// </summary>
    public static void AddColumnDividers(Grid row)
    {
        for (int column = 0; column + 1 < row.ColumnDefinitions.Count; column++)
        {
            Border line = CreateLine("GitExtensionsDataGridViewGridLineBrush");
            line.Width = 1;
            line.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(line, column);
            row.Children.Add(line);
        }
    }

    internal static void SetColumns(ListBox list, IReadOnlyList<double> widths, bool gridLines = false)
    {
        // An adorner follows the viewport independently of item recycling and empty rows.
        Canvas overlay = new() { IsHitTestVisible = false, ClipToBounds = true, Margin = list.BorderThickness };
        string brush = gridLines ? "GitExtensionsControlBackgroundBrush" : "GitExtensionsListColumnDividerBrush";
        double defaultHeight = WinFormsTextMeasurer.MeasureSize(list, "Ag").Height + 4;
        overlay.SizeChanged += (_, _) => Update();
        overlay.Loaded += (_, _) => Update();
        overlay.AttachedToVisualTree += (_, _) => list.AddHandler(ScrollViewer.ScrollChangedEvent, OnScroll);
        overlay.DetachedFromVisualTree += (_, _) => list.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnScroll);
        AdornerLayer.SetAdorner(list, overlay);

        void OnScroll(object? sender, ScrollChangedEventArgs args) => Update();

        void Update()
        {
            ScrollViewer? viewer = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            Vector offset = viewer?.Offset ?? default;
            double height = Math.Min(overlay.Bounds.Height, viewer?.Viewport.Height ?? overlay.Bounds.Height);
            double width = Math.Min(overlay.Bounds.Width, viewer?.Viewport.Width ?? overlay.Bounds.Width);
            overlay.Children.Clear();
            double x = -offset.X;
            foreach (double column in widths)
            {
                x += column;
                if (x > 0 && x <= width)
                {
                    Border line = CreateLine(brush);
                    line.Width = 1;
                    line.Height = height;
                    Canvas.SetLeft(line, x - 1);
                    overlay.Children.Add(line);
                }
            }

            if (gridLines)
            {
                double row = list.GetRealizedContainers().FirstOrDefault()?.Bounds.Height ?? 0;
                double step = row > 0 ? row : Math.Max(1, defaultHeight);
                for (double y = step - (offset.Y % step); y <= height; y += step)
                {
                    Border line = CreateLine(brush);
                    line.Height = 1;
                    line.Width = width;
                    Canvas.SetTop(line, y - 1);
                    overlay.Children.Add(line);
                }
            }
        }
    }

    private static Border CreateLine(string key)
    {
        Border line = new() { IsHitTestVisible = false };
        line[!Border.BackgroundProperty] = new DynamicResourceExtension(key);
        return line;
    }
}
