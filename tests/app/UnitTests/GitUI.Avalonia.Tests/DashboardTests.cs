using System.ComponentModel.Design;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtensions.Platform.Host;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.Compat;
using GitUI.Theming;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using Color = Avalonia.Media.Color;
using WinFormsControls = GitUI.Compat.WinFormsControls;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DashboardTests
{
    [AvaloniaTest]
    public void UserRepositoriesList_should_use_the_original_dashboard_colors_before_attachment()
    {
        UserRepositoriesList list = new();
        list.BranchNameColor.Should().Be(Color.FromRgb(100, 127, 210));
        list.HoverColor.Should().Be(Color.FromRgb(219, 235, 248));
        list.HeaderBackColor.Should().Be(Color.FromRgb(172, 208, 239));
        list.MainBackColor.Should().Be(AvaloniaThemeResources.ToMediaColor(
            AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.Window)));
        list.FavouriteColor.Should().Be(Colors.DarkGoldenrod);
        list.HeaderColor.Should().Be(Colors.DimGray);
        list.ForeColor.Should().Be(Color.FromRgb(30, 30, 30));
        list.SearchBackColor.Should().Be(Color.FromRgb(248, 248, 255));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase("flpnlStart", "_createRepository")]
    [TestCase("flpnlContribute", "_develop")]
    public void Dashboard_flow_panels_should_clip_long_translated_link_pixels_to_their_native_client(string panelName, string translationField)
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 900, Height = 600, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            dashboard.GetTestAccessor().Repositories.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.Focus();
            Border panel = dashboard.FindControl<Border>(panelName)!;
            StackPanel links = (StackPanel)panel.Child!;
            WinFormsControls.LinkLabel original = links.Children.OfType<WinFormsControls.LinkLabel>().First();
            Point origin = original.TranslatePoint(default, window)!.Value;
            Point rightEdge = panel.TranslatePoint(new Point(panel.Bounds.Width, 0), window)!.Value;
            PixelRect inside = new((int)Math.Ceiling(origin.X), (int)Math.Ceiling(origin.Y),
                (int)Math.Floor(rightEdge.X - origin.X), (int)Math.Ceiling(original.Bounds.Height));
            PixelRect outside = new((int)Math.Ceiling(rightEdge.X), inside.Y, 64, inside.Height);
            using WriteableBitmap before = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The Dashboard frame is unavailable.");
            ResourceManager.TranslationString translation = (ResourceManager.TranslationString)typeof(Dashboard)
                .GetField(translationField, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dashboard)!;
            typeof(ResourceManager.TranslationString).GetProperty(nameof(ResourceManager.TranslationString.Text))!
                .SetValue(translation, new string('W', 80));
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.Focus();
            WinFormsControls.LinkLabel translated = links.Children.OfType<WinFormsControls.LinkLabel>().First();
            translated.Bounds.Width.Should().BeGreaterThan(panel.Bounds.Width + outside.Width,
                "the source AutoSize link retains its complete preferred width while the native panel clips it");
            translated.TranslatePoint(default, window)!.Value.Y.Should().Be(origin.Y);
            panel.ClipToBounds.Should().BeTrue();
            dashboard.FindControl<Border>("pnlLeft")!.ClipToBounds.Should().BeTrue();
            dashboard.FindControl<Border>("pnlLogo")!.ClipToBounds.Should().BeTrue();
            using WriteableBitmap after = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The Dashboard frame is unavailable.");
            ReadDashboardFrameRegion(after, inside).Should().NotEqual(ReadDashboardFrameRegion(before, inside),
                "the changed translation must actually repaint the source link inside its client");
            ReadDashboardFrameRegion(after, outside).Should().Equal(ReadDashboardFrameRegion(before, outside),
                "a long translated native child must not paint into the adjacent Dashboard column");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    [TestCase(9)]
    [TestCase(15)]
    public void Dashboard_contribution_minimum_should_follow_the_last_link_and_survive_a_small_host(int fontSize)
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 250, Content = dashboard };
        try
        {
            AppSettings.Font = new GitExtensions.Shims.WinForms.Font("Segoe UI", fontSize);
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border start = dashboard.FindControl<Border>("flpnlStart")!;
            Border contribute = dashboard.FindControl<Border>("flpnlContribute")!;
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            WinFormsControls.LinkLabel last = ((StackPanel)contribute.Child!).Children
                .OfType<WinFormsControls.LinkLabel>().Last();
            double measuredHeight = last.TranslatePoint(default, contribute)!.Value.Y
                + last.Bounds.Height + contribute.Padding.Bottom;
            contribute.Height.Should().Be(measuredHeight,
                "the source onLayout callback sizes the panel from the last laid-out control, excluding its trailing margin");
            contribute.MinHeight.Should().Be(measuredHeight);
            contribute.Bounds.Height.Should().Be(measuredHeight);
            layout.MinHeight.Should().Be(68 + start.MinHeight + contribute.MinHeight);
            last.FontSize.Should().Be(AvaloniaFontSettings.ToDeviceIndependentPixels(fontSize));
            ScrollViewer scroll = (ScrollViewer)dashboard.Content!;
            scroll.Extent.Height.Should().BeGreaterThan(scroll.Viewport.Height);
            scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Rect lastBounds = new(last.TranslatePoint(default, dashboard)!.Value, last.Bounds.Size);
            lastBounds.Top.Should().BeGreaterThanOrEqualTo(0);
            lastBounds.Bottom.Should().BeLessThanOrEqualTo(dashboard.Bounds.Height);
            using WriteableBitmap rendered = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The scrolled Dashboard frame is unavailable.");
            rendered.PixelSize.Height.Should().Be((int)dashboard.Bounds.Height);
        }
        finally
        {
            window.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(669, 358)]
    [TestCase(1000, 600)]
    public void Dashboard_capture_should_describe_runtime_docking_and_content_sizing_without_changing_pixels(int width, int height)
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = width, Height = height, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // Keep the search caret's blink out of the frame comparison.
            dashboard.GetLogicalDescendants().OfType<DashboardLinkLabel>().First().Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            Border left = dashboard.FindControl<Border>("pnlLeft")!;
            layout.Bounds.Height.Should().Be(Math.Max(dashboard.Bounds.Height, layout.MinHeight));
            left.Bounds.Should().Be(new Rect(layout.ColumnDefinitions[0].ActualWidth, 0,
                layout.ColumnDefinitions[1].ActualWidth, layout.Bounds.Height));
            Rect layoutBounds = layout.Bounds;
            Rect leftBounds = left.Bounds;
            using WriteableBitmap before = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The Dashboard frame is unavailable.");
            CaptureNode root = new AvaloniaControlTreeReader(dashboard, 1)
                .ReadPrimary(dashboard, PixelSize.FromSize(AvaloniaControlTreeReader.GetSourceClientSize(dashboard), 1)).Root;
            CaptureNode outerTable = EnumerateDashboardCaptureNodes(root)
                .Single(node => node.FieldName == "tableLayoutPanel1" && node.Children.Any(child => child.FieldName == "pnlLeft"));
            outerTable.Dock.Should().Be("Fill");
            outerTable.AutoSize.Should().BeTrue();
            outerTable.BoundsDip.Width.Should().Be((decimal)layout.Bounds.Width);
            outerTable.BoundsDip.Height.Should().Be((decimal)layout.Bounds.Height);
            CaptureNode panel = outerTable.Children.Single(node => node.FieldName == "pnlLeft");
            panel.Dock.Should().Be("Fill");
            panel.Anchor.Should().Equal("Top", "Left");
            panel.BoundsDip.X.Should().Be((decimal)left.Bounds.X);
            panel.BoundsDip.Y.Should().Be((decimal)left.Bounds.Y);
            panel.BoundsDip.Width.Should().Be((decimal)left.Bounds.Width);
            panel.BoundsDip.Height.Should().Be((decimal)left.Bounds.Height);
            layout.Bounds.Should().Be(layoutBounds);
            left.Bounds.Should().Be(leftBounds);
            using WriteableBitmap after = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The Dashboard frame is unavailable.");
            using MemoryStream beforeBytes = new();
            using MemoryStream afterBytes = new();
            before.Save(beforeBytes, PngBitmapEncoderOptions.Default);
            after.Save(afterBytes, PngBitmapEncoderOptions.Default);
            afterBytes.ToArray().Should().Equal(beforeBytes.ToArray(), "reading semantic runtime layout must not repaint or resize the product");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_capture_should_use_native_menu_defaults_and_omit_only_the_nonvisual_popup_owner()
    {
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new([], [
            new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list };
        ContextMenu categoryMenu = list.FindControl<ContextMenu>("contextMenuStripCategory")!;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaControlTreeReader reader = new(list, 1);
            CaptureNode root = reader.ReadPrimary(list, PixelSize.FromSize(list.Bounds.Size, 1)).Root;
            CaptureNode menu = EnumerateDashboardCaptureNodes(root).Single(node => node.FieldName == "menuStripRecentMenu");
            menu.Dock.Should().Be("Top");
            menu.AutoSize.Should().BeTrue();
            menu.TabStop.Should().BeFalse();
            CaptureNode body = root.Children.Single(node => node.FieldName == "pnlBody");
            body.Children.Should().ContainSingle(node => node.FieldName == "tableLayoutPanel2");
            root.Children.Should().NotContain(node => node.FieldName == null,
                "the empty, invisible popup owner has no native control or pixels");

            Button task = list.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("dashboard-group-action"));
            task.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            categoryMenu.IsOpen.Should().BeTrue();
            MenuItem rename = categoryMenu.Items.OfType<MenuItem>().Single(item => item.Name == "tsmiCategoryRename");
            rename.IsVisible.Should().BeTrue();
            rename.Bounds.Height.Should().BeGreaterThan(0, "the retained menu row must actually be laid out in the open popup");
            CaptureNode popup = reader.ReadSurface(categoryMenu, "popup:category", new PixelRect(0, 0,
                (int)categoryMenu.Bounds.Width, (int)categoryMenu.Bounds.Height)).Root;
            popup.Children.Select(node => node.FieldName).Should().Contain(new[]
            {
                "tsmiCategoryRename",
                "tsmiCategoryDelete",
                "tsmiCategoryClear",
            });
            popup.Children.Single(node => node.FieldName == "tsmiCategoryRename").Visible.Should().BeTrue();
            popup.Children.Single(node => node.FieldName == "tsmiCategoryClear").Visible.Should().BeFalse();

            Grid content = (Grid)list.Content!;
            Border unrelated = new() { IsVisible = false, Background = Avalonia.Media.Brushes.Red };
            content.Children.Add(unrelated);
            CaptureNode withUnrelatedControl = new AvaloniaControlTreeReader(list, 1)
                .ReadPrimary(list, PixelSize.FromSize(list.Bounds.Size, 1)).Root;
            withUnrelatedControl.Children.Should().ContainSingle(node => node.FieldName == null,
                "an unrelated invisible or painted control must not be silently omitted");
        }
        finally
        {
            categoryMenu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_group_chrome_should_use_native_text_styles_and_update_its_divider_without_reloading()
    {
        Repository recent = new(@"C:\repos\recent");
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)], []);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Button task = list.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("dashboard-group-action"));
            Grid header = (Grid)task.Parent!;
            TextBlock caption = header.Children.OfType<TextBlock>().Single();
            Border divider = header.Children.OfType<Border>().Single();
            ((Avalonia.Media.SolidColorBrush)caption.Foreground!).Color.Should().Be(Avalonia.Media.Color.Parse("#003399"));
            ((Avalonia.Media.SolidColorBrush)task.Foreground!).Color.Should().Be(Avalonia.Media.Color.Parse("#0066CC"));
            ((Avalonia.Media.SolidColorBrush)divider.Background!).Color.Should().Be(Avalonia.Media.Color.Parse("#B2C1E0"));

            window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ((Avalonia.Media.SolidColorBrush)caption.Foreground!).Color.Should().Be(Avalonia.Media.Color.Parse("#003399"));
            ((Avalonia.Media.SolidColorBrush)task.Foreground!).Color.Should().Be(Avalonia.Media.Color.Parse("#426B9F"));
            ((Avalonia.Media.SolidColorBrush)divider.Background!).Color.Should().Be(Avalonia.Media.Color.Parse("#2D2D2D"));
            task.Parent.Should().BeSameAs(header, "theme changes must repaint the existing group, not clear repository selection");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public void Repository_focus_should_select_the_first_tile_through_keyboard_and_capture_routes(bool captureRoute)
    {
        Repository recent = new(@"C:\repos\recent");
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
            [new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 400, Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            list.textBoxSearch.Focus();
            using AvaloniaControlStateDriver? driver = captureRoute
                ? AvaloniaControlStateDriver.Apply(list, new CaptureStatePlan
                {
                    Id = "repository-list.focused", Kind = CaptureStateKind.Focus, TargetField = "listView1",
                })
                : null;
            if (!captureRoute)
            {
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }

            Dispatcher.UIThread.RunJobs();
            ListBox repositories = list.listView1;
            repositories.IsKeyboardFocusWithin.Should().BeTrue();
            repositories.FocusAdorner.Should().BeNull("the source ListView has BorderStyle.None and owner-drawn selection only");
            repositories.SelectedItem.Should().Be(repositories.Items.OfType<UserRepositoriesList.RepositoryListItem>().First());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Dispatcher.UIThread.RunJobs();
            repositories.SelectedItem.Should().Be(repositories.Items.OfType<UserRepositoriesList.RepositoryListItem>().Last(),
                "group headings are not repository selections");
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Dispatcher.UIThread.RunJobs();
            repositories.SelectedItem.Should().Be(repositories.Items.OfType<UserRepositoriesList.RepositoryListItem>().First());
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            Dispatcher.UIThread.RunJobs();
            list.textBoxSearch.IsFocused.Should().BeTrue();
            repositories.SelectedItem.Should().Be(repositories.Items.OfType<UserRepositoriesList.RepositoryListItem>().First());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_backdrop_should_tile_the_original_image_without_resizing_it()
    {
        Dashboard dashboard = CreateDashboard();
        Window window = new() { Width = 1500, Height = 1000, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            window.UpdateLayout();
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            ScrollViewer viewport = (ScrollViewer)dashboard.Content!;
            ((ISolidColorBrush)layout.Background!).Color.Should().Be(Colors.Transparent);
            viewport.Background.Should().BeOfType<ImageBrush>();
            ImageBrush backdrop = (ImageBrush)viewport.Background!;
            backdrop.Source.Should().BeSameAs(DashboardTheme.Light.BackgroundImage);
            backdrop.TileMode.Should().Be(Avalonia.Media.TileMode.Tile);
            backdrop.Stretch.Should().Be(Avalonia.Media.Stretch.None);
            backdrop.DestinationRect.Should().Be(new RelativeRect(new Rect(default, DashboardTheme.Light.BackgroundImage.Size), RelativeUnit.Absolute));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_search_should_keep_native_rim_and_underline_while_typing_and_selecting()
    {
        UserRepositoriesList list = new();
        RepositoryHistorySnapshot snapshot = new([], []);
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        TextBox other = new();
        Window window = new() { Width = 700, Height = 400, Content = new StackPanel { Children = { list, other } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            TextBox search = list.textBoxSearch;
            Border rim = search.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NativeFrame");
            Border underline = search.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NativeUnderline");
            TextBlock placeholder = search.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Placeholder");
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            placeholder.IsVisible.Should().BeTrue();
            ((Avalonia.Media.ISolidColorBrush)rim.BorderBrush!).Color.Should().Be(Avalonia.Media.Color.FromRgb(236, 236, 236));
            ((Avalonia.Media.ISolidColorBrush)underline.Background!).Color.Should().Be(Avalonia.Media.Color.FromRgb(131, 131, 131));
            underline.Height.Should().Be(1);
            search.Focus();
            window.KeyTextInput("feature");
            Dispatcher.UIThread.RunJobs();
            search.Text.Should().Be("feature");
            search.CaretIndex.Should().Be(7);
            Control textPresenter = search.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "PART_TextPresenter");
            textPresenter.TranslatePoint(default, search)!.Value.X.Should().Be(2);
            placeholder.IsVisible.Should().BeFalse();
            ((Avalonia.Media.ISolidColorBrush)rim.BorderBrush!).Color.Should().Be(Avalonia.Media.Color.FromRgb(236, 236, 236));
            ((Avalonia.Media.ISolidColorBrush)underline.Background!).Color.Should().Be(Avalonia.Media.Color.FromRgb(0, 103, 192));
            underline.Height.Should().Be(2);
            search.SelectAll();
            (search.SelectionEnd - search.SelectionStart).Should().Be(7);
            window.KeyTextInput("main");
            Dispatcher.UIThread.RunJobs();
            search.Text.Should().Be("main");
            search.ContextFlyout.Should().NotBeNull("native editing operations must remain available through the framework text box");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(true)]
    [TestCase(false)]
    public void Dashboard_should_focus_search_after_the_initial_window_activation(bool refreshBeforeShowing)
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        if (refreshBeforeShowing)
        {
            dashboard.RefreshContent();
        }

        Window window = new() { Width = 686, Height = 400, Content = dashboard };
        try
        {
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            if (!refreshBeforeShowing)
            {
                dashboard.RefreshContent();
                Dispatcher.UIThread.RunJobs();
            }

            window.UpdateLayout();
            dashboard.GetTestAccessor().Repositories.textBoxSearch.IsFocused.Should().BeTrue();
            using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(dashboard,
                new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal });
            dashboard.GetTestAccessor().Repositories.textBoxSearch.IsFocused.Should().BeTrue(
                "normal capture must preserve the product's visible-change focus");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(12)]
    [TestCase(16)]
    [TestCase(24)]
    public void Repository_groups_should_use_native_header_and_inner_tile_bounds(double fontSize)
    {
        Repository recent = new(@"C:\repos\recent");
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
            [new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new() { FontSize = fontSize };
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBoxItem[] containers = [.. list.GetVisualDescendants().OfType<ListBoxItem>()];
            ListBoxItem[] headers = [.. containers.Where(item => item.Content is UserRepositoriesList.RepositoryGroupItem)];
            headers.Should().HaveCount(2);
            foreach (ListBoxItem container in headers)
            {
                Grid header = container.GetVisualDescendants().OfType<Grid>()
                    .Single(grid => grid.Children.OfType<Button>().Any());
                header.Bounds.Height.Should().Be(21);
                TextBlock caption = header.Children.OfType<TextBlock>().Single();
                caption.Bounds.X.Should().Be(10);
                caption.Bounds.Y.Should().Be(2);
            }

            ListBoxItem firstTile = containers.Single(item => item.Content is UserRepositoriesList.RepositoryListItem { IsFavourite: false });
            Grid paintedBounds = firstTile.GetVisualDescendants().OfType<Grid>()
                .Single(grid => grid.Classes.Contains("repository-tile-content"));
            paintedBounds.TranslatePoint(default, firstTile)!.Value.Should().Be(new Point(2, 1));
            paintedBounds.Bounds.Width.Should().Be(firstTile.Bounds.Width - 4);
            paintedBounds.Bounds.Height.Should().Be(firstTile.Bounds.Height - 2);
            firstTile.Bounds.Y.Should().Be(headers[0].Bounds.Bottom);
            headers[1].Bounds.Y.Should().Be(firstTile.Bounds.Bottom);
            Grid secondHeader = headers[1].GetVisualDescendants().OfType<Grid>()
                .Single(grid => grid.Children.OfType<Button>().Any());
            secondHeader.Bounds.Y.Should().Be(3);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(12)]
    [TestCase(19)]
    [TestCase(27)]
    public void Dashboard_glyph_padding_should_follow_the_current_font_metric_not_a_captured_offset(int fontSize)
    {
        TextBlock text = new() { FontFamily = new Avalonia.Media.FontFamily("Segoe UI"), FontSize = fontSize };
        Thickness padding = WinFormsTextMeasurer.GetTextRendererPadding(text);
        padding.Left.Should().BeGreaterThan(0);
        padding.Right.Should().BeGreaterThanOrEqualTo(padding.Left);
        padding.Left.Should().Be(Math.Ceiling(padding.Left));
        padding.Right.Should().Be(Math.Ceiling(padding.Right));
        padding.Top.Should().Be(0);
        padding.Bottom.Should().Be(0);
        Size padded = WinFormsTextMeasurer.MeasureTextRenderer(text, "Clone repository");
        Size unpadded = WinFormsTextMeasurer.MeasureSize(text, "Clone repository");
        padded.Width.Should().Be(unpadded.Width + padding.Left + padding.Right);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_should_recreate_anonymous_source_links_in_order_and_inherit_the_selected_font()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border start = dashboard.FindControl<Border>("flpnlStart")!;
            Border contribute = dashboard.FindControl<Border>("flpnlContribute")!;
            WinFormsControls.LinkLabel[] original = [.. ((StackPanel)start.Child!).Children.OfType<WinFormsControls.LinkLabel>()];
            original.Select(link => link.Text).Take(3).Should().Equal("Create new repository", "Open repository", "Clone repository");
            original.Should().OnlyContain(link => string.IsNullOrEmpty(link.Name));
            original.Select(link => link.TabIndex).Should().Equal(Enumerable.Range(0, original.Length));
            original.Should().OnlyContain(link => link.Padding == new Thickness(24, 3, 3, 3)
                && link.Margin == new Thickness(3, 0, 3, 8)
                && link.FontSize == AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size));
            WinFormsControls.LinkLabel[] contributions = [.. ((StackPanel)contribute.Child!).Children.OfType<WinFormsControls.LinkLabel>()];
            contributions.Select(link => link.Text).Should().Equal("Develop", "Donate", "Translate", "Issues");
            contributions.Select(link => link.TabIndex).Should().Equal(1, 2, 3, 4);

            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ((StackPanel)start.Child!).Children.OfType<WinFormsControls.LinkLabel>()
                .Should().NotContain(link => original.Contains(link));
            ((StackPanel)contribute.Child!).Children.OfType<WinFormsControls.LinkLabel>().Should().HaveCount(4);

            CaptureNode root = new AvaloniaControlTreeReader(dashboard, 1)
                .ReadPrimary(dashboard, PixelSize.FromSize(AvaloniaControlTreeReader.GetSourceClientSize(dashboard), 1)).Root;
            CaptureNode[] links = [.. Descendants(root).Where(node => node.Type == "System.Windows.Forms.LinkLabel")];
            links.Should().HaveCount(original.Length + 4);
            links.Where(node => node.FieldName != null || node.Name != null || node.Children.Count != 0
                || node.AutoSize != true || node.Alignment != "MiddleLeft" || node.TabStop != true)
                .Select(node => $"{node.Id}: field={node.FieldName}, name={node.Name}, children={node.Children.Count}, auto={node.AutoSize}, alignment={node.Alignment}, tab={node.TabStop}")
                .Should().BeEmpty();
            links.Select(node => node.Text).Should().Contain("Clone repository");
            links.Select(node => node.FlatStyle).Should().OnlyContain(flatStyle => flatStyle == null,
                "the native capture schema reports FlatStyle only for button controls, not LinkLabel");
            CaptureNode capturedClone = links.Single(node => node.Text == "Clone repository");
            capturedClone.Colors.Foreground.Should().Be("#FF1E1E1E");
            capturedClone.Colors.Background.Should().Be("#FFDBEBF8");
            capturedClone.Colors.DisabledBackground.Should().Be(capturedClone.Colors.Background);
            capturedClone.Colors.Additional["controlForeground"].Should().Be("#FF000000");
            start.Margin.Should().Be(default(Thickness), "native Dock ignores the stored flow-panel margin");
            Descendants(root).Single(node => node.FieldName == "flpnlStart").Margin!.Dip.Left.Should().Be(2);
            Descendants(root).Single(node => node.FieldName == "pbLogo").Margin!.Dip.Left.Should().Be(3);
        }
        finally
        {
            window.Close();
        }

        return;

        static IEnumerable<CaptureNode> Descendants(CaptureNode node)
            => node.Children.SelectMany(child => new[] { child }.Concat(Descendants(child)));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Dashboard_links_should_keep_chrome_transparent_in_hover_and_pressed_states()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            Avalonia.Controls.Presenters.ContentPresenter presenter = link.GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single();
            Point point = link.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            link.IsPointerOver.Should().BeTrue();
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.PrimaryText),
                "source MouseHover does not recolor a link immediately on entering its control");
            await Task.Delay(link.HoverDelay + TimeSpan.FromMilliseconds(50));
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.AccentedText));
            ((Avalonia.Media.ISolidColorBrush)presenter.Background!).Color.A.Should().Be(0);
            point = link.TranslatePoint(link.CaptionHitBounds.Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(Avalonia.Media.Colors.Red);
            ((Avalonia.Media.ISolidColorBrush)presenter.Background!).Color.A.Should().Be(0);
            window.MouseUp(new Point(1, 1), MouseButton.Left);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    [TestCase(9)]
    [TestCase(14)]
    [TestCase(20)]
    public void Dashboard_link_caption_regions_and_images_should_use_native_integer_client_alignment(int fontPoints)
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        AppSettings.Font = new GitExtensions.Shims.WinForms.Font("Segoe UI", fontPoints);
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 900, Height = 900, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            Grid content = (Grid)link.Content!;
            Image image = content.Children.OfType<Image>().Single();
            TextBlock caption = content.Children.OfType<TextBlock>().Single();
            Size measured = WinFormsTextMeasurer.MeasureTextRenderer(caption, caption.Text!);
            Thickness overhang = WinFormsTextMeasurer.GetTextRendererPadding(caption);
            link.CaptionHitBounds.Should().Be(new Rect(24, 0,
                measured.Width - overhang.Left - overhang.Right, measured.Height));
            link.CaptionFocusBounds.Should().Be(new Rect(24, 0, measured.Width, measured.Height));
            image.TranslatePoint(default, link)!.Value.Should().Be(new Point(2, Math.Floor((link.Bounds.Height - 16) / 2)));
            image.Bounds.Size.Should().Be(new Size(16, 16));
            caption.TranslatePoint(default, link)!.Value.Y.Should().Be(3,
                "caption painting has its own padding origin, unlike the native hit/focus region");
        }
        finally
        {
            window.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_link_should_limit_active_color_and_hand_cursor_to_its_caption()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            Point imagePoint = link.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseMove(imagePoint);
            window.MouseDown(imagePoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            link.Cursor!.ToString().Should().Contain(nameof(StandardCursorType.Arrow));
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().NotBe(Avalonia.Media.Colors.Red,
                "the source image is not an active hyperlink run");
            window.MouseUp(new Point(1, 1), MouseButton.Left);
            Point captionPoint = link.TranslatePoint(link.CaptionHitBounds.Center, window)!.Value;
            window.MouseMove(captionPoint);
            window.MouseDown(captionPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            link.Cursor!.ToString().Should().Contain(nameof(StandardCursorType.Hand));
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(Avalonia.Media.Colors.Red);
            window.MouseUp(new Point(1, 1), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.PrimaryText));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    [TestCase(MouseButton.Right)]
    [TestCase(MouseButton.Middle)]
    public void Dashboard_caption_should_paint_active_for_nonleft_buttons_without_invoking_its_command(MouseButton button)
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            int clicks = 0;
            link.Click += (_, _) => clicks++;
            link.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                TestContext.Progress.WriteLine($"Dashboard nonleft button={button} actualClickCount={e.ClickCount} capturedByLabel={e.Pointer.Captured == link} nativeActive={link.Classes.Contains(":native-link-active")} localPoint={e.GetPosition(link)}"),
                RoutingStrategies.Bubble, handledEventsToo: true);
            Point captionPoint = link.TranslatePoint(link.CaptionHitBounds.Center, window)!.Value;
            Point imagePoint = link.TranslatePoint(new Point(8, 8), window)!.Value;
            Point origin = link.TranslatePoint(default, window)!.Value;
            PixelRect region = new((int)origin.X, (int)origin.Y, (int)link.Bounds.Width, (int)link.Bounds.Height);
            using WriteableBitmap before = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The unpressed Dashboard caption is unavailable.");
            window.MouseMove(captionPoint);
            window.MouseDown(captionPoint, button);
            Dispatcher.UIThread.RunJobs();
            link.IsFocused.Should().BeTrue();
            link.IsPressed.Should().BeFalse("native active hyperlink paint is independent of Button's left-button command state");
            ((ISolidColorBrush)link.Foreground!).Color.Should().Be(Colors.Red);
            using WriteableBitmap pressed = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The nonleft-active Dashboard caption is unavailable.");
            ReadDashboardFrameRegion(pressed, region).Should().NotEqual(ReadDashboardFrameRegion(before, region));
            window.MouseMove(imagePoint);
            Dispatcher.UIThread.RunJobs();
            ((ISolidColorBrush)link.Foreground!).Color.Should().Be(Colors.Red,
                "source Active survives moving from the caption to the image inside its label");
            Point outsidePoint = link.TranslatePoint(new Point(-1, link.Bounds.Height / 2), window)!.Value;
            window.MouseMove(outsidePoint);
            Dispatcher.UIThread.RunJobs();
            ((ISolidColorBrush)link.Foreground!).Color.Should().NotBe(Colors.Red,
                "the native Active state is cleared only when the captured pointer leaves the whole label client");
            link.Cursor!.ToString().Should().Contain(nameof(StandardCursorType.Arrow));
            window.MouseUp(captionPoint, button);
            Dispatcher.UIThread.RunJobs();
            ((ISolidColorBrush)link.Foreground!).Color.Should().Be(AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.PrimaryText));
            clicks.Should().Be(0);
            window.MouseDown(imagePoint, button);
            Dispatcher.UIThread.RunJobs();
            ((ISolidColorBrush)link.Foreground!).Color.Should().NotBe(Colors.Red,
                "the native image never acquires a hyperlink Active state");
            window.MouseUp(imagePoint, button);
            clicks.Should().Be(0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    [TestCase(9, 12, 6, 12)]
    [TestCase(14, 20, 9, 18)]
    [TestCase(20, 30, 13, 26)]
    public void Dashboard_link_caption_should_paint_at_the_native_cached_font_baseline(int fontPoints, int nativeAscent, int nativeInkTop, int nativeInkHeight)
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        AppSettings.Font = new GitExtensions.Shims.WinForms.Font("Segoe UI", fontPoints);
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 900, Height = 900, Content = dashboard, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light };
        Window? expectedWindow = null;
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border start = dashboard.FindControl<Border>("flpnlStart")!;
            DashboardLinkLabel clone = ((StackPanel)start.Child!).Children.OfType<DashboardLinkLabel>().ElementAt(2);
            Grid content = (Grid)clone.Content!;
            DashboardTextBlock caption = content.Children.OfType<DashboardTextBlock>().Single();
            caption.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Red);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            caption.FontSize.Should().Be(AvaloniaFontSettings.ToDeviceIndependentPixels(fontPoints));
            caption.PaintEmSize.Should().Be(Math.Ceiling(caption.FontSize));
            caption.ClipToBounds.Should().BeFalse("the anonymous renderer must not add a smaller clip than the source LinkLabel client");
            clone.ClipToBounds.Should().BeTrue("the native control client remains the paint boundary");
            if (OperatingSystem.IsWindows())
            {
                caption.PaintBaseline.Should().Be(nativeAscent,
                    "the native LinkLabel DrawToBitmap probe independently verifies this HFONT ascent");
            }

            Point origin = caption.TranslatePoint(default, window)!.Value;
            double rightEdge = start.TranslatePoint(new Point(start.Bounds.Width, 0), window)!.Value.X;
            PixelRect region = new((int)origin.X, (int)origin.Y,
                (int)Math.Floor(Math.Min(caption.Bounds.Width, rightEdge - origin.X)),
                (int)(clone.Bounds.Height - clone.Padding.Top - clone.Padding.Bottom));
            using WriteableBitmap actualFrame = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The Dashboard caption frame is unavailable.");
            PixelRect actualInk = FindDashboardInkBounds(ReadDashboardFrameRegion(actualFrame, region), region.Width, region.Height);
            actualInk.Width.Should().BeGreaterThan(0);
            if (OperatingSystem.IsWindows())
            {
                // Native probes verify real LinkLabel ink, independently of the baseline adapter.
                actualInk.Y.Should().Be(nativeInkTop - (int)clone.Padding.Top);
                actualInk.Height.Should().Be(nativeInkHeight,
                    "the actual caption must retain the native descender pixels inside its padded client");
            }

            using Avalonia.Media.TextFormatting.TextLayout expectedLayout = new(caption.Text!,
                new Avalonia.Media.Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight),
                Math.Ceiling(AvaloniaFontSettings.ToDeviceIndependentPixels(fontPoints)), caption.Foreground);
            double expectedBaseline = OperatingSystem.IsWindows()
                ? nativeAscent : expectedLayout.TextLines[0].Baseline;
            caption.PaintBaseline.Should().Be(expectedBaseline);
            DashboardCaptionInkProbe expectedCaption = new(expectedLayout, caption.Padding, expectedBaseline)
            {
                Width = caption.Bounds.Width,
                Height = caption.Bounds.Height,
                ClipToBounds = caption.ClipToBounds,
            };
            Canvas expectedCanvas = new() { Background = start.Background, Children = { expectedCaption } };
            // Preserve the actual framework's subpixel placement when flooring the sampled region.
            Canvas.SetLeft(expectedCaption, 20 + origin.X - Math.Floor(origin.X));
            Canvas.SetTop(expectedCaption, 20 + origin.Y - Math.Floor(origin.Y));
            expectedWindow = new Window { Width = caption.Bounds.Width + 40, Height = region.Height + 40, Content = expectedCanvas };
            expectedWindow.Show();
            Dispatcher.UIThread.RunJobs();
            expectedWindow.UpdateLayout();
            using WriteableBitmap expectedFrame = expectedWindow.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The independent caption baseline frame is unavailable.");
            PixelRect expectedRegion = new(20, 20, region.Width, region.Height);
            TestContext.Progress.WriteLine($"caption font={fontPoints} nativeAscent={nativeAscent} paintBaseline={caption.PaintBaseline} "
                + $"nativeInkTop={nativeInkTop - (int)clone.Padding.Top} actualInk={actualInk} nativeClientHeight={region.Height} "
                + $"bounds={caption.Bounds} origin={origin} clip={caption.ClipToBounds}");
            FindDashboardInkBounds(ReadDashboardFrameRegion(expectedFrame, expectedRegion), region.Width, region.Height)
                .Should().Be(actualInk,
                    "the actual caption must paint at the metric-selected baseline, not just report that value");
        }
        finally
        {
            expectedWindow?.Close();
            window.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_link_keyboard_focus_should_paint_only_the_native_caption_rectangle()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        // The headless App does not execute the desktop theme initialization.
        dashboard.Resources["GitExtensionsKnownColorControlTextBrush"] =
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Black);
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            window.Focus();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            link.IsFocused.Should().BeFalse("the baseline must not already contain keyboard focus cues");
            Point origin = link.TranslatePoint(default, window)!.Value;
            Image image = ((Grid)link.Content!).Children.OfType<Image>().Single();
            Point imageOrigin = image.TranslatePoint(default, window)!.Value;
            PixelRect imagePixels = new((int)imageOrigin.X, (int)imageOrigin.Y, 16, 16);
            Rect focus = link.CaptionFocusBounds;
            PixelRect captionPixels = new((int)(origin.X + focus.X), (int)(origin.Y + focus.Y),
                (int)focus.Width, (int)focus.Height);
            using WriteableBitmap before = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The unfocused Dashboard frame is unavailable.");
            link.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            link.IsFocused.Should().BeTrue();
            link.Classes.Contains(":focus-visible").Should().BeTrue();
            link.FocusAdorner.Should().BeNull("the full-button adorner is not native LinkLabel focus chrome");
            using WriteableBitmap focused = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The keyboard-focused Dashboard frame is unavailable.");
            ReadDashboardFrameRegion(focused, captionPixels).Should().NotEqual(ReadDashboardFrameRegion(before, captionPixels));
            ReadDashboardFrameRegion(focused, imagePixels).Should().Equal(ReadDashboardFrameRegion(before, imagePixels),
                "focusing the caption must not add a border around the image slot");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task Dashboard_link_hover_should_reset_on_exit_disable_and_source_refresh()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 550, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardLinkLabel link = (DashboardLinkLabel)dashboard.GetTestAccessor().Open;
            Point point = link.TranslatePoint(link.CaptionHitBounds.Center, window)!.Value;
            window.MouseMove(point);
            window.MouseMove(new Point(1, 1));
            await Task.Delay(link.HoverDelay + TimeSpan.FromMilliseconds(50));
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.ISolidColorBrush)link.Foreground!).Color.Should().Be(AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.PrimaryText));
            window.MouseMove(point);
            link.IsEnabled = false;
            await Task.Delay(link.HoverDelay + TimeSpan.FromMilliseconds(50));
            Dispatcher.UIThread.RunJobs();
            link.Classes.Contains(":native-mousehover").Should().BeFalse();
            link.IsEnabled = true;
            window.MouseMove(new Point(1, 1));
            window.MouseMove(point);
            dashboard.RefreshContent();
            await Task.Delay(link.HoverDelay + TimeSpan.FromMilliseconds(50));
            Dispatcher.UIThread.RunJobs();
            link.Classes.Contains(":native-mousehover").Should().BeFalse("recreating the source link must cancel its old pending hover");
            link.Parent.Should().BeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6i.126")]
    [TestCase(9)]
    [TestCase(14)]
    [TestCase(20)]
    public void Dashboard_headings_should_preserve_the_requested_font_and_paint_at_the_native_cached_em(int points)
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        AppSettings.Font = new GitExtensions.Shims.WinForms.Font("Segoe UI", points);
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 900, Height = 900, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DashboardTextBlock contribute = dashboard.FindControl<DashboardTextBlock>("lblContribute")!;
            DashboardTextBlock recent = dashboard.GetTestAccessor().Repositories
                .FindControl<DashboardTextBlock>("lblRecentRepositories")!;
            foreach (DashboardTextBlock heading in new[] { contribute, recent })
            {
                double requested = AvaloniaFontSettings.ToDeviceIndependentPixels(points + 5.5F);
                heading.FontSize.Should().Be(requested,
                    "the authored AppSettings font must not become a captured or quantized public dimension");
                heading.PaintEmSize.Should().Be(Math.Ceiling(requested));
                heading.PaintBaseline.Should().BeGreaterThan(0);
                heading.PaintBaseline.Should().BeLessThanOrEqualTo(heading.Bounds.Height);
            }

            using WriteableBitmap rendered = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The native-metric heading frame is unavailable.");
            contribute.Bounds.Width.Should().Be(Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(contribute, contribute.Text!).Width));
            contribute.Bounds.Height.Should().Be(Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(contribute, contribute.Text!).Height));
            Point origin = contribute.TranslatePoint(default, window)!.Value;
            PixelRect region = new((int)origin.X, (int)origin.Y, (int)contribute.Bounds.Width, (int)contribute.Bounds.Height);
            byte[] before = ReadDashboardFrameRegion(rendered, region);
            contribute.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Red);
            Dispatcher.UIThread.RunJobs();
            using WriteableBitmap recolored = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The live-recolored heading frame is unavailable.");
            ReadDashboardFrameRegion(recolored, region).Should().NotEqual(before,
                "a cached native-metric Skia layout must retain live source foreground changes");
        }
        finally
        {
            window.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_background_tile_should_stay_fixed_when_focus_scrolls_the_minimum_layout()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 200, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ScrollViewer scroll = (ScrollViewer)dashboard.Content!;
            scroll.Offset = default;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            double contentTop = layout.TranslatePoint(default, dashboard)!.Value.Y;
            scroll.Background.Should().BeOfType<ImageBrush>();
            layout.Background.Should().BeAssignableTo<ISolidColorBrush>()
                .Which.Color.Should().Be(Colors.Transparent);
            PixelRect backgroundRegion = new(0, 0, 20, 100);
            using WriteableBitmap before = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The unscrolled Dashboard backdrop is unavailable.");
            scroll.Offset = new Vector(0, 17);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            scroll.Offset.Y.Should().Be(17);
            layout.TranslatePoint(default, dashboard)!.Value.Y.Should().Be(contentTop - 17);
            using WriteableBitmap after = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The scrolled Dashboard backdrop is unavailable.");
            ReadDashboardFrameRegion(after, backgroundRegion).Should().Equal(ReadDashboardFrameRegion(before, backgroundRegion),
                "the source root tiled background retains its client origin while AutoScroll moves child controls");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_link_should_keep_the_whole_label_Click_route_including_its_image()
    {
        DashboardLinkLabel link = new()
        {
            Width = 160,
            Height = 21,
            Padding = new Thickness(24, 3, 3, 3),
            Content = new Grid
            {
                Children =
                {
                    new Image { Width = 16, Height = 16 },
                    new TextBlock { Text = "Clone repository", FontSize = 12 },
                },
            },
        };
        int clicked = 0;
        link.Click += (_, _) => clicked++;
        Window window = new() { Width = 300, Height = 120, Content = new StackPanel { Children = { link } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Point image = link.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseMove(image);
            window.MouseDown(image, MouseButton.Left);
            window.MouseUp(image, MouseButton.Left);
            clicked.Should().Be(1, "Dashboard subscribes Click, not LinkClicked, so the source image still invokes its command");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(669)]
    [TestCase(1000)]
    public void Dashboard_should_allocate_source_percentage_columns_in_whole_client_pixels(int width)
    {
        Dashboard dashboard = CreateDashboard();
        Window window = new() { Width = width, Height = 600, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            double remaining = layout.Bounds.Width - 213;
            layout.ColumnDefinitions[0].ActualWidth.Should().Be(Math.Floor(remaining * 7.142857 / 100));
            layout.ColumnDefinitions[1].ActualWidth.Should().Be(213);
            layout.ColumnDefinitions[2].ActualWidth.Should().Be(Math.Floor(remaining * 85.71428 / 100));
            dashboard.Margin.Should().Be(default(Thickness));
            CaptureNode tree = new AvaloniaControlTreeReader(dashboard, 1)
                .ReadPrimary(dashboard, new PixelSize(width, 600)).Root;
            tree.Margin!.Dip.Left.Should().Be(0);
            tree.Margin.Dip.Top.Should().Be(0);
            layout.Margin.Should().Be(default(Thickness));
            dashboard.FindControl<Control>("pnlLeft")!.Margin.Should().Be(default(Thickness));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_heading_should_use_native_text_height_and_original_column_defaults()
    {
        UserRepositoriesList control = new();
        Window window = new() { Width = 451, Height = 350, Content = control };
        try
        {
            window.Show();
            window.UpdateLayout();
            TextBlock heading = control.FindControl<TextBlock>("lblRecentRepositories")!;
            heading.Height.Should().Be(Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(heading, heading.Text!).Height));
            control.FindControl<Grid>("tableLayoutPanel1")!.Margin.Should().Be(default(Thickness));
            foreach (string field in new[] { "clmhdrPath", "clmhdrBranch", "clmhdrCategory" })
            {
                control.FindControl<Control>(field)!.Width.Should().Be(60);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_logo_should_keep_the_authored_PictureBox_frame_while_zooming_its_image()
    {
        Dashboard dashboard = CreateDashboard();
        dashboard.Resources["GitExtensionsControlForegroundBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Magenta);
        dashboard.Resources["GitExtensionsKnownColorControlTextBrush"] = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.White);
        Window window = new() { Width = 686, Height = 600, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            window.UpdateLayout();
            WinFormsControls.PictureBox logo = dashboard.FindControl<WinFormsControls.PictureBox>("pbLogo")!;
            ((Avalonia.Media.SolidColorBrush)dashboard.Foreground!).Color.Should().Be(Avalonia.Media.Colors.White);
            logo.Bounds.Size.Should().Be(new Size(185, 44));
            Image image = (Image)logo.Child!;
            logo.SizeMode.Should().Be(WinFormsControls.PictureBoxSizeMode.Zoom);
            image.Stretch.Should().Be(Avalonia.Media.Stretch.Fill);
            image.Bounds.Width.Should().BeLessThan(logo.Bounds.Width);
            image.Bounds.Height.Should().Be(logo.Bounds.Height);
            logo.SizeMode = WinFormsControls.PictureBoxSizeMode.CenterImage;
            logo.SizeMode.Should().Be(WinFormsControls.PictureBoxSizeMode.CenterImage);
            image.Stretch.Should().Be(Avalonia.Media.Stretch.None);
            logo.SizeMode = WinFormsControls.PictureBoxSizeMode.Normal;
            logo.SizeMode.Should().Be(WinFormsControls.PictureBoxSizeMode.Normal);
            image.HorizontalAlignment.Should().Be(Avalonia.Layout.HorizontalAlignment.Left);
            logo.SizeMode = WinFormsControls.PictureBoxSizeMode.Zoom;
            window.UpdateLayout();
            logo.Bounds.Size.Should().Be(new Size(185, 44));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(390)]
    [TestCase(540)]
    [TestCase(840)]
    public void Repository_auto_column_should_preserve_the_Designer_preferred_width_and_receive_surplus(int width)
    {
        UserRepositoriesList list = new();
        Window window = new() { Width = width, Height = 350, Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Grid table = list.FindControl<Grid>("tableLayoutPanel2")!;
            double columnWidth = Math.Max(445, width - 40);
            table.Bounds.Width.Should().Be(width - 40);
            table.ClipToBounds.Should().BeTrue("native child HWNDs cannot paint outside the table's client rectangle");
            table.ColumnDefinitions[0].ActualWidth.Should().Be(columnWidth);
            list.listView1.Bounds.Width.Should().Be(columnWidth);
            list.textBoxSearch.Bounds.Width.Should().Be(columnWidth - 6);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_tile_should_paint_the_live_hover_brush_when_hovered_or_selected_without_focus()
    {
        Repository repository = new(@"C:\repos\recent");
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(repository, "recent", "main", IsFavourite: false, IsAnchored: false)], []);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        TextBox otherInput = new();
        Window window = new() { Width = 700, Height = 400, Content = new StackPanel { Children = { list, otherInput } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBoxItem tile = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem);
            Grid paintedBounds = tile.GetVisualDescendants().OfType<Grid>()
                .Single(item => item.Classes.Contains("repository-tile-content"));
            list.HoverColor = Avalonia.Media.Colors.Cyan;
            window.MouseMove(tile.TranslatePoint(new Point(10, 10), window)!.Value);
            Dispatcher.UIThread.RunJobs();
            tile.IsPointerOver.Should().BeTrue();
            ((Avalonia.Media.SolidColorBrush)paintedBounds.Background!).Color.Should().Be(Avalonia.Media.Colors.Cyan);
            window.MouseMove(new Point(699, 399));
            list.listView1.SelectedItem = tile.Content;
            tile.Focus();
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.SolidColorBrush)paintedBounds.Background!).Color.Should().Be(Avalonia.Media.Colors.Cyan);
            otherInput.Focus();
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.SolidColorBrush)paintedBounds.Background!).Color.Should().Be(Avalonia.Media.Colors.Cyan);
            list.HoverColor = Avalonia.Media.Colors.Gold;
            Dispatcher.UIThread.RunJobs();
            ((Avalonia.Media.SolidColorBrush)paintedBounds.Background!).Color.Should().Be(Avalonia.Media.Colors.Gold);
            tile.FocusAdorner.Should().BeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_capture_should_read_live_colors_instead_of_overwriting_them_with_Designer_defaults()
    {
        UserRepositoriesList list = new();
        Window window = new() { Width = 451, Height = 283, Content = list };
        try
        {
            window.Show();
            list.HeaderColor = Avalonia.Media.Color.FromRgb(12, 34, 56);
            list.HeaderBackColor = Avalonia.Media.Color.FromRgb(78, 90, 12);
            list.ForeColor = Avalonia.Media.Color.FromRgb(34, 56, 78);
            list.MainBackColor = Avalonia.Media.Color.FromRgb(90, 12, 34);
            list.SearchBackColor = Avalonia.Media.Color.FromRgb(23, 45, 67);
            window.UpdateLayout();
            CaptureNode root = new AvaloniaControlTreeReader(list, 1)
                .ReadPrimary(list, PixelSize.FromSize(list.Bounds.Size, 1)).Root;
            CaptureNode heading = Nodes(root).Single(node => node.FieldName == "lblRecentRepositories");
            CaptureNode header = Nodes(root).Single(node => node.FieldName == "pnlHeader");
            heading.Colors.Foreground.Should().Be("#FF0C2238");
            header.Colors.Background.Should().Be("#FF4E5A0C");
            CaptureNode search = Nodes(root).Single(node => node.FieldName == "textBoxSearch");
            search.Colors.Background.Should().Be("#FF172D43");
            search.Colors.DisabledBackground.Should().Be("#FF172D43");
            Nodes(root).Single(node => node.FieldName == "listView1").Colors.Foreground.Should().Be("#FF22384E");
            CaptureNode repositoryList = Nodes(root).Single(node => node.FieldName == "listView1");
            repositoryList.ControlKind.Should().Be("list");
            repositoryList.Text.Should().BeEmpty();
            repositoryList.Selected.Should().BeNull();
            foreach (CaptureColumn column in repositoryList.Columns)
            {
                column.Colors.Foreground.Should().Be("#FF22384E");
                column.Colors.Border.Should().BeNull();
                column.Colors.SelectionBackground.Should().NotBeNull();
                column.Colors.SelectionForeground.Should().NotBeNull();
            }

            foreach (string field in new[] { "menuStripRecentMenu", "mnuTop" })
            {
                CaptureNode menu = Nodes(root).Single(node => node.FieldName == field);
                menu.Colors.Foreground.Should().Be("#FF22384E");
                menu.Colors.Background.Should().Be("#FF5A0C22");
                menu.Colors.Border.Should().BeNull("native menu items expose no border-color property");
            }
        }
        finally
        {
            window.Close();
        }

        return;

        static IEnumerable<CaptureNode> Nodes(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Nodes(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Dashboard_should_scroll_the_source_minimum_layout_instead_of_clipping_commands()
    {
        RepositoryHistorySnapshot snapshot = new([], []);
        Dashboard dashboard = CreateDashboard();
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));
        Window window = new() { Width = 686, Height = 358, Content = dashboard };
        try
        {
            window.Show();
            dashboard.RefreshContent();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Border start = dashboard.FindControl<Border>("flpnlStart")!;
            Border contribute = dashboard.FindControl<Border>("flpnlContribute")!;
            Grid layout = dashboard.FindControl<Grid>("tableLayoutPanel1")!;
            Button clone = ((StackPanel)start.Child!).Children.OfType<Button>().ElementAt(2);
            ScrollViewer scroll = dashboard.GetVisualDescendants().OfType<ScrollViewer>().First();
            start.MinHeight.Should().BeGreaterThan(0);
            contribute.Height.Should().BeGreaterThan(0);
            layout.MinHeight.Should().Be(68 + start.MinHeight + contribute.Height);
            scroll.Extent.Height.Should().BeGreaterThan(scroll.Viewport.Height);
            AvaloniaControlTreeReader.GetSourceClientSize(dashboard).Should().Be(scroll.Viewport);
            CaptureNode captureRoot = new AvaloniaControlTreeReader(dashboard, 1)
                .ReadPrimary(dashboard, PixelSize.FromSize(scroll.Viewport, 1)).Root;
            captureRoot.BoundsDip.Width.Should().Be((decimal)scroll.Viewport.Width);
            captureRoot.ClientSizeDip.Width.Should().Be((decimal)scroll.Viewport.Width);
            clone.Bounds.Height.Should().BeGreaterThan(0);
            clone.TranslatePoint(default, start)!.Value.Y.Should().BeGreaterThan(0);
            Grid content = (Grid)clone.Content!;
            Image image = content.Children.OfType<Image>().Single();
            image.TranslatePoint(default, clone)!.Value.Should().Be(
                new Point(2, Math.Floor((clone.Bounds.Height - image.Height) / 2)),
                "native Label image placement is independent of the caption's padded client");
            content.Children.OfType<TextBlock>().Single().Text.Should().Be("Clone repository");

            // Rehost at a larger client size; the headless window does not resize like a desktop window.
            window.Content = null;
            window.Close();
            window = new Window { Width = 686, Height = layout.MinHeight + 100, Content = dashboard };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            scroll.Extent.Height.Should().BeLessThanOrEqualTo(scroll.Viewport.Height);
            AvaloniaControlTreeReader.GetSourceClientSize(dashboard).Should().Be(scroll.Viewport);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Repository_list_should_focus_its_first_input_and_publish_its_runtime_foreground()
    {
        UserRepositoriesList list = new();
        Button otherInput = new() { Content = "Other input" };
        Window window = new() { Content = new StackPanel { Children = { list, otherInput } } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            // Focus is forwarded to the first child, so the container itself loses focus.
            list.Focus();
            list.textBoxSearch.IsFocused.Should().BeTrue();
            list.textBoxSearch.PlaceholderText.Should().BeNull();
            otherInput.Focus();
            list.textBoxSearch.PlaceholderText.Should().Be("Search repositories...");
            Avalonia.Media.Color foreground = Avalonia.Media.Color.FromRgb(12, 34, 56);
            list.ForeColor = foreground;
            ((Avalonia.Media.SolidColorBrush)list.Foreground!).Color.Should().Be(foreground);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Repository_list_should_create_the_original_controller_lazily_from_its_owning_form()
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IRepositoryCurrentBranchNameCache cache = Substitute.For<IRepositoryCurrentBranchNameCache>();
        commands.GetService(typeof(IRepositoryCurrentBranchNameCache)).Returns(cache);
        using RepositoryListOwner owner = new(commands);
        UserRepositoriesList list = new();
        owner.Content = list;
        PropertyInfo controller = typeof(UserRepositoriesList).GetProperty("Controller", BindingFlags.NonPublic | BindingFlags.Instance)!;

        object? first = controller.GetValue(list);
        object? second = controller.GetValue(list);

        first.Should().BeOfType<UserRepositoriesListController>();
        second.Should().BeSameAs(first);
        commands.Received(1).GetService(typeof(IRepositoryCurrentBranchNameCache));
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public async Task Repository_list_should_show_shared_recent_favourite_and_branch_data()
    {
        Repository recent = new(@"C:\repos\recent");
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot =
            new RepositoryHistorySnapshot(
                [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
                [new RepositoryHistoryEntry(favourite, "favourite", "feature", IsFavourite: true, IsAnchored: false)]);
        IUserRepositoriesListController controller = CreateController(snapshot);
        IRepositoryHistoryUIService history = CreateHistory(snapshot);
        UserRepositoriesList list = new();

        Initialize(list, controller, history);
        list.ShowRecentRepositories(reloadData: false);

        list.listView1.Items.OfType<UserRepositoriesList.RepositoryGroupItem>().Select(row => row.Name)
            .Should().Contain("Recent repositories", "Team");
        await WaitForBranchesAsync(list, "main", "feature");
        list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Select(row => row.BranchName)
            .Should().Contain("main", "feature");

        list.textBoxSearch.Text = "feature";

        list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
            .Should().ContainSingle(row => row.Repository.Repo.Path == favourite.Path);
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Recent_repositories_should_show_the_task_link_without_hover()
    {
        Repository recent = new(@"C:\repos\recent");
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
            []);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Button task = list.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("dashboard-group-action"));
            task.IsEffectivelyVisible.Should().BeTrue();
            task.Bounds.Width.Should().BeGreaterThan(0);
            Grid header = (Grid)task.Parent!;
            window.MouseMove(header.TranslatePoint(new Point(20, 10), window)!.Value);
            window.MouseMove(new Point(window.Bounds.Width - 1, window.Bounds.Height - 1));
            Dispatcher.UIThread.RunJobs();
            task.IsEffectivelyVisible.Should().BeTrue();

            Point point = task.TranslatePoint(new Point(task.Bounds.Width / 2, task.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            ContextMenu menu = list.FindControl<ContextMenu>("contextMenuStripCategory")!;
            menu.IsOpen.Should().BeTrue();
            list.FindControl<MenuItem>("tsmiCategoryClear")!.IsVisible.Should().BeTrue();
            list.FindControl<MenuItem>("tsmiCategoryDelete")!.IsVisible.Should().BeFalse();
            menu.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Category_header_action_should_remain_enabled_and_hover_color_should_be_applied()
    {
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [],
            [new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Content = list };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Button categoryAction = list.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Classes.Contains("dashboard-group-action"));
            categoryAction.IsEffectivelyEnabled.Should().BeTrue();
            categoryAction.IsVisible.Should().BeFalse();
            Grid groupHeader = (Grid)categoryAction.Parent!;
            groupHeader.Children.OfType<Border>().Single().Bounds.Width.Should().BeGreaterThan(0);
            window.MouseMove(groupHeader.TranslatePoint(new Point(20, 10), window)!.Value);
            Dispatcher.UIThread.RunJobs();
            categoryAction.IsVisible.Should().BeTrue();
            window.MouseMove(categoryAction.TranslatePoint(new Point(categoryAction.Bounds.Width / 2, 10), window)!.Value);
            Dispatcher.UIThread.RunJobs();
            categoryAction.IsVisible.Should().BeTrue("moving onto the task link must not dismiss it");
            window.MouseMove(new Point(window.Bounds.Width - 1, window.Bounds.Height - 1));
            Dispatcher.UIThread.RunJobs();
            categoryAction.IsVisible.Should().BeFalse();

            window.MouseMove(groupHeader.TranslatePoint(new Point(20, 10), window)!.Value);
            Dispatcher.UIThread.RunJobs();
            Point actionPoint = categoryAction.TranslatePoint(new Point(categoryAction.Bounds.Width / 2, 10), window)!.Value;
            window.MouseDown(actionPoint, MouseButton.Left);
            window.MouseUp(actionPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            ContextMenu categoryMenu = list.FindControl<ContextMenu>("contextMenuStripCategory")!;
            categoryMenu.IsOpen.Should().BeTrue("the native group task opens its category menu");
            list.FindControl<MenuItem>("tsmiCategoryRename")!.IsVisible.Should().BeTrue();
            list.FindControl<MenuItem>("tsmiCategoryDelete")!.IsVisible.Should().BeTrue();
            list.FindControl<MenuItem>("tsmiCategoryClear")!.IsVisible.Should().BeFalse();
            categoryMenu.Close();

            Avalonia.Media.Color hoverColor = Avalonia.Media.Color.FromRgb(1, 2, 3);
            list.HoverColor = hoverColor;
            ((Avalonia.Media.SolidColorBrush)list.Resources["DashboardRepositoryHoverBrush"]!).Color
                .Should().Be(hoverColor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public void Repository_list_should_keep_favorites_without_a_named_group(string? category)
    {
        Repository recent = new(@"C:\repos\recent");
        Repository favourite = new(@"C:\repos\favourite") { Category = category };
        Repository uncategorized = new(@"C:\repos\uncategorized");
        Repository emptyCategory = new(@"C:\repos\empty") { Category = string.Empty };
        Repository categorized = new(@"C:\repos\categorized") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
            [new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false),
             new RepositoryHistoryEntry(uncategorized, "uncategorized", "main", IsFavourite: true, IsAnchored: false),
             new RepositoryHistoryEntry(emptyCategory, "empty", "main", IsFavourite: true, IsAnchored: false),
             new RepositoryHistoryEntry(categorized, "categorized", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));

        list.ShowRecentRepositories(reloadData: false);

        UserRepositoriesList.RepositoryListItem[] items = [.. list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()];
        items.Should().HaveCount(5);
        UserRepositoriesList.RepositoryListItem unmatched = items.Single(item => ReferenceEquals(item.Repository.Repo, favourite));
        unmatched.IsFavourite.Should().BeTrue();
        unmatched.Group.IsRecentGroup.Should().BeFalse();
        items.Single(item => ReferenceEquals(item.Repository.Repo, uncategorized)).Group.Should().BeSameAs(unmatched.Group);
        items.Single(item => ReferenceEquals(item.Repository.Repo, emptyCategory)).Group.Should().BeSameAs(unmatched.Group);
        items.Single(item => ReferenceEquals(item.Repository.Repo, recent)).Group.IsRecentGroup.Should().BeTrue();
        items.Single(item => ReferenceEquals(item.Repository.Repo, categorized)).Group.Name.Should().Be("Team");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase("main")]
    [TestCase("")]
    public void Categorized_repository_should_use_the_source_tile_geometry_and_star_overlay(string branchName)
    {
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [],
            [new RepositoryHistoryEntry(favourite, "favourite", branchName, IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Content = list };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            ListBoxItem container = list.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem);
            Grid row = container.GetVisualDescendants().OfType<Grid>()
                .Single(grid => grid.Classes.Contains("repository-tile-content"));
            row.MinHeight.Should().Be(48);
            row.Width.Should().Be(((UserRepositoriesList.RepositoryListItem)container.Content!).TileSize.Width - 4);
            row.Margin.Should().Be(new Thickness(2, 1));
            Image[] images = [.. row.Children.OfType<Image>()];

            images.Should().HaveCount(2);
            images.Single(image => ReferenceEquals(image.Source, GitUI.Properties.Images.DashboardFolderGit))
                .Width.Should().Be(GitUI.Properties.Images.DashboardFolderGit.Size.Width);
            images.Single(image => ReferenceEquals(image.Source, GitUI.Properties.Images.Star))
                .Width.Should().Be(16);
            images.Should().ContainSingle(image => ReferenceEquals(image.Source, GitUI.Properties.Images.Star));
            images[0].Source.Should().BeSameAs(GitUI.Properties.Images.Star);
            row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "favourite").FontWeight
                .Should().Be(Avalonia.Media.FontWeight.Normal);
            // The source binder adds only path and branch subitems, not a category text row.
            row.GetVisualDescendants().OfType<TextBlock>().Should().HaveCount(2);
            row.GetVisualDescendants().OfType<TextBlock>().Should().NotContain(text => text.Text == "Team");
            row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == branchName)
                .IsVisible.Should().Be(!string.IsNullOrWhiteSpace(branchName));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Appearance_changes_should_repaint_existing_tiles_without_reloading_or_clearing_selection()
    {
        Repository repository = new(@"C:\repos\recent");
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(repository, "recent", "main", IsFavourite: false, IsAnchored: false)], []);
        IUserRepositoriesListController controller = CreateController(snapshot);
        UserRepositoriesList list = new();
        Initialize(list, controller, CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            list.listView1.SelectedItem = list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Single();
            object selected = list.listView1.SelectedItem;
            TextBlock caption = list.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "recent");
            TextBlock branch = list.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "main");
            controller.ClearReceivedCalls();

            list.ForeColor = Avalonia.Media.Colors.Red;
            list.BranchNameColor = Avalonia.Media.Colors.Green;
            list.FavouriteColor = Avalonia.Media.Colors.Gold;
            list.HoverColor = Avalonia.Media.Colors.Cyan;

            list.listView1.SelectedItem.Should().BeSameAs(selected);
            ((Avalonia.Media.SolidColorBrush)caption.Foreground!).Color.Should().Be(Avalonia.Media.Colors.Red);
            ((Avalonia.Media.SolidColorBrush)branch.Foreground!).Color.Should().Be(Avalonia.Media.Colors.Green);
            controller.DidNotReceive().PreRenderRepositories(Arg.Any<string>());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Initial_palette_assignments_should_paint_their_declared_defaults()
    {
        UserRepositoriesList list = new();
        list.MainBackColor = list.MainBackColor;
        list.SearchBackColor = list.SearchBackColor;
        list.HeaderColor = list.HeaderColor;
        TextBlock heading = list.FindControl<TextBlock>("lblRecentRepositories")!;

        ((Avalonia.Media.SolidColorBrush)list.Background!).Color.Should().Be(list.MainBackColor);
        ((Avalonia.Media.SolidColorBrush)list.listView1.Background!).Color.Should().Be(list.MainBackColor);
        ((Avalonia.Media.SolidColorBrush)list.textBoxSearch.Background!).Color.Should().Be(list.SearchBackColor);
        ((Avalonia.Media.SolidColorBrush)heading.Foreground!).Color.Should().Be(list.HeaderColor);
        heading.FontFamily.Name.Should().Be(AppSettings.Font.Name);
        heading.FontSize.Should().Be(AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size + 5.5F));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    public void Repository_tile_should_measure_its_source_width_when_no_minimum_is_configured()
    {
        int originalMinimum = AppSettings.RecentReposComboMinWidth;
        try
        {
            AppSettings.RecentReposComboMinWidth.Value = 0;
            const string caption = "a deliberately long repository caption used for source-sized dashboard tiles";
            Repository repository = new(@"C:\repos\long");
            RepositoryHistorySnapshot snapshot = new(
                [new RepositoryHistoryEntry(repository, caption, "main", IsFavourite: false, IsAnchored: false)],
                []);
            UserRepositoriesList list = new();
            Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
            list.ShowRecentRepositories(reloadData: false);
            Window window = new() { Width = 900, Height = 260, Content = list };

            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Grid row = list.GetVisualDescendants()
                    .OfType<ListBoxItem>()
                    .Single(item => item.Content is UserRepositoriesList.RepositoryListItem)
                    .GetVisualDescendants()
                    .OfType<Grid>()
                    .Single(grid => grid.Children.OfType<StackPanel>().Any());
                TextBlock captionProbe = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == caption);
                double measuredCaption = WinFormsTextMeasurer.MeasureTextRenderer(captionProbe, caption).Width;

                row.Width.Should().Be(Math.Ceiling(measuredCaption + GitUI.Properties.Images.DashboardFolderGit.Size.Width + 50) - 4);
                row.MinHeight.Should().BeGreaterThanOrEqualTo(48);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            AppSettings.RecentReposComboMinWidth.Value = originalMinimum;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Repository_groups_should_collapse_without_opening_a_hidden_selected_repository(bool recentGroup)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        string path = FindRepositoryRoot();
        GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), path);
        GitUICommands commands = new(services, module);
        Repository recent = new(path);
        Repository favourite = new(path) { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(recent, "recent", "main", IsFavourite: false, IsAnchored: false)],
            [new RepositoryHistoryEntry(favourite, "favourite", "main", IsFavourite: true, IsAnchored: false)]);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        int opened = 0;
        list.GitModuleChanged += (_, _) => opened++;
        RepositoryListOwner window = new(commands) { Content = list, Width = 700, Height = 500 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            ListBox repositories = list.listView1;
            var selected = repositories.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                .Single(item => item.IsFavourite != recentGroup);
            repositories.SelectedItem = selected;
            ListBoxItem tile = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => ReferenceEquals(item.Content, selected));
            ListBoxItem other = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem && !ReferenceEquals(item.Content, selected));
            ToggleButton[] toggles = [.. list.GetVisualDescendants().OfType<ToggleButton>()
                .Where(button => button.Classes.Contains("dashboard-group-toggle"))];
            toggles.Should().HaveCount(2);
            ToggleButton toggle = toggles.Single(button => button.Tag is UserRepositoriesList.RepositoryGroupItem group && group.IsRecentGroup == recentGroup);
            toggle.IsChecked.Should().BeTrue();
            PathIcon arrow = toggle.GetVisualDescendants().OfType<PathIcon>().Single();
            double arrowRight = arrow.TranslatePoint(new Point(arrow.Bounds.Width, 0), toggle)!.Value.X;
            (toggle.Bounds.Width - arrowRight).Should().BeInRange(0, 5, "the native collapse indicator sits at the right edge of the group heading");
            tile.IsVisible.Should().BeTrue();
            Click(toggle);
            Dispatcher.UIThread.RunJobs();
            using var collapsed = window.CaptureRenderedFrame();
            toggle.IsChecked.Should().BeFalse();
            tile.IsVisible.Should().BeFalse();
            other.IsVisible.Should().BeTrue();
            repositories.SelectedItem.Should().BeSameAs(selected);
            repositories.Focus().Should().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            opened.Should().Be(0, "a collapsed group's invisible selection must not open");

            Click(toggle);
            Dispatcher.UIThread.RunJobs();
            using var expanded = window.CaptureRenderedFrame();
            tile.IsVisible.Should().BeTrue();
            toggle.IsChecked.Should().BeTrue();
            repositories.Focus().Should().BeTrue();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            opened.Should().Be(1);
        }
        finally
        {
            window.Close();
        }

        void Click(Control button)
        {
            Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaTest]
    [TestCase("")]
    [TestCase(" ")]
    public void Repository_list_should_ignore_a_selected_repository_with_a_blank_path(string path)
    {
        Repository repository = new(path);
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(repository, "invalid", string.Empty, IsFavourite: false, IsAnchored: false)], []);
        IUserRepositoriesListController controller = CreateController(snapshot);
        UserRepositoriesList list = new();
        Initialize(list, controller, CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list };
        int opened = 0;
        list.GitModuleChanged += (_, _) => opened++;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            list.listView1.Focus();
            list.listView1.SelectedItem.Should().BeOfType<UserRepositoriesList.RepositoryListItem>();
            controller.ClearReceivedCalls();

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

            opened.Should().Be(0);
            controller.DidNotReceive().IsValidGitWorkingDir(Arg.Any<string>());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    [TestCase(false)]
    [TestCase(true)]
    public void Selecting_a_valid_dashboard_repository_should_raise_the_module_transition(bool drop)
    {
        string repositoryPath = FindRepositoryRoot();
        Repository repository = new(repositoryPath);
        RepositoryHistorySnapshot snapshot =
            new RepositoryHistorySnapshot(
                [new RepositoryHistoryEntry(repository, "selected", "main", IsFavourite: false, IsAnchored: false)],
                []);
        IUserRepositoriesListController controller = CreateController(snapshot);
        IRepositoryHistoryUIService history = CreateHistory(snapshot);
        IGitExecutorProvider executorProvider = Substitute.For<IGitExecutorProvider>();
        IGitExecutor executor = Substitute.For<IGitExecutor>();
        executor.WorkingDir.Returns(repositoryPath);
        executor.GetGitDirectory().Returns(Path.Join(repositoryPath, ".git"));
        executorProvider.GetExecutor(repositoryPath).Returns(executor);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IGitExecutorProvider)).Returns(executorProvider);
        UserRepositoriesList list = new();
        GitModuleEventArgs? transition = null;
        list.GitModuleChanged += (_, e) => transition = e;
        Initialize(list, controller, history);
        using RepositoryListOwner owner = new(commands) { Content = list };
        list.ShowRecentRepositories(reloadData: false);
        list.listView1.SelectedItem = list.listView1.Items
            .OfType<UserRepositoriesList.RepositoryListItem>()
            .Single();

        if (drop)
        {
            using DataTransfer data = new();
            IStorageFolder folder = Substitute.For<IStorageFolder>();
            folder.Path.Returns(new Uri(repositoryPath));
            data.Add(DataTransferItem.CreateFile(folder));
            list.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, list, default, KeyModifiers.None));
        }
        else
        {
            list.listView1.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
            });
        }

        transition.Should().NotBeNull();
        Path.TrimEndingDirectorySeparator(transition!.GitModule.WorkingDir)
            .Should().Be(Path.TrimEndingDirectorySeparator(repositoryPath));
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Single_clicking_a_valid_dashboard_repository_should_raise_the_module_transition()
    {
        string repositoryPath = FindRepositoryRoot();
        Repository repository = new(repositoryPath);
        RepositoryHistorySnapshot snapshot =
            new RepositoryHistorySnapshot(
                [new RepositoryHistoryEntry(repository, "selected", "main", IsFavourite: false, IsAnchored: false)],
                []);
        IUserRepositoriesListController controller = CreateController(snapshot);
        IRepositoryHistoryUIService history = CreateHistory(snapshot);
        IGitExecutorProvider executorProvider = Substitute.For<IGitExecutorProvider>();
        IGitExecutor executor = Substitute.For<IGitExecutor>();
        executor.WorkingDir.Returns(repositoryPath);
        executor.GetGitDirectory().Returns(Path.Join(repositoryPath, ".git"));
        executorProvider.GetExecutor(repositoryPath).Returns(executor);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IGitExecutorProvider)).Returns(executorProvider);
        UserRepositoriesList list = new();
        GitModuleEventArgs? transition = null;
        list.GitModuleChanged += (_, e) => transition = e;
        Initialize(list, controller, history);
        list.ShowRecentRepositories(reloadData: false);
        RepositoryListOwner window = new(commands)
        {
            Width = 560,
            Height = 260,
            Content = list,
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ListBoxItem repositoryRow = list.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem);
            Avalonia.Point clickPoint = Avalonia.VisualExtensions.TranslatePoint(
                repositoryRow,
                new Avalonia.Point(repositoryRow.Bounds.Width / 2, repositoryRow.Bounds.Height / 2),
                window) ?? throw new InvalidOperationException("The repository row position was not available.");

            window.MouseDown(clickPoint, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickPoint, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            transition.Should().NotBeNull("WinForms uses ItemActivation.OneClick for this list");
            Path.TrimEndingDirectorySeparator(transition!.GitModule.WorkingDir)
                .Should().Be(Path.TrimEndingDirectorySeparator(repositoryPath));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Dashboard_should_forward_one_repository_transition_after_history_reinitialization()
    {
        string repositoryPath = FindRepositoryRoot();
        Repository repository = new(repositoryPath);
        RepositoryHistorySnapshot snapshot =
            new RepositoryHistorySnapshot(
                [new RepositoryHistoryEntry(repository, "selected", "main", IsFavourite: false, IsAnchored: false)],
                []);
        IUserRepositoriesListController controller = CreateController(snapshot);
        IRepositoryHistoryUIService history = CreateHistory(snapshot);
        IGitExecutorProvider executorProvider = Substitute.For<IGitExecutorProvider>();
        IGitExecutor executor = Substitute.For<IGitExecutor>();
        executor.WorkingDir.Returns(repositoryPath);
        executor.GetGitDirectory().Returns(Path.Join(repositoryPath, ".git"));
        executorProvider.GetExecutor(repositoryPath).Returns(executor);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IGitExecutorProvider)).Returns(executorProvider);
        Dashboard dashboard = new();
        GitModuleEventArgs? transition = null;
        int transitionCount = 0;
        dashboard.GitModuleChanged += (_, e) =>
        {
            transition = e;
            transitionCount++;
        };
        Initialize(dashboard, controller, history);
        dashboard.userRepositoriesList.Initialize(history);
        dashboard.RefreshContent();
        UserRepositoriesList list = dashboard.userRepositoriesList;
        RepositoryListOwner window = new(commands)
        {
            Width = 960,
            Height = 700,
            Content = dashboard,
        };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ListBoxItem repositoryRow = list.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem);
            Avalonia.Point clickPoint = Avalonia.VisualExtensions.TranslatePoint(
                repositoryRow,
                new Avalonia.Point(repositoryRow.Bounds.Width / 2, repositoryRow.Bounds.Height / 2),
                window) ?? throw new InvalidOperationException("The repository row position was not available.");

            window.MouseDown(clickPoint, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickPoint, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            transitionCount.Should().Be(1);
            transition.Should().NotBeNull();
            Path.TrimEndingDirectorySeparator(transition!.GitModule.WorkingDir)
                .Should().Be(Path.TrimEndingDirectorySeparator(repositoryPath));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public async Task Attached_repository_list_should_replace_rows_after_history_changes()
    {
        Repository repository = new(@"C:\repos\recent");
        RepositoryHistorySnapshot initial =
            new RepositoryHistorySnapshot(
                [new RepositoryHistoryEntry(repository, "recent", BranchName: null, IsFavourite: false, IsAnchored: false)],
                []);
        RepositoryHistorySnapshot refreshed = new(
            [new RepositoryHistoryEntry(repository, "recent", "main", IsFavourite: false, IsAnchored: false)],
            []);
        IUserRepositoriesListController controller = CreateController(initial);
        IRepositoryHistoryUIService history = CreateHistory(initial);
        UserRepositoriesList list = new();
        Initialize(list, controller, history);
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ConfigureController(controller, refreshed);

            history.HistoryChanged += Raise.Event<EventHandler>();
            Dispatcher.UIThread.RunJobs();
            await WaitForBranchesAsync(list, "main");

            list.listView1.Items
                .OfType<UserRepositoriesList.RepositoryListItem>()
                .Select(item => item.BranchName)
                .Should().Contain("main");

            UserRepositoriesList.RepositoryListItem previous = list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Single();
            window.Content = null;
            RepositoryHistorySnapshot reattached = new(
                [new RepositoryHistoryEntry(repository, "recent", "reattached", IsFavourite: false, IsAnchored: false)],
                []);
            ConfigureController(controller, reattached);
            window.Content = list;
            await WaitForBranchesAsync(list, "reattached");

            previous.BranchName.Should().Be("main");
            list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Should().ContainSingle()
                .Which.Should().NotBeSameAs(previous);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task WaitForBranchesAsync(UserRepositoriesList list, params string[] expectedBranches)
    {
        for (int attempt = 0; attempt < 400; attempt++)
        {
            string[] branches = [.. list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().Select(item => item.BranchName)];
            if (expectedBranches.All(branches.Contains))
            {
                return;
            }

            await Task.Delay(10);
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Dashboard_should_preserve_the_original_translation_strings()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        Dashboard dashboard = CreateDashboard();

        dashboard.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(Dashboard), "_createRepository", "Text", "Create new repository");
        translation.Received(1).AddTranslationItem(
            nameof(Dashboard), "_openRepository", "Text", "Open repository");
        translation.Received(1).AddTranslationItem(
            nameof(Dashboard), "_donate", "Text", "Donate");
        translation.Received(1).AddTranslationItem(
            nameof(Dashboard), "_issues", "Text", "Issues");

        ITranslation repositoryTranslation = Substitute.For<ITranslation>();
        dashboard.GetTestAccessor().Repositories.AddTranslationItems(repositoryTranslation);
        repositoryTranslation.Received(1).AddTranslationItem(
            nameof(UserRepositoriesList),
            "mnuConfigure",
            "Text",
            "Recent repositories &settings");
        repositoryTranslation.Received(1).AddTranslationItem(
            nameof(UserRepositoriesList), "clmhdrPath", "Text", "Path");
        repositoryTranslation.Received(1).AddTranslationItem(
            nameof(UserRepositoriesList), "clmhdrBranch", "Text", "Branch");
        repositoryTranslation.Received(1).AddTranslationItem(
            nameof(UserRepositoriesList), "clmhdrCategory", "Text", "Category");
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Dashboard_repository_settings_should_remain_a_source_owned_menu_item()
    {
        Dashboard dashboard = CreateDashboard();
        RepositoryHistorySnapshot snapshot = new([], []);
        Initialize(dashboard, CreateController(snapshot), CreateHistory(snapshot));

        MenuItem configure = dashboard.GetTestAccessor().Repositories.mnuConfigure;

        configure.Header.Should().Be("Recent repositories _settings");
        dashboard.GetVisualDescendants().OfType<Button>()
            .Should().NotContain(button => button.Name == "mnuConfigure");
    }

    [AvaloniaTest]
    [Category("P4.5")]
    [TestCase(false)]
    [TestCase(true)]
    public void Repository_category_menu_should_assign_an_existing_category_through_the_original_controller(bool selectionChangesBeforeOpen)
    {
        Repository selected = new(@"C:\repos\selected");
        Repository categorized = new(@"C:\repos\categorized") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(selected, "selected", "main", IsFavourite: false, IsAnchored: false)],
            [new RepositoryHistoryEntry(categorized, "categorized", "feature", IsFavourite: true, IsAnchored: false)]);
        IUserRepositoriesListController controller = CreateController(snapshot);
        UserRepositoriesList list = new();
        Initialize(list, controller, CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        list.listView1.SelectedItem = list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>().First();

        Window window = new() { Width = 700, Height = 500, Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ListBoxItem tile = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem { IsFavourite: false });
            Point point = tile.TranslatePoint(new Point(20, 10), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            UserRepositoriesList.RepositoryListItem favourite = list.listView1.Items
                .OfType<UserRepositoriesList.RepositoryListItem>().Single(item => item.IsFavourite);
            if (selectionChangesBeforeOpen)
            {
                list.listView1.SelectedItem = favourite;
            }

            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            list.contextMenuStripRepository.IsOpen.Should().BeTrue();
            list.tsmiCategories.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            list.tsmiCategoryAdd.IsEnabled.Should().BeTrue();
            list.listView1.SelectedItem = favourite;
            MenuItem team = list.tsmiCategories.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "Team"));
            TopLevel popup = TopLevel.GetTopLevel(team)
                ?? throw new InvalidOperationException("The category popup is not attached.");
            Point target = team.TranslatePoint(new Point(team.Bounds.Width / 2, team.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(target, MouseButton.Left);
            popup.MouseUp(target, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            list.contextMenuStripRepository.IsOpen.Should().BeFalse();

            controller.Received(1).AssignCategoryAsync(selected, "Team");
        }
        finally
        {
            list.contextMenuStripRepository.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Category_delete_should_keep_the_offered_repositories_through_confirmation(bool confirm, bool reattach)
    {
        Repository offered = new(@"C:\repos\offered") { Category = "Team" };
        Repository replacement = new(@"C:\repos\replacement") { Category = "Team" };
        RepositoryHistorySnapshot snapshot = new([], [
            new RepositoryHistoryEntry(offered, "offered", "main", IsFavourite: true, IsAnchored: false),
            new RepositoryHistoryEntry(replacement, "replacement", "main", IsFavourite: true, IsAnchored: false)]);
        IUserRepositoriesListController controller = CreateController(snapshot);
        UserRepositoriesList list = new();
        Initialize(list, controller, CreateHistory(snapshot));
        list.textBoxSearch.Text = "offered";
        list.ShowRecentRepositories(reloadData: false);
        Grid root = new() { Children = { list } };
        Window window = new() { Width = 700, Height = 500, Content = root };
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo field = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? original = field.GetValue(null);
        host.Show(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Is<string>(text => text.Contains("Team")),
                Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button2)
            .Returns(_ =>
            {
                list.textBoxSearch.Text = "replacement";
                if (reattach)
                {
                    root.Children.Remove(list);
                    root.Children.Add(list);
                }

                Dispatcher.UIThread.RunJobs();
                return confirm ? WinFormsShims.DialogResult.Yes : WinFormsShims.DialogResult.No;
            });

        WinFormsShims.ShimHost.MessageBoxHost = host;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            list.listView1.Items.OfType<UserRepositoriesList.RepositoryListItem>()
                .Should().ContainSingle(item => ReferenceEquals(item.Repository.Repo, offered));
            Button action = list.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("dashboard-group-action"));
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextMenu menu = list.FindControl<ContextMenu>("contextMenuStripCategory")!;
            menu.IsOpen.Should().BeTrue();
            list.FindControl<MenuItem>("tsmiCategoryDelete")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            host.ReceivedCalls().Should().ContainSingle();
            controller.Received(confirm && !reattach ? 1 : 0).AssignCategoryAsync(offered, null);
            controller.DidNotReceive().AssignCategoryAsync(replacement, null);
        }
        finally
        {
            list.FindControl<ContextMenu>("contextMenuStripCategory")!.Close();
            window.Close();
            field.SetValue(null, original);
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Category_title_should_disable_unchanged_names_and_accept_a_new_name()
    {
        FormDashboardCategoryTitle form = new(["Team", "Personal"], "Team");
        Button ok = form.FindControl<Button>("btnOk")!;

        ok.IsEnabled.Should().BeFalse();
        form.FindControl<TextBox>("txtCategoryName")!.Text = "Release";
        Dispatcher.UIThread.RunJobs();
        ok.IsEnabled.Should().BeTrue();
        ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        form.Category.Should().Be("Release");
        form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.OK);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("", "Category name is required")]
    [TestCase("Personal", "Category name already exists")]
    public void Category_title_should_validate_one_native_attempt_and_keep_the_current_name(string rejected, string message)
    {
        using FormDashboardCategoryTitle form = new(["Team", "Personal"], "Team");
        Button ok = form.FindControl<Button>("btnOk")!;
        TextBox name = form.FindControl<TextBox>("txtCategoryName")!;
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo field = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? original = field.GetValue(null);
        host.Show(Arg.Is<WinFormsShims.IWin32Window>(value => ReferenceEquals(value, form)),
                  message, Arg.Any<string>(), WinFormsShims.MessageBoxButtons.OK,
                  WinFormsShims.MessageBoxIcon.Error, Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(_ =>
            {
                using InitializedTestForm validation = new();
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        form.ClickControl(ok);
                    }
                    finally
                    {
                        validation.DialogResult = WinFormsShims.DialogResult.OK;
                    }
                }, DispatcherPriority.ApplicationIdle);
                return validation.ShowDialog(form);
            });

        WinFormsShims.ShimHost.MessageBoxHost = host;
        try
        {
            form.Show();
            name.Text = "Some edit";
            ok.IsEnabled.Should().BeTrue();
            name.Text = "Team";
            ok.IsEnabled.Should().BeFalse();
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);

            name.Text = rejected;
            form.ClickControl(ok);

            host.ReceivedCalls().Should().ContainSingle();
            form.Category.Should().Be("Team");
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
            name.Text.Should().Be(rejected);
            name.Text = "Release";
            ok.IsEnabled.Should().BeTrue();

            form.ClickControl(ok);

            form.Category.Should().Be("Release");
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            form.Close();
            field.SetValue(null, original);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task Repository_menu_should_apply_actions_to_the_selected_history(bool favourite, bool clear)
    {
        using AppSettingsTestScope settings = new();
        using CommonTestUtils.GitModuleTestHelper repository = new(nameof(DashboardTests));
        Repository selected = new(repository.Module.WorkingDir);
        RepositoryHistoryEntry entry = new(selected, "selected", "main", favourite, IsAnchored: false);
        RepositoryHistorySnapshot snapshot = favourite ? new([], [entry]) : new([entry], []);
        UserRepositoriesList list = new();
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        list.ShowRecentRepositories(reloadData: false);
        Window window = new() { Width = 700, Height = 500, Content = list };
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenDirectory).Returns(true);
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        host.Show(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button2).Returns(WinFormsShims.DialogResult.Yes);
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        object? previousHost = hostField.GetValue(null);
        ILocalRepositoryManager history = LocalRepositoryHistory.Manager;
        try
        {
            await history.SaveRecentHistoryAsync([selected]);
            await history.SaveFavouriteHistoryAsync([selected]);
            WinFormsShims.ShimHost.OsShell = shell;
            WinFormsShims.ShimHost.MessageBoxHost = host;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            if (clear)
            {
                Button task = list.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("dashboard-group-action"));
                task.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                list.FindControl<MenuItem>("tsmiCategoryClear")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                host.ReceivedCalls().Should().ContainSingle();
            }
            else
            {
                OpenMenu();
                list.FindControl<MenuItem>("tsmiOpenFolder")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                shell.Received(1).TryLaunch(selected.Path, WinFormsShims.OsShellLaunchKind.OpenDirectory);
                list.contextMenuStripRepository.Close();
                Dispatcher.UIThread.RunJobs();
                OpenMenu();
                list.FindControl<MenuItem>("tsmiRemoveFromList")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }

            (await history.LoadRecentHistoryAsync()).Any(item => item.Path == selected.Path).Should().Be(favourite);
            (await history.LoadFavouriteHistoryAsync()).Any(item => item.Path == selected.Path).Should().Be(!favourite);
        }
        finally
        {
            shellField.SetValue(null, previousShell);
            hostField.SetValue(null, previousHost);
            list.contextMenuStripRepository.Close();
            list.FindControl<ContextMenu>("contextMenuStripCategory")!.Close();
            window.Close();
        }

        void OpenMenu()
        {
            ListBoxItem tile = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.Content is UserRepositoriesList.RepositoryListItem);
            Point point = tile.TranslatePoint(new Point(20, 10), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            list.contextMenuStripRepository.IsOpen.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Repository_drop_should_accept_exactly_one_existing_directory()
    {
        string directory = TestContext.CurrentContext.WorkDirectory;

        UserRepositoriesList list = new();
        Check([directory], DragDropEffects.Copy);
        Check([], DragDropEffects.None);
        Check([directory, directory], DragDropEffects.None);
        Check([Path.Join(directory, "missing")], DragDropEffects.None);
        return;

        void Check(string[] paths, DragDropEffects expected)
        {
            using DataTransfer data = new();
            foreach (string path in paths)
            {
                IStorageFile file = Substitute.For<IStorageFile>();
                file.Path.Returns(new Uri(path));
                data.Add(DataTransferItem.CreateFile(file));
            }

            DragEventArgs enter = new(DragDrop.DragEnterEvent, data, list, default, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Move,
            };
            list.RaiseEvent(enter);
            enter.DragEffects.Should().Be(expected);
            if (expected == DragDropEffects.None)
            {
                int opened = 0;
                list.GitModuleChanged += (_, _) => opened++;
                list.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, list, default, KeyModifiers.None));
                opened.Should().Be(0);
            }
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Dashboard_theme_should_preserve_the_original_light_palette()
    {
        DashboardTheme.Light.LogoBackColor.Should().Be(System.Drawing.Color.FromArgb(19, 122, 212));
        DashboardTheme.Light.StartBackColor.Should().Be(System.Drawing.Color.FromArgb(219, 235, 248));
        DashboardTheme.Light.ContributeBackColor.Should().Be(System.Drawing.Color.FromArgb(230, 241, 250));
        DashboardTheme.Light.SearchBackColor.Should().Be(System.Drawing.Color.FromArgb(248, 248, 255));
    }

    [AvaloniaTest]
    public void Dashboard_palette_should_accept_only_defined_roles_and_keep_the_selected_palette()
    {
        DashboardTheme light = DashboardTheme.Light;
        AvaloniaThemeResources.DashboardPaletteBrush(light, "LinkForeground").Color.Should().Be(
            AvaloniaThemeResources.ToMediaColor(light.PrimaryText));
        AvaloniaThemeResources.DashboardPaletteBrush(light, "LinkHoverForeground").Color.Should().Be(
            AvaloniaThemeResources.ToMediaColor(light.AccentedText));
        Action unknown = () => AvaloniaThemeResources.DashboardPaletteBrush(light, "Unknown");
        unknown.Should().Throw<ArgumentOutOfRangeException>();
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    public void Dashboard_dark_palette_should_resolve_current_system_colors_before_attachment_and_after_theme_change()
    {
        ThemeSettings originalSettings = ThemeModule.Settings;
        ThemeId originalId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalVisualStyle = AppSettings.UseSystemVisualStyle;
        ThemeId themeId = new("dashboard-runtime");
        IThemeRepository repository = Substitute.For<IThemeRepository>();
        repository.GetInvariantTheme().Returns(Theme.CreateDefaultTheme());
        repository.GetTheme(themeId, Arg.Any<IReadOnlyList<string>>()).Returns(
            CreateTheme(System.Drawing.Color.FromArgb(12, 34, 56)),
            CreateTheme(System.Drawing.Color.FromArgb(65, 43, 21)));
        try
        {
            AppSettings.ThemeId = themeId;
            AppSettings.ThemeVariations = [];
            AppSettings.UseSystemVisualStyle.Value = false;
            ThemeModule.TestAccessor.ReloadThemeSettings(repository);
            DashboardTheme dark = DashboardTheme.Dark;
            Dashboard dashboard = CreateDashboard();
            dashboard.RefreshContent();
            AssertSystemColors(dashboard, dark, Color.FromRgb(12, 34, 56));

            ThemeModule.TestAccessor.ReloadThemeSettings(repository);
            dashboard.RefreshContent();
            AssertSystemColors(dashboard, dark, Color.FromRgb(65, 43, 21));
        }
        finally
        {
            AppSettings.ThemeId = originalId;
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalVisualStyle;
            IThemeRepository originalRepository = Substitute.For<IThemeRepository>();
            originalRepository.GetInvariantTheme().Returns(originalSettings.InvariantTheme);
            originalRepository.GetTheme(Arg.Any<ThemeId>(), Arg.Any<IReadOnlyList<string>>()).Returns(originalSettings.Theme);
            ThemeModule.TestAccessor.ReloadThemeSettings(originalRepository);
        }

        return;

        Theme CreateTheme(System.Drawing.Color control)
            => new(
                new Dictionary<AppColor, System.Drawing.Color> { [AppColor.PanelBackground] = System.Drawing.Color.Black },
                new[]
                {
                    System.Drawing.KnownColor.Control, System.Drawing.KnownColor.ControlLight,
                    System.Drawing.KnownColor.ControlDark, System.Drawing.KnownColor.ControlDarkDark,
                    System.Drawing.KnownColor.WindowText, System.Drawing.KnownColor.ControlText, System.Drawing.KnownColor.GrayText,
                }.Select((color, index) => (color, value: System.Drawing.Color.FromArgb(control.R + index, control.G, control.B)))
                    .ToDictionary(pair => pair.color, pair => pair.value),
                themeId);

        static void AssertSystemColors(Dashboard dashboard, DashboardTheme dark, Color expectedControl)
        {
            SearchControl<string> search = new(_ => [], _ => { })
            {
                SearchBoxBorderStyle = GitExtensions.Shims.WinForms.BorderStyle.FixedSingle,
                SearchBoxBorderDefaultColor = System.Drawing.Color.FromKnownColor(System.Drawing.KnownColor.Control)
            };
            TextBox input = search.FindControl<TextBox>("txtSearchBox")!;
            ((Avalonia.Media.SolidColorBrush)((Border)input.Parent!).BorderBrush!).Color
                .Should().Be(expectedControl);
            Color start = ((ISolidColorBrush)dashboard.FindControl<Border>("flpnlStart")!.Background!).Color;
            start.Should().Be(expectedControl);
            UserRepositoriesList repositories = dashboard.FindControl<UserRepositoriesList>("userRepositoriesList")!;
            ((ISolidColorBrush)dashboard.Background!).Color.Should().Be(repositories.MainBackColor);
            (System.Drawing.KnownColor Name, System.Drawing.Color Palette, Color Applied)[] colors =
            [
                (System.Drawing.KnownColor.Control, dark.SearchBackColor, repositories.SearchBackColor),
                (System.Drawing.KnownColor.Control, dark.StartBackColor, start),
                (System.Drawing.KnownColor.ControlLight, dark.ContributeBackColor,
                    ((ISolidColorBrush)dashboard.FindControl<Border>("flpnlContribute")!.Background!).Color),
                (System.Drawing.KnownColor.ControlDark, dark.HeaderBackColor, repositories.HeaderBackColor),
                (System.Drawing.KnownColor.ControlDarkDark, dark.LogoBackColor,
                    ((ISolidColorBrush)dashboard.FindControl<WinFormsControls.Panel>("pnlLogo")!.Background!).Color),
                (System.Drawing.KnownColor.WindowText, dark.PrimaryText, repositories.ForeColor),
                (System.Drawing.KnownColor.ControlText, dark.PrimaryHeadingText, AvaloniaThemeResources.ToMediaColor(
                    AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, dark.PrimaryHeadingText.ToKnownColor()))),
                (System.Drawing.KnownColor.GrayText, dark.SecondaryHeadingText,
                    ((ISolidColorBrush)dashboard.FindControl<TextBlock>("lblContribute")!.Foreground!).Color),
            ];
            foreach ((System.Drawing.KnownColor name, System.Drawing.Color palette, Color applied) in colors)
            {
                palette.IsSystemColor.Should().BeTrue();
                palette.ToKnownColor().Should().Be(name);
                applied.Should().Be(AvaloniaThemeResources.ToMediaColor(ThemeModule.Settings.Theme.GetColor(name)));
            }
        }
    }

    [AvaloniaTest]
    [Category("P4.5")]
    public void Dashboard_layout_should_use_designer_authored_96_dpi_metrics()
    {
        Dashboard dashboard = CreateDashboard();
        WinFormsControls.TableLayoutPanel layout = dashboard.FindControl<WinFormsControls.TableLayoutPanel>("tableLayoutPanel1")!;
        WinFormsControls.Panel logo = dashboard.FindControl<WinFormsControls.Panel>("pnlLogo")!;

        layout.ColumnDefinitions.Should().HaveCount(4);
        layout.ColumnDefinitions[0].Width.Value.Should().BeApproximately(7.142857, 0.000001);
        layout.ColumnDefinitions[1].Width.Should().Be(new GridLength(213));
        layout.ColumnDefinitions[2].Width.Value.Should().BeApproximately(85.71428, 0.00001);
        layout.ColumnDefinitions[3].Width.Value.Should().BeApproximately(7.142857, 0.000001);
        logo.Padding.Should().Be(new Avalonia.Thickness(20, 0, 20, 14));
        dashboard.GetTestAccessor().Repositories.HeaderHeight.Should().Be(68);
    }

    [Test]
    [Category("P4.5")]
    public async Task User_repositories_controller_should_assign_remove_and_clear()
    {
        Repository beta = new(@"C:\repos\beta") { Category = "Team" };
        ILocalRepositoryManager manager = Substitute.For<ILocalRepositoryManager>();
        manager.AssignCategoryAsync(beta, "Release").Returns(Task.FromResult<IList<Repository>>([beta]));
        IInvalidRepositoryRemover remover = Substitute.For<IInvalidRepositoryRemover>();
        remover.ShowDeleteInvalidRepositoryDialog(beta.Path).Returns(true);
        IRepositoryCurrentBranchNameCache branchCache = Substitute.For<IRepositoryCurrentBranchNameCache>();
        UserRepositoriesListController controller = new(manager, remover, branchCache);

        await controller.AssignCategoryAsync(beta, "Release");
        controller.RemoveInvalidRepository(beta.Path).Should().BeTrue();
        controller.ClearCache();

        await manager.Received(1).AssignCategoryAsync(beta, "Release");
        remover.Received(1).ShowDeleteInvalidRepositoryDialog(beta.Path);
        branchCache.Received(1).InvalidateAll();
    }

    [Test]
    public void User_repositories_controller_should_read_and_refresh_the_supplied_history()
    {
        Repository recent = new(@"C:\repos\recent");
        Repository favourite = new(@"C:\repos\favourite") { Category = "Team" };
        Repository replacement = new(@"C:\repos\replacement");
        ILocalRepositoryManager manager = Substitute.For<ILocalRepositoryManager>();
        manager.LoadRecentHistoryAsync().Returns(Task.FromResult<IList<Repository>>([recent]),
            Task.FromResult<IList<Repository>>([replacement]));
        manager.LoadFavouriteHistoryAsync().Returns(Task.FromResult<IList<Repository>>([favourite]),
            Task.FromResult<IList<Repository>>([]));
        UserRepositoriesListController controller = new(manager, Substitute.For<IInvalidRepositoryRemover>(),
            Substitute.For<IRepositoryCurrentBranchNameCache>());

        (IReadOnlyList<RecentRepoInfo> recentItems, IReadOnlyList<RecentRepoInfo> favourites) = controller.PreRenderRepositories(string.Empty);
        recentItems.Select(item => item.Repo.Path).Should().Equal(recent.Path);
        favourites.Select(item => item.Repo.Path).Should().Equal(favourite.Path);
        (recentItems, favourites) = controller.PreRenderRepositories("recent");
        recentItems.Select(item => item.Repo.Path).Should().Equal(recent.Path);
        favourites.Should().BeEmpty();
        controller.ClearCache();
        (recentItems, favourites) = controller.PreRenderRepositories(string.Empty);
        recentItems.Select(item => item.Repo.Path).Should().Equal(replacement.Path);
        favourites.Should().BeEmpty();
    }

    private static IEnumerable<CaptureNode> EnumerateDashboardCaptureNodes(CaptureNode node)
        => node.Children.SelectMany(child => new[] { child }.Concat(EnumerateDashboardCaptureNodes(child)));

    private static byte[] ReadDashboardFrameRegion(WriteableBitmap frame, PixelRect region)
    {
        using ILockedFramebuffer framebuffer = frame.Lock();
        framebuffer.Format.BitsPerPixel.Should().Be(32);
        int rowBytes = region.Width * 4;
        byte[] pixels = new byte[rowBytes * region.Height];
        for (int row = 0; row < region.Height; row++)
        {
            Marshal.Copy(IntPtr.Add(framebuffer.Address,
                ((region.Y + row) * framebuffer.RowBytes) + (region.X * 4)),
                pixels, row * rowBytes, rowBytes);
        }

        return pixels;
    }

    private static PixelRect FindDashboardInkBounds(byte[] pixels, int width, int height)
    {
        int left = width;
        int top = height;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = ((y * width) + x) * 4;
                if (pixels[offset] != pixels[0] || pixels[offset + 1] != pixels[1]
                    || pixels[offset + 2] != pixels[2] || pixels[offset + 3] != pixels[3])
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        return right < left ? default : new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    private sealed class DashboardCaptionInkProbe(Avalonia.Media.TextFormatting.TextLayout layout, Thickness padding, double baseline) : Control
    {
        public override void Render(Avalonia.Media.DrawingContext context)
        {
            base.Render(context);

            // Shift the glyph draw origin, not the compositor transform of a rendered TextBlock.
            layout.Draw(context, new Point(padding.Left, padding.Top + baseline - layout.TextLines[0].Baseline));
        }
    }

    private static IRepositoryHistoryUIService CreateHistory(RepositoryHistorySnapshot snapshot)
    {
        IRepositoryHistoryUIService history = Substitute.For<IRepositoryHistoryUIService>();
        RepositoryHistoryTestHelper.SetSnapshot(history, snapshot);
        return history;
    }

    // parity-scaffolding: Exercise the real group and tile templates in both the state and theme runs.
    internal static void PopulatePreview(Control control)
    {
        UserRepositoriesList? list = control is Dashboard dashboard ? dashboard.userRepositoriesList : control as UserRepositoriesList;
        if (list is null)
        {
            return;
        }

        Repository repository = new(@"C:\repos\recent");
        RepositoryHistorySnapshot snapshot = new(
            [new RepositoryHistoryEntry(repository, "recent", "main", IsFavourite: false, IsAnchored: false)], []);
        Initialize(list, CreateController(snapshot), CreateHistory(snapshot));
        if (control is Dashboard owner)
        {
            owner.RefreshContent();
        }
        else
        {
            list.ShowRecentRepositories(reloadData: false);
        }
    }

    private static Dashboard CreateDashboard()
    {
        Dashboard dashboard = new();
        SetController(dashboard.userRepositoriesList, CreateController(new RepositoryHistorySnapshot([], [])));
        return dashboard;
    }

    private static void Initialize(Dashboard dashboard, IUserRepositoriesListController controller, IRepositoryHistoryUIService history)
    {
        SetController(dashboard.userRepositoriesList, controller);
        dashboard.userRepositoriesList.Initialize(history);
    }

    private static void Initialize(UserRepositoriesList list, IUserRepositoriesListController controller,
        IRepositoryHistoryUIService history)
    {
        SetController(list, controller);
        list.Initialize(history);
    }

    private static void SetController(UserRepositoriesList list, IUserRepositoriesListController controller)
    {
        // parity-scaffolding: Replace the original lazy controller without adding a production injection API.
        typeof(UserRepositoriesList).GetField("<Controller>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(list, controller);
    }

    private sealed class RepositoryListOwner : GitModuleForm
    {
        public RepositoryListOwner(IGitUICommands commands)
            : base(commands, enablePositionRestore: false)
        {
            InitializeComplete();
        }
    }

    private static IUserRepositoriesListController CreateController(RepositoryHistorySnapshot snapshot)
    {
        IUserRepositoriesListController controller = Substitute.For<IUserRepositoriesListController>();
        ConfigureController(controller, snapshot);
        controller.IsValidGitWorkingDir(Arg.Any<string>()).Returns(true);
        return controller;
    }

    private static void ConfigureController(IUserRepositoriesListController controller, RepositoryHistorySnapshot snapshot)
    {
        controller.PreRenderRepositories(Arg.Any<string>()).Returns(call =>
        {
            string filter = call.ArgAt<string>(0);
            IReadOnlyList<RepositoryHistoryEntry> recent = Filter(snapshot.Recent, filter);
            IReadOnlyList<RepositoryHistoryEntry> favourites = Filter(snapshot.Favourites, filter);
            foreach (RepositoryHistoryEntry entry in recent.Concat(favourites))
            {
                controller.GetCurrentBranchName(entry.Repository.Path).Returns(entry.BranchName ?? string.Empty);
            }

            return (CreateRecent(recent), CreateRecent(favourites));
        });

        static IReadOnlyList<RepositoryHistoryEntry> Filter(IReadOnlyList<RepositoryHistoryEntry> entries, string filter)
            => [.. entries.Where(entry => string.IsNullOrWhiteSpace(filter)
                || entry.Caption.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || entry.Repository.Path.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || (entry.BranchName?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false))];

        static IReadOnlyList<RecentRepoInfo> CreateRecent(IReadOnlyList<RepositoryHistoryEntry> entries)
            => [.. entries.Select(entry => new RecentRepoInfo(entry.Repository, topRepo: false, entry.IsAnchored)
            {
                Caption = entry.Caption,
            })];
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Join(directory.FullName, ".git")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The test checkout root was not found.");
    }
}
