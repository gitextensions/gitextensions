using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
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
    public static void AddColumnDividers(Grid row, string brush = "GitExtensionsDataGridViewGridLineBrush")
    {
        for (int column = 0; column + 1 < row.ColumnDefinitions.Count; column++)
        {
            Border line = CreateLine(brush);
            line.Width = 1;
            line.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(line, column);
            row.Children.Add(line);
        }
    }

    /// <summary>
    ///  Sizes a trailing DataGridView fill column after the content-sized shared columns.
    ///  An unconstrained horizontal ScrollViewer would otherwise allocate the entire unbroken value.
    /// </summary>
    internal static void TrackFillColumn(Border lastHeader, ListBox rows)
    {
        Grid header = (Grid)lastHeader.Parent!;
        Grid content = (Grid)header.Parent!;
        ScrollViewer viewport = (ScrollViewer)content.Parent!;
        int index = Grid.GetColumn(lastHeader);

        // DataGridView keeps its AllCells widths when filtering removes the last row.
        // Avalonia would measure only the headers until a row rejoins each shared size group.
        ColumnDefinition[] allCells = [.. header.ColumnDefinitions.Take(index)
            .Where(column => column.Width.IsAuto && column.SharedSizeGroup is not null)];
        rows.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemCountProperty)
            {
                foreach (ColumnDefinition column in allCells)
                {
                    column.Width = rows.ItemCount == 0 && column.ActualWidth > 0
                        ? new GridLength(column.ActualWidth)
                        : GridLength.Auto;
                }
            }
        };

        viewport.SizeChanged += Update;
        foreach (Control cell in header.Children.Where(cell => Grid.GetColumn(cell) < index))
        {
            cell.SizeChanged += Update;
        }

        void Update(object? sender, SizeChangedEventArgs e)
        {
            double minimum = header.ColumnDefinitions.Take(index).Sum(column => column.ActualWidth)
                + header.ColumnDefinitions[index].MinWidth;
            content.Width = Math.Max(viewport.Bounds.Width, minimum);
        }
    }

    /// <summary>
    ///  Retains a read-only DataGridView's current cell while the native list selects a full row.
    ///  The source KeyDown handler sees the current row before the grid moves down on Enter.
    /// </summary>
    internal static void TrackFullRowInput<T>(
        ListBox rows,
        Border lastHeader,
        EventHandler<KeyEventArgs> keyDown,
        EventHandler<TappedEventArgs> cellDoubleClick,
        Func<T, string?[]> cells)
    {
        Grid header = (Grid)lastHeader.Parent!;
        int column = 0;
        int count = header.ColumnDefinitions.Count;
        header.DoubleTapped += cellDoubleClick;
        KeyboardNavigation.SetIsTabStop(rows, rows.ItemCount == 0);
        rows.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty)
            {
                column = 0;
            }
            else if (e.Property == ItemsControl.ItemCountProperty)
            {
                // A populated ListBox has its own focusable row. The grid is a single tab stop.
                KeyboardNavigation.SetIsTabStop(rows, rows.ItemCount == 0);
            }
        };
        rows.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                column = ColumnAt(header, e);
            }
        }, RoutingStrategies.Tunnel);
        rows.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            keyDown(rows, e);
            int row = rows.SelectedIndex;
            if (e.Handled || row < 0 || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            {
                return;
            }

            bool control = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            switch (e.Key)
            {
                case Key.Enter:
                    // The form's default button must not also act on the same key.
                    if (!control && rows.IsKeyboardFocusWithin && row + 1 < rows.ItemCount)
                    {
                        Move(row + 1, column);
                    }

                    break;
                case Key.C when control:
                case Key.Insert when control && !shift:
                    if (rows.SelectedItem is T item)
                    {
                        AvaloniaClipboard.SetRow(rows, cells(item));
                    }

                    break;
                case Key.Tab when !control:
                    int next = (row * count) + column + (shift ? -1 : 1);
                    if (next < 0 || next >= rows.ItemCount * count)
                    {
                        return;
                    }

                    Move(next / count, next % count);
                    break;
                case Key.Home:
                case Key.End:
                    bool end = e.Key == Key.End;
                    Move(control ? (end ? rows.ItemCount - 1 : 0) : row, end ? count - 1 : 0);
                    break;
                case Key.Left:
                case Key.Right:
                    int delta = e.Key == Key.Left ? -1 : 1;
                    Move(row, Math.Clamp(column + ((control ? count : 1) * delta), 0, count - 1));
                    break;
                case Key.Up when control:
                case Key.Down when control:
                    Move(e.Key == Key.Up ? 0 : rows.ItemCount - 1, column);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        void Move(int row, int targetColumn)
        {
            column = targetColumn;
            if (rows.SelectedIndex != row)
            {
                rows.SelectedIndex = row;
                rows.ScrollIntoView(row);
                rows.ContainerFromIndex(row)?.Focus(NavigationMethod.Directional);
            }

            header.Children.First(cell => Grid.GetColumn(cell) == column).BringIntoView();
        }
    }

    /// <summary>
    ///  Tracks the current column for a DataGridView with cell selection. The ListBox owns the row.
    /// </summary>
    public static Action<Grid> TrackCellSelection(ListBox list)
    {
        int column = 0;
        list.Classes.Add("gitextensions-cell-select");
        list.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is { } item
                && item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(IsDataRow) is { } row)
            {
                SelectColumn(ColumnAt(row, e));
            }
        }, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Left or Key.Right
                && list.SelectedIndex >= 0 && list.ContainerFromIndex(list.SelectedIndex) is ListBoxItem item
                && item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(IsDataRow) is { } row)
            {
                SelectColumn(Math.Clamp(column + (e.Key == Key.Left ? -1 : 1), 0, row.ColumnDefinitions.Count - 1));
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        return row =>
        {
            row.Classes.Add("gitextensions-cell-row");
            Border highlight = new() { IsHitTestVisible = false, Classes = { "gitextensions-cell-highlight" } };
            row.Children.Insert(0, highlight);
            row.AttachedToVisualTree += (_, _) => Update(row);
            Update(row);
        };

        static bool IsDataRow(Grid row) => row.Classes.Contains("gitextensions-cell-row");

        void SelectColumn(int index)
        {
            column = index;
            foreach (Grid row in list.GetVisualDescendants().OfType<Grid>().Where(IsDataRow))
            {
                Update(row);
            }
        }

        void Update(Grid row)
        {
            Grid.SetColumn(row.Children[0], column);
            foreach (TextBlock text in row.Children.OfType<TextBlock>())
            {
                text.Classes.Set("gitextensions-current-cell", Grid.GetColumn(text) == column);
            }
        }
    }

    private static int ColumnAt(Grid row, PointerEventArgs e)
    {
        double x = e.GetPosition(row).X;
        int index = 0;
        while (index + 1 < row.ColumnDefinitions.Count && x >= row.ColumnDefinitions[index].ActualWidth)
        {
            x -= row.ColumnDefinitions[index++].ActualWidth;
        }

        return index;
    }

    // The DataGridView row header defaults to 41 DIPs. The current row marker follows
    // selection in the single-select grids even when their list containers are recycled.
    internal static void AddRowHeader(Grid row)
    {
        Border header = new()
        {
            Classes = { "gitextensions-grid-row-header" },
            Child = new PathIcon
            {
                Width = 6,
                Height = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse("M0,0 L6,5 L0,10 Z"),
            },
        };
        row.Children.Add(header);
    }

    // Keep the glyph outside the header content so translation and auto-sizing still see the source label.
    internal static void ShowSortGlyph(Grid headers, Border? current, bool ascending)
    {
        PathIcon? glyph = headers.Children.OfType<PathIcon>().FirstOrDefault(child => child.Classes.Contains("gitextensions-grid-sort"));
        if (current is null)
        {
            if (glyph is not null)
            {
                headers.Children.Remove(glyph);
            }

            return;
        }

        if (glyph is null)
        {
            glyph = new PathIcon
            {
                Classes = { "gitextensions-grid-sort" },
                Width = 7,
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
                IsHitTestVisible = false,
            };
            headers.Children.Add(glyph);
        }

        Grid.SetColumn(glyph, Grid.GetColumn(current));
        glyph.Data = Geometry.Parse(ascending ? "M0,4 L3.5,0 L7,4 Z" : "M0,0 L3.5,4 L7,0 Z");
    }

    internal static void SetColumns(ListBox list, IReadOnlyList<double> widths, bool gridLines = false)
    {
        // An adorner follows the viewport independently of item recycling and empty rows.
        Canvas overlay = new() { IsHitTestVisible = false, ClipToBounds = true, Margin = list.BorderThickness };
        string brush = gridLines ? "GitExtensionsListGridLineBrush" : "GitExtensionsListColumnDividerBrush";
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
