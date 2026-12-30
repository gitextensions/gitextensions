using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitUI;
using GitUI.CommandsDialogs;
using Microsoft.VisualStudio.Threading;
using SkiaSharp;
using Point = Avalonia.Point;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class BrowseTabOutlineTests
{
    [AvaloniaTest]
    public void Workspace_pages_and_the_diff_splitter_should_show_the_same_live_page_brush()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        JoinableTaskContext? previous = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        using JoinableTaskContext context = new(Thread.CurrentThread, SynchronizationContext.Current);
        ThreadHelper.JoinableTaskContext = context;
        try
        {
            using TabFixture fixture = new("#FFE5E5E5", "#FFF9F9F9");
            RevisionDiffControl diff = new();
            fixture.SelectedBodies[1].Child = diff;
            fixture.Tabs.SelectedIndex = 1;
            fixture.Layout();
            GridSplitter splitter = diff.FindControl<GridSplitter>("DiffSplitter")!;
            Point origin = fixture.GetOrigin(splitter);
            splitter.Bounds.Width.Should().Be(6);
            foreach (string color in new[] { "#F9F9F9", "#202020", "#F6F2DE" })
            {
                SolidColorBrush page = new(Color.Parse(color));
                fixture.Window.Resources["GitExtensionsNativeTabPageBackgroundBrush"] = page;
                SolidColorBrush edge = new(Color.Parse(color == "#F9F9F9" ? "#F3F3F3" : "#3B3B3B"));
                fixture.Window.Resources["GitExtensionsNativeTabPageEdgeBrush"] = edge;
                fixture.Layout();
                Border frame = fixture.Tabs.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Classes.Contains("gitextensions-workspace-page-frame"));
                frame.Background.Should().BeSameAs(page);
                using SKBitmap bitmap = fixture.Capture();
                bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 10).Should().Be(ToSkColor(edge.Color));
                bitmap.GetPixel(bitmap.Width - 10, bitmap.Height - 1).Should().Be(ToSkColor(edge.Color));
                bitmap.GetPixel((int)origin.X + 3, (int)origin.Y + 80).Should().Be(ToSkColor(page.Color));
            }

            FileStatusList files = diff.FindControl<FileStatusList>("DiffFiles")!;
            TextBlock gap = files.FindControl<TextBlock>("lblSplitter")!;
            gap.Bounds.Height.Should().Be(2);
            files.Bind(static () => { }, isFileTreeMode: true);
            foreach (string color in new[] { "#FFFFFF", "#323232", "#FAE8C3" })
            {
                SolidColorBrush pane = new(Color.Parse(color));
                fixture.Window.Resources["GitExtensionsWindowBackgroundBrush"] = pane;
                fixture.Layout();
                gap.Bounds.Height.Should().Be(1);
                Point start = fixture.GetOrigin(gap);
                start.Should().Be(fixture.GetOrigin(files));
                using SKBitmap bitmap = fixture.Capture();
                for (int x = (int)start.X; x < start.X + gap.Bounds.Width; x++)
                {
                    bitmap.GetPixel(x, (int)start.Y).Should().Be(ToSkColor(pane.Color), "the file tree inherits the pane color at column {0}", x);
                }
            }

            files.SetDiffs([], isFileTreeMode: false);
            fixture.Layout();
            gap.Bounds.Height.Should().Be(0);
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = previous!;
        }
    }

    [AvaloniaTest]
    [TestCase("#FFE5E5E5", "#FFF9F9F9")]
    [TestCase("#FF424242", "#FF202020")]
    [TestCase("#FF416D35", "#FFF6F2DE")]
    public void Selected_first_header_should_paint_its_left_outline_inside_the_owner_then_join_the_content_frame(
        string outlineArgb, string selectedArgb)
    {
        using TabFixture fixture = new(outlineArgb, selectedArgb);
        Border selectedOutline = fixture.GetOutline(0);
        Point headerOrigin = fixture.GetOrigin(selectedOutline);
        headerOrigin.X.Should().Be(0,
            "the native selected first tab expands to the page frame's left edge");
        fixture.Pages[0].ClipToBounds.Should().BeFalse(
            "native selected headers paint outside their fixed slot without moving adjacent captions");
        fixture.Tabs.ClipToBounds.Should().BeTrue(
            "only the header slot clip is released; the complete source pane remains clipped");
        using SKBitmap frame = fixture.Capture();
        SKColor outline = ToSkColor(Color.Parse(outlineArgb));
        int headerEnd = (int)Math.Floor(headerOrigin.Y + selectedOutline.Bounds.Height);
        for (int y = (int)headerOrigin.Y + 1; y < headerEnd; y++)
        {
            frame.GetPixel(0, y).Should().Be(outline,
                "the selected native tab retains its one-pixel left outline at owner row {0}", y);
        }

        Border pageFrame = fixture.Tabs.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Classes.Contains("gitextensions-workspace-page-frame"));
        Point pageOrigin = fixture.GetOrigin(pageFrame);
        pageOrigin.X.Should().Be(headerOrigin.X);
        frame.GetPixel(0, (int)pageOrigin.Y + 2).Should().Be(outline);

        fixture.Tabs.SelectedIndex = 1;
        fixture.Layout();
        Border unselectedOutline = fixture.GetOutline(0);
        Point unselectedOrigin = fixture.GetOrigin(unselectedOutline);
        unselectedOrigin.X.Should().Be(2,
            "the source reserves the initial unselected tab's inset without moving other tabs");
        using SKBitmap unselected = fixture.Capture();
        unselected.GetPixel((int)unselectedOrigin.X, (int)unselectedOrigin.Y + 3).Should().Be(outline);
        unselected.GetPixel(0, (int)unselectedOrigin.Y + 3).Should().Be(SKColors.White);
        int pageTop = (int)pageOrigin.Y - 1;
        unselected.GetPixel(10, pageTop).Should().Be(outline, "the frame continues below unselected headers");
        unselected.GetPixel(unselected.Width - 10, pageTop).Should().Be(outline, "the frame continues past the last header");
        Border current = fixture.GetOutline(1);
        unselected.GetPixel((int)fixture.GetOrigin(current).X + 10, pageTop).Should().Be(ToSkColor(Color.Parse(selectedArgb)),
            "the active header opens onto the page");
    }

    [AvaloniaTest]
    public void Workspace_page_should_clip_overflow_before_the_native_frame()
    {
        using TabFixture fixture = new("#FFE5E5E5", "#FFF9F9F9");
        fixture.Window.Resources["GitExtensionsNativeTabPageEdgeBrush"] = Brushes.Red;
        fixture.SelectedBodies[0].Child = new Border { Margin = new Thickness(-2), Background = Brushes.Green };
        fixture.Layout();
        using SKBitmap frame = fixture.Capture();
        frame.GetPixel(20, frame.Height - 2).Should().Be(ToSkColor(Colors.Green));
        frame.GetPixel(20, frame.Height - 1).Should().Be(ToSkColor(Colors.Red));
        frame.GetPixel(frame.Width - 1, frame.Height - 10).Should().Be(ToSkColor(Colors.Red));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Header_selection_should_leave_neighbor_slots_caption_x_and_selected_content_allocation_fixed(bool translated)
    {
        using TabFixture fixture = new("#FFE5E5E5", "#FFF9F9F9", translated);
        Rect[] allocations = fixture.Pages.Select(page => page.Bounds).ToArray();
        Point[] captions = fixture.Pages.Select(page => fixture.GetOrigin(
            page.GetVisualDescendants().OfType<AccessText>().Single())).ToArray();
        Point[] icons = fixture.Pages.Select(page => fixture.GetOrigin(
            page.GetVisualDescendants().OfType<Image>().Single())).ToArray();
        ContentPresenter content = fixture.Tabs.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => presenter.Name == "PART_SelectedContentHost");
        Rect contentBounds = content.Bounds;
        Point contentOrigin = fixture.GetOrigin(content);
        double totalHeight = fixture.Tabs.Bounds.Height;

        foreach (int selectedIndex in new[] { 1, 2, 0, 2, 1, 0 })
        {
            fixture.Tabs.SelectedIndex = selectedIndex;
            fixture.Layout();

            fixture.Pages.Select(page => page.Bounds).Should().Equal(allocations);
            fixture.Tabs.Bounds.Height.Should().Be(totalHeight);
            content.Bounds.Should().Be(contentBounds);
            fixture.GetOrigin(content).Should().Be(contentOrigin);
            fixture.SelectedBodies[selectedIndex].Bounds.Height.Should().Be(contentBounds.Height);
            for (int index = 0; index < fixture.Pages.Length; index++)
            {
                TabItem page = fixture.Pages[index];
                Point caption = fixture.GetOrigin(page.GetVisualDescendants().OfType<AccessText>().Single());
                Point icon = fixture.GetOrigin(page.GetVisualDescendants().OfType<Image>().Single());
                caption.X.Should().Be(captions[index].X);
                icon.X.Should().Be(icons[index].X);
                Point surface = fixture.GetOrigin(fixture.GetOutline(index));
                double rise = surface.Y - fixture.GetOrigin(page).Y;
                rise.Should().Be(index == selectedIndex ? 0 : 2,
                    "only the selected native outline, icon and caption rise within a fixed tab slot");
                if (index > 0 && index != selectedIndex)
                {
                    caption.Should().Be(captions[index]);
                    icon.Should().Be(icons[index]);
                }
            }
        }
    }

    private static SKColor ToSkColor(Color color) => new(color.R, color.G, color.B, color.A);

    [AvaloniaTest]
    [TestCase("#FFE5E5E5", "#FFF9F9F9", false)]
    [TestCase("#FF424242", "#FF202020", true)]
    public void Narrow_workspace_tabs_should_scroll_in_one_row_and_expose_the_last_page(string outline, string selected, bool dark)
    {
        using TabFixture fixture = new(outline, selected, translated: true);
        AvaloniaThemeResources.Apply(Application.Current!, GitUI.Theming.ThemeModule.Settings);
        fixture.Window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        fixture.Window.Width = 155;
        fixture.Layout();
        RepeatButton[] buttons = fixture.Tabs.GetVisualDescendants().OfType<RepeatButton>()
            .Where(button => button.Classes.Contains("gitextensions-tab-scroll-arrow")).ToArray();
        buttons.Should().HaveCount(2);
        buttons.Should().OnlyContain(button => button.IsEffectivelyVisible);
        buttons[0].IsEnabled.Should().BeFalse();
        buttons[1].IsEnabled.Should().BeTrue();
        foreach (RepeatButton button in buttons)
        {
            button.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.White,
                "the native tab overflow buttons still use the system light palette in the dark Browse theme");
        }

        fixture.Pages.Select(fixture.GetOrigin).Select(point => point.Y).Distinct().Should().ContainSingle();
        Control body = fixture.SelectedBodies[0];
        double pageTop = fixture.GetOrigin(body).Y;

        using (fixture.Capture())
        {
            fixture.Window.ClickControl(buttons[1]);
            fixture.Layout();
            if (buttons[1].IsEnabled)
            {
                fixture.Window.ClickControl(buttons[1]);
                fixture.Layout();
            }

            buttons[0].IsEnabled.Should().BeTrue();
            buttons[1].IsEnabled.Should().BeFalse();
            fixture.Window.ClickControl(fixture.Pages[^1]);
            fixture.Layout();
        }

        fixture.Tabs.SelectedItem.Should().BeSameAs(fixture.Pages[^1]);
        fixture.GetOrigin(fixture.SelectedBodies[^1]).Y.Should().Be(pageTop);
        fixture.Window.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        fixture.Layout();
        fixture.Tabs.SelectedItem.Should().BeSameAs(fixture.Pages[^2]);
        fixture.Window.ClickControl(buttons[0]);
        fixture.Layout();
        if (buttons[0].IsEnabled)
        {
            fixture.Window.ClickControl(buttons[0]);
            fixture.Layout();
        }

        buttons[0].IsEnabled.Should().BeFalse();
        fixture.Window.Width = 640;
        fixture.Layout();
        buttons.Should().OnlyContain(button => !button.IsEffectivelyVisible);
        fixture.GetOrigin(fixture.SelectedBodies[^2]).Y.Should().Be(pageTop);
    }

    private sealed class TabFixture : IDisposable
    {
        private readonly RenderTargetBitmap _icon = new(new PixelSize(16, 16));

        public TabFixture(string outlineArgb, string selectedArgb, bool translated = false)
        {
            SelectedBodies = [new Border(), new Border(), new Border()];
            Pages =
            [
                CreatePage(translated ? "Übertragungen" : "Commit", SelectedBodies[0]),
                CreatePage(translated ? "Unterschiede" : "Diff", SelectedBodies[1]),
                CreatePage(translated ? "Dateibaum" : "File tree", SelectedBodies[2]),
            ];
            Tabs = new FullBleedTabControl
            {
                SelectedIndex = 0,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            Tabs.Classes.Add("gitextensions-workspace-tabs");
            foreach (TabItem page in Pages)
            {
                Tabs.Items.Add(page);
            }

            Window = new Window { Width = 640, Height = 240, Content = Tabs, Background = Brushes.White };
            Window.Classes.Add("gitextensions-browse-window");
            Window.Resources["GitExtensionsUiFontSize"] = 12d;
            Window.Resources["GitExtensionsWindowBackgroundBrush"] = Brushes.White;
            Window.Resources["GitExtensionsNativeTabBorderBrush"] = new SolidColorBrush(Color.Parse(outlineArgb));
            Window.Resources["GitExtensionsBrowseTabSelectedBackgroundBrush"] = new SolidColorBrush(Color.Parse(selectedArgb));
            Window.Show();
            Layout();
        }

        public Window Window { get; }

        public FullBleedTabControl Tabs { get; }

        public TabItem[] Pages { get; }

        public Border[] SelectedBodies { get; }

        public Border GetOutline(int index)
            => Pages[index].GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_LayoutRoot");

        public Point GetOrigin(Visual visual)
            => visual.TranslatePoint(default, Window)
                ?? throw new AssertionException("The tab fixture must retain its actual styled visual tree.");

        public void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public SKBitmap Capture()
        {
            using WriteableBitmap frame = Window.CaptureRenderedFrame()
                ?? throw new AssertionException("The actual tab fixture must render a frame.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            return SKBitmap.Decode(stream)
                ?? throw new AssertionException("The actual tab frame must decode to pixel data.");
        }

        public void Dispose()
        {
            Window.Close();
            _icon.Dispose();
        }

        private TabItem CreatePage(string caption, Border content)
        {
            TabItem page = new() { Header = caption, Icon = _icon, Content = content };
            page.Classes.Add("gitextensions-workspace-tab");
            return page;
        }
    }
}
