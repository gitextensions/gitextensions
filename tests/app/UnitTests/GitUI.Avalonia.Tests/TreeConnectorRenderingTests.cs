using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI.LeftPanel;
using SkiaSharp;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class TreeConnectorRenderingTests
{
    [AvaloniaTest]
    [TestCase(1.0, true)]
    [TestCase(1.25, true)]
    [TestCase(1.5, true)]
    [TestCase(1.0, false)]
    [TestCase(1.25, false)]
    [TestCase(1.5, false)]
    [TestCase(1.5, true, 1)]
    [TestCase(1.5, true, 0, 0.5)]
    public void Native_tree_dots_should_keep_the_client_pixel_phase_across_odd_rows(double scale, bool showRootLines, int border = 0, double fraction = 0)
    {
        const int rowHeight = 31;
        SKColor dot = new(0x6D, 0x6D, 0x6D);
        TreeViewItem first = CreateItem();
        TreeViewItem last = CreateItem();
        TreeViewItem folder = CreateItem(first, last);
        TreeViewItem root = CreateItem(folder, CreateItem());
        TreeViewItem otherRoot = CreateItem();
        TreeView tree = new()
        {
            Classes = { "gitextensions-native-tree" },
            Items = { root, otherRoot },
            BorderThickness = new Thickness(border),
            BorderBrush = Brushes.White,
            Padding = new Thickness(0),
            Background = Brushes.White,
            // The tree client and the window deliberately have opposite pixel phases.
            Margin = new Thickness((3 + fraction) / scale),
        };
        if (!showRootLines)
        {
            tree.Classes.Add("gitextensions-native-tree-no-root-lines");
            tree.Resources["GitExtensionsTreeViewItemIndent"] = 14.0;
        }

        Window window = new() { Content = tree, Width = 240, Height = 240, RequestedThemeVariant = ThemeVariant.Light };
        try
        {
            window.SetRenderScaling(scale);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            using SKBitmap pixels = Capture(window);

            PixelPoint origin = PixelPoint.FromPoint(tree.TranslatePoint(default, window)!.Value, scale);
            origin.Should().Be(new PixelPoint(3, 3));
            int firstTop = RowTop(first);
            int lastTop = RowTop(last);
            (lastTop - firstTop).Should().Be(rowHeight, "an odd row height exposes a restarted dash pattern");
            int header = (int)Math.Round(((Border)first.Header!).TranslatePoint(default, tree)!.Value.X * scale);
            int sampleY = (firstTop + 3) & ~1;

            // Locate the vertical lines in the real template, clear of the horizontal branch.
            int[] columns = [.. Enumerable.Range(0, header).Where(x => Pixel(x, sampleY) == dot)];
            columns.Should().HaveCount(showRootLines ? 3 : 2, "the first leaf has a continuing parent and optionally a root line");
            for (int i = 1; i < columns.Length; i++)
            {
                (columns[i] - columns[i - 1]).Should().BeGreaterThan(1, "each vertical line is one physical pixel wide");
            }

            int leafX = columns[^1];
            (header - leafX).Should().BeGreaterThan(5, "the leaf has a horizontal connector before its header");

            CheckLeaf(firstTop, isLast: false);
            CheckLeaf(lastTop, isLast: true);
            if (!showRootLines)
            {
                int top = RowTop(otherRoot);
                for (int y = top; y < top + rowHeight; y++)
                {
                    Enumerable.Range(0, header).Select(x => Pixel(x, y)).Should().OnlyContain(color => color == SKColors.White,
                        "the diff tree suppresses the root connector at client y={0}", y);
                }
            }

            // A taller header moves both descendants without changing the connector controls' own bounds.
            ((Border)root.Header!).Height = (rowHeight + 1) / scale;
            window.UpdateLayout();
            using SKBitmap moved = Capture(window);
            RowTop(first).Should().Be(firstTop + 1);
            for (int y = firstTop + 1; y <= lastTop; y++)
            {
                moved.GetPixel(origin.X + columns[0], origin.Y + y).Should().Be((y & 1) == 0 ? dot : SKColors.White,
                    "moving an ancestor by one pixel must rephase the continuing line at y={0}", y);
            }

            SKColor Pixel(int x, int y) => pixels.GetPixel(origin.X + x, origin.Y + y);

            int RowTop(TreeViewItem item)
            {
                TreeConnectorControl connector = item.GetVisualDescendants().OfType<TreeConnectorControl>().Single();
                return (int)Math.Floor((connector.TranslatePoint(default, window)!.Value.Y * scale) + 0.5) - origin.Y;
            }

            void CheckLeaf(int top, bool isLast)
            {
                int middle = (top + (rowHeight / 2) + 1) & ~1;
                for (int y = top; y < top + rowHeight; y++)
                {
                    // Exclude the junction and the header edge. Their endpoint inclusion is independent of the phase.
                    for (int x = (int)Math.Ceiling((border * scale) + fraction); x < header - 1; x++)
                    {
                        if (x == leafX && y == middle)
                        {
                            continue;
                        }

                        bool vertical = (y & 1) == 0 && columns.Contains(x) && (x != leafX || !isLast || y < middle);
                        bool horizontal = y == middle && x > leafX && (x & 1) == 0;
                        Pixel(x, y).Should().Be(vertical || horizontal ? dot : SKColors.White,
                            "the native tree uses isolated one-pixel dots at client ({0}, {1}) at scale {2}", x, y, scale);
                    }
                }
            }
        }
        finally
        {
            window.Close();
        }

        TreeViewItem CreateItem(params TreeViewItem[] children)
        {
            TreeViewItem item = new()
            {
                Header = new Border { Height = rowHeight / scale, Width = 20 },
                Padding = new Thickness(0),
            };
            if (children.Length == 0)
            {
                item.Classes.Add("leaf-node");
            }
            else
            {
                foreach (TreeViewItem child in children)
                {
                    item.Items.Add(child);
                }

                item.IsExpanded = true;
            }

            return item;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_tree_should_clear_the_chevron_gap_when_children_arrive_after_first_paint(bool expand)
    {
        Border header = new() { Width = 128, Height = 31 };
        TreeViewItem root = new() { Header = header, Padding = new Thickness(0), Classes = { "leaf-node" } };
        TreeView tree = new()
        {
            Classes = { "gitextensions-native-tree" },
            Items = { root, new TreeViewItem { Header = "Sibling" } },
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Background = Brushes.White,
        };
        Window window = new() { Content = tree, Width = 240, Height = 180, RequestedThemeVariant = ThemeVariant.Light };
        try
        {
            window.SetRenderScaling(1);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            TreeConnectorControl connector = root.GetVisualDescendants().OfType<TreeConnectorControl>().Single();
            Panel slot = root.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "PART_ExpandCollapseChevronContainer");
            Point origin = connector.TranslatePoint(default, window)!.Value;
            Rect bounds = connector.Bounds;
            CheckFrame(parent: false);

            // Branches expand on initial load, while tags stay collapsed.
            root.Items.Add(new TreeViewItem { Header = "Child" });
            root.Classes.Remove("leaf-node");
            root.IsExpanded = expand;
            CheckFrame(parent: true);

            root.IsExpanded = false;
            root.Items.Clear();
            root.Classes.Add("leaf-node");
            CheckFrame(parent: false);

            void CheckFrame(bool parent)
            {
                Dispatcher.UIThread.RunJobs();
                using SKBitmap frame = Capture(window);
                connector.Item.Should().BeSameAs(root);
                connector.Bounds.Should().Be(bounds);
                connector.TranslatePoint(default, window)!.Value.Should().Be(origin);
                slot.Children.Single().IsEffectivelyVisible.Should().Be(parent);

                Point center = slot.TranslatePoint(new Point(0, slot.Bounds.Height / 2), window)!.Value;
                int left = (int)Math.Round(center.X);
                int right = left + (int)slot.Bounds.Width;
                int end = (int)Math.Round(header.TranslatePoint(default, window)!.Value.X);
                HasDot(left, right).Should().Be(!parent, "only a leaf draws through the expander slot");
                HasDot(right, end).Should().BeTrue("the connector should still reach the header");

                bool HasDot(int start, int stop) => Enumerable.Range(start, stop - start).Any(x =>
                    Enumerable.Range((int)center.Y - 5, 10).Any(y => frame.GetPixel(x, y) == new SKColor(0x6D, 0x6D, 0x6D)));
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static SKBitmap Capture(Window window)
    {
        using WriteableBitmap frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("The native tree did not render.");
        using MemoryStream stream = new();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return SKBitmap.Decode(stream)
            ?? throw new InvalidOperationException("The native tree frame could not be decoded.");
    }
}
