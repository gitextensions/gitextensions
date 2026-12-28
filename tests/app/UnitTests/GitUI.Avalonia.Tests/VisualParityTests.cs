using System.Collections.Frozen;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.ParityCapture;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.Menus;
using GitUI.Compat;
using GitUI.LeftPanel;
using GitUI.Theming;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class VisualParityTests
{
    [SetUp]
    public void SetUp()
        => ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

    [AvaloniaTest]
    public void Application_fonts_should_follow_point_based_Git_Extensions_settings()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");
        WinFormsShims.Font originalUiFont = AppSettings.Font;
        WinFormsShims.Font originalCommitFont = AppSettings.CommitFont;
        WinFormsShims.Font originalFixedWidthFont = AppSettings.FixedWidthFont;
        WinFormsShims.Font originalMonospaceFont = AppSettings.MonospaceFont;

        try
        {
            AppSettings.Font = new WinFormsShims.Font(
                "Parity UI",
                10,
                WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
            AppSettings.CommitFont = new WinFormsShims.Font("Parity Commit", 9);
            AppSettings.FixedWidthFont = new WinFormsShims.Font("Parity Diff", 11);
            AppSettings.MonospaceFont = new WinFormsShims.Font("Parity Monospace", 8);

            AvaloniaFontSettings.ApplyAppSettings();

            GetResource<FontFamily>(application, "GitExtensionsUiFontFamily").Name.Should().Be("Parity UI");
            GetResource<double>(application, "GitExtensionsUiFontSize").Should().BeApproximately(40d / 3d, 0.001);
            GetResource<FontStyle>(application, "GitExtensionsUiFontStyle").Should().Be(FontStyle.Italic);
            GetResource<FontWeight>(application, "GitExtensionsUiFontWeight").Should().Be(FontWeight.Bold);
            GetResource<FontFamily>(application, "GitExtensionsCommitFontFamily").Name.Should().Be("Parity Commit");
            // Fixed-width families that are not installed keep their size and use the bundled fixed-pitch face.
            GetResource<FontFamily>(application, "GitExtensionsFixedWidthFontFamily").Should().BeSameAs(AvaloniaFontSettings.MonoFamily);
            GetResource<double>(application, "GitExtensionsFixedWidthFontSize").Should().BeApproximately(44d / 3d, 0.001);
            GetResource<FontFamily>(application, "GitExtensionsMonospaceFontFamily").Should().BeSameAs(AvaloniaFontSettings.MonoFamily);
            GetResource<double>(application, "GitExtensionsMonospaceFontSize").Should().BeApproximately(32d / 3d, 0.001);
        }
        finally
        {
            AppSettings.Font = originalUiFont;
            AppSettings.CommitFont = originalCommitFont;
            AppSettings.FixedWidthFont = originalFixedWidthFont;
            AppSettings.MonospaceFont = originalMonospaceFont;
            AvaloniaFontSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void Window_ambient_text_should_use_ControlText_while_inputs_use_WindowText()
    {
        TextBlock label = new() { Text = "Repository" };
        TextBox textBox = new() { Text = "gitextensions" };
        ComboBox comboBox = new() { ItemsSource = new[] { "main" }, SelectedIndex = 0 };
        StackPanel content = new();
        content.Children.Add(label);
        content.Children.Add(textBox);
        content.Children.Add(comboBox);
        Window window = new() { Width = 320, Height = 160, Content = content };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Color controlText = ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                ThemeModule.Settings,
                System.Drawing.KnownColor.ControlText));
            Color windowText = ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                ThemeModule.Settings,
                System.Drawing.KnownColor.WindowText));

            GetColor(window.Foreground).Should().Be(controlText);
            GetColor(label.Foreground).Should().Be(controlText);
            GetColor(textBox.Foreground).Should().Be(windowText);
            GetColor(comboBox.Foreground).Should().Be(windowText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Dialog_styles_should_use_WinForms_metrics_and_square_group_box_chrome()
    {
        Grid mainPanel = new()
        {
            Classes = { "gitextensions-dialog-main" },
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        HeaderedContentControl groupBox = new()
        {
            Classes = { "gitextensions-group-box" },
            Header = "Repository type",
            Content = new TextBlock { Text = "Personal repository" },
        };
        Button action = new()
        {
            Classes = { "gitextensions-dialog-action" },
            Content = "Clone",
        };
        mainPanel.Children.Add(groupBox);
        mainPanel.Children.Add(action);
        Grid.SetRow(action, 1);

        Window window = new()
        {
            Width = 400,
            Height = 220,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = mainPanel,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            Border frame = groupBox.GetVisualDescendants()
                .OfType<Border>()
                .Single(border => border.Name == "PART_GroupBoxFrame");
            ContentPresenter header = groupBox.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter");

            mainPanel.Margin.Should().Be(new Thickness(12));
            action.MinWidth.Should().Be(75);
            action.MinHeight.Should().Be(25);
            groupBox.Padding.Should().Be(new Thickness(8));
            frame.BorderThickness.Should().Be(new Thickness(1, 0, 1, 1));
            frame.CornerRadius.Should().Be(new CornerRadius(0));
            header.Content.Should().Be("Repository type");
            GetColor(frame.BorderBrush).Should().Be(Color.Parse("#E0E0E0"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Selection_palette_should_follow_the_configurable_Git_Extensions_colors()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");

        application.TryGetResource(
            "GitExtensionsSelectionBackgroundBrush",
            ThemeVariant.Light,
            out object? lightSelection).Should().BeTrue();
        application.TryGetResource(
            "GitExtensionsSelectionBackgroundBrush",
            ThemeVariant.Dark,
            out object? darkSelection).Should().BeTrue();

        lightSelection.Should().BeOfType<SolidColorBrush>()
            .Which.Color.Should().Be(Color.Parse("#C3C3FF"));
        darkSelection.Should().BeOfType<SolidColorBrush>()
            .Which.Color.Should().Be(Color.Parse("#00009B"));
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Desktop_menu_renderer_palette_should_match_WinForms()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");

        GetResourceBrushColor(application, "GitExtensionsMenuRenderedBackgroundBrush", ThemeVariant.Light)
            .Should().Be(Color.Parse("#FDFDFD"));
        GetResourceBrushColor(application, "GitExtensionsMenuRenderedBorderBrush", ThemeVariant.Light)
            .Should().Be(Color.Parse("#808080"));
        GetResourceBrushColor(application, "GitExtensionsMenuRenderedBackgroundBrush", ThemeVariant.Dark)
            .Should().Be(Color.Parse("#2F2F2F"));
        GetResourceBrushColor(application, "GitExtensionsMenuRenderedBorderBrush", ThemeVariant.Dark)
            .Should().Be(Color.Parse("#6B6B6B"));
    }

    [AvaloniaTest]
    public void Native_selection_should_not_reuse_the_configurable_editor_selection_palette()
    {
        AssertListAndTreeStyles(
            ThemeVariant.Light,
            Color.Parse("#0078D7"),
            Colors.White,
            Color.Parse("#C3C3FF"),
            Colors.Black);
        AssertListAndTreeStyles(
            ThemeVariant.Dark,
            Color.Parse("#2864B4"),
            Colors.Black,
            Color.Parse("#00009B"),
            Color.Parse("#F0F0F0"));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Checked_toggle_presenter_should_not_inherit_the_platform_accent()
    {
        foreach ((ThemeVariant theme, Color expected) in new[]
        {
            (ThemeVariant.Light, Color.Parse("#A0A0A0")),
            (ThemeVariant.Dark, Color.Parse("#4A4A4A")),
        })
        {
            ToggleButton toggle = new()
            {
                Content = "Checked",
                IsChecked = true,
            };
            Window window = new()
            {
                RequestedThemeVariant = theme,
                Content = toggle,
            };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                ContentPresenter presenter = toggle.GetVisualDescendants()
                    .OfType<ContentPresenter>()
                    .Single(control => control.Name == "PART_ContentPresenter");
                GetColor(toggle.Background).Should().Be(expected);
                GetColor(presenter.Background).Should().Be(expected,
                    "the rendered checked surface must use the deterministic Git Extensions palette");
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void FormBrowse_should_keep_all_main_sections_usable_at_its_source_authored_size()
    {
        CommitInfoPosition originalPosition = AppSettings.CommitInfoPosition;
        bool originalShowSplitView = AppSettings.ShowSplitViewLayout;
        try
        {
            AppSettings.CommitInfoPosition.Value = CommitInfoPosition.BelowList;
            AppSettings.ShowSplitViewLayout.Value = true;
            FormBrowse form = new()
            {
                Width = 923,
                Height = 573,
            };
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                form.MinWidth.Should().Be(0);
                form.MinHeight.Should().Be(0);
                GitUI.Compat.WinFormsControls.ToolStripContainer toolPanel = form.FindControl<GitUI.Compat.WinFormsControls.ToolStripContainer>("toolPanel")!;
                NativeToolStrip toolStripMain = form.FindControl<NativeToolStrip>("ToolStripMain")!;
                FilterToolBar toolStripFilters = form.FindControl<FilterToolBar>("ToolStripFilters")!;
                toolPanel.Bounds.Should().Be(new Rect(0, 27, 923, 546));
                // The native strip ends after Settings and gives its remaining row width
                // to filters. Text/font metrics may differ by platform; 812 was a stale
                // fixed-width assumption that forced every filter into overflow.
                form.toolStripMainHost.Bounds.Position.Should().Be(new Point(7, 0));
                form.toolStripMainHost.Bounds.Height.Should().Be(25);
                form.toolStripMainHost.Bounds.Width.Should().Be(toolStripMain.PreferredSize.Width);
                form.toolStripFiltersHost.Bounds.X.Should().Be(form.toolStripMainHost.Bounds.Right);
                NativeToolStrip scriptsToolbar = form.FindControl<NativeToolStrip>("ToolStripScripts")!;
                scriptsToolbar.Bounds.X.Should().Be(form.toolStripFiltersHost.Bounds.Right);
                scriptsToolbar.Bounds.Right.Should().BeLessThanOrEqualTo(toolPanel.Bounds.Width - 4);
                form.toolStripFiltersHost.Bounds.Height.Should().Be(toolStripFilters.Strip.PreferredSize.Height);
                form.toolStripFiltersOverflow.IsVisible.Should().BeTrue();
                NativeToolStrip filterItems = toolStripFilters.Strip;
                Control[] originalFilterItems = filterItems.Items.ToArray();
                filterItems.OverflowItems.Should().NotBeEmpty();
                filterItems.Items.Should().OnlyContain(item => item.Opacity == 1 && item.IsHitTestVisible);
                form.toolStripFiltersOverflow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                toolStripFilters.Parent.Should().BeSameAs(form.toolStripFiltersHost);
                filterItems.Opacity.Should().Be(1);
                filterItems.IsHitTestVisible.Should().BeTrue();
                filterItems.IsOverflowOpen.Should().BeTrue();
                Control[] displayedOverflow = filterItems.OverflowItems.Where(item => !NativeToolStrip.GetItemIsSeparator(item)).ToArray();
                displayedOverflow.Should().OnlyContain(item => item.GetVisualParent() == filterItems.OverflowContent);
                IconDropDownButton branchFilter = toolStripFilters.FindControl<IconDropDownButton>("tsddbtnBranchFilter")!;
                filterItems.GetItemPlacement(branchFilter).Should().Be(NativeToolStripItemPlacement.Overflow);
                branchFilter.IsEffectivelyVisible.Should().BeTrue();
                branchFilter.Flyout!.ShowAt(branchFilter);
                Dispatcher.UIThread.RunJobs();
                branchFilter.Flyout.IsOpen.Should().BeTrue();
                branchFilter.Flyout.Hide();
                filterItems.CloseOverflow();
                Dispatcher.UIThread.RunJobs();
                toolStripFilters.Parent.Should().BeSameAs(form.toolStripFiltersHost);
                filterItems.Items.Should().Equal(originalFilterItems);
                filterItems.Items.Should().OnlyContain(item => item.Opacity == 1 && item.IsHitTestVisible);
                Point settingsPosition = form.EditSettings.TranslatePoint(default, toolStripMain)!.Value;
                settingsPosition.X.Should().BeLessThan(toolStripMain.Bounds.Width);
                Point repoTreePosition = form.repoObjectsTree.TranslatePoint(new Point(), form)
                    ?? throw new InvalidOperationException("The repository tree position was not available.");
                repoTreePosition.X.Should().BeApproximately(7, 0.1);
                form.repoObjectsTree.Bounds.Width.Should().BeApproximately(258, 0.1);
                form.repoObjectsTree.Bounds.Width.Should().BeGreaterThan(0);
                form.RevisionGrid.Bounds.Width.Should().BeGreaterThan(0);
                form.RevisionGrid.Bounds.Height.Should().BeGreaterThan(0);
                form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(form.CommitInfoTabPage);
                form.CommitInfoTabControl.Bounds.Height.Should().BeGreaterThan(0);
                form.CommitInfoTabPage.Bounds.Height.Should().BeGreaterThanOrEqualTo(23);
                form.DiffTabPage.Bounds.Height.Should().BeGreaterThanOrEqualTo(23);
                form.TreeTabPage.Bounds.Height.Should().BeGreaterThanOrEqualTo(23);
                form.commitInfoBelowHost.Bounds.Height.Should().BeGreaterThan(0);
                Point commitHostPosition = form.commitInfoBelowHost.TranslatePoint(new Point(), form.CommitInfoTabControl)
                    ?? throw new InvalidOperationException("The commit-info host position was not available.");
                commitHostPosition.X.Should().BeLessThanOrEqualTo(1);
                form.RevisionInfo.Bounds.Height.Should().BeGreaterThan(0);

                form.CommitInfoTabControl.SelectedItem = form.DiffTabPage;
                Dispatcher.UIThread.RunJobs();
                form.fileStatusList.Bounds.Height.Should().BeGreaterThan(0);
                form.fileViewer.Bounds.Width.Should().BeGreaterThan(0);

                form.CommitInfoTabControl.SelectedItem = form.TreeTabPage;
                Dispatcher.UIThread.RunJobs();
                form.fileTree.Bounds.Height.Should().BeGreaterThan(0);

                GridSplitter[] splitters =
                [
                    .. form.GetVisualDescendants()
                        .OfType<GridSplitter>()
                        .Where(splitter => splitter.IsVisible),
                ];
                splitters.Where(splitter => splitter.ResizeDirection == GridResizeDirection.Columns)
                    .Should().HaveCount(2)
                    .And.OnlyContain(splitter => splitter.Bounds.Width == 6);
                splitters.Where(splitter => splitter.ResizeDirection == GridResizeDirection.Rows)
                    .Should().ContainSingle()
                    .Which.Bounds.Height.Should().Be(6);
                splitters.Should().OnlyContain(splitter => GetColor(splitter.Background) == Colors.Transparent);

                Menu menu = form.FindControl<Menu>("mainMenuStrip")
                    ?? throw new InvalidOperationException("The main menu was not created.");
                menu.Bounds.Height.Should().Be(27);
                GetColor(menu.Background).Should().Be(GetColor(form.Background));
                MenuItem[] visibleMenuItems = menu.Items.Cast<MenuItem>().Where(item => item.IsVisible).ToArray();
                visibleMenuItems.Should().OnlyContain(item => item.Bounds.Height == 19);
                Rect[] closedMenuItemBounds = visibleMenuItems.Select(item => item.Bounds).ToArray();
                form.commandsToolStripMenuItem.IsSubMenuOpen = true;
                Dispatcher.UIThread.RunJobs();
                visibleMenuItems.Select(item => item.Bounds).Should().Equal(closedMenuItemBounds);
                form.commitToolStripMenuItem.Bounds.Height.Should().Be(22);
                ItemsPresenter menuItemsPresenter = form.commitToolStripMenuItem
                    .GetVisualAncestors()
                    .OfType<ItemsPresenter>()
                    .Single(presenter => presenter.Name == "PART_ItemsPresenter");
                menuItemsPresenter.Margin.Should().Be(new Thickness(0));

                Border openMenuBorder = form.commandsToolStripMenuItem
                    .GetVisualDescendants()
                    .OfType<Border>()
                    .Single(border => border.Name == "PART_LayoutRoot");
                openMenuBorder.BorderThickness.Should().Be(new Thickness(1, 1, 1, 0));
                openMenuBorder.CornerRadius.Should().Be(new CornerRadius(0));
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitInfoPosition.Value = originalPosition;
            AppSettings.ShowSplitViewLayout.Value = originalShowSplitView;
        }
    }

    [AvaloniaTest]
    public void FormBrowse_should_use_the_source_authored_native_96_dpi_client_size()
    {
        FormBrowse form = new();

        form.Width.Should().Be(923);
        form.Height.Should().Be(573);
        form.MinWidth.Should().Be(0);
        form.MinHeight.Should().Be(0);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_tab_strip_should_paint_its_header_and_pages_like_the_native_tabs()
    {
        foreach ((ThemeVariant theme, Color header, Color selected, Color unselected) in new[]
        {
            (ThemeVariant.Light, Color.Parse("#FFFFFF"), Color.Parse("#F9F9F9"), Color.Parse("#F3F3F3")),
            (ThemeVariant.Dark, Color.Parse("#323232"), Color.Parse("#323232"), Color.Parse("#202020")),
        })
        {
            FormBrowse form = new()
            {
                Width = 923,
                Height = 573,
                RequestedThemeVariant = theme,
            };
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                ItemsPresenter headerItems = form.CommitInfoTabControl.GetVisualDescendants()
                    .OfType<ItemsPresenter>()
                    .Single(presenter => presenter.Name == "PART_ItemsPresenter");
                NativeTabStrip headerStrip = headerItems.GetVisualAncestors().OfType<NativeTabStrip>().Single();
                Border headerBackground = headerStrip.GetVisualAncestors().OfType<Border>().First();
                GetColor(headerBackground.Background).Should().Be(header);
                ContentPresenter contentHost = form.CommitInfoTabControl.GetVisualDescendants()
                    .OfType<ContentPresenter>()
                    .Single(presenter => presenter.Name == "PART_SelectedContentHost");
                contentHost.TranslatePoint(default, form.CommitInfoTabControl)!.Value.Y.Should().Be(29);
                Border selectedPage = form.CommitInfoTabPage.GetVisualDescendants()
                    .OfType<Border>()
                    .Single(border => border.Name == "PART_LayoutRoot");
                Border unselectedPage = form.DiffTabPage.GetVisualDescendants()
                    .OfType<Border>()
                    .Single(border => border.Name == "PART_LayoutRoot");
                GetColor(selectedPage.Background).Should().Be(selected);
                GetColor(unselectedPage.Background).Should().Be(unselected);
                TabItem[] pages = [form.CommitInfoTabPage, form.DiffTabPage, form.TreeTabPage];
                Dictionary<TabItem, (Point Origin, Rect Bounds)> allocations = [];
                Dictionary<TabItem, List<(bool IsSelected, Point HeaderOrigin)>> headerPositions =
                    pages.ToDictionary(page => page, _ => new List<(bool, Point)>());
                Point? expectedContentOrigin = null;
                Rect? expectedContentBounds = null;
                foreach (TabItem page in pages)
                {
                    form.CommitInfoTabControl.SelectedItem = page;
                    Dispatcher.UIThread.RunJobs();

                    Point contentOrigin = contentHost.TranslatePoint(default, form.CommitInfoTabControl)!.Value;
                    if (expectedContentOrigin is null)
                    {
                        expectedContentOrigin = contentOrigin;
                        expectedContentBounds = contentHost.Bounds;
                    }
                    else
                    {
                        contentOrigin.Should().Be(expectedContentOrigin.Value,
                            "changing the selected header must not resize or move the page content");
                        contentHost.Bounds.Should().Be(expectedContentBounds!.Value,
                            "changing the selected header must not resize or move the page content");
                    }

                    foreach (TabItem sibling in pages)
                    {
                        Point itemOrigin = sibling.TranslatePoint(default, form.CommitInfoTabControl)!.Value;
                        if (!allocations.TryAdd(sibling, (itemOrigin, sibling.Bounds)))
                        {
                            itemOrigin.Should().Be(allocations[sibling].Origin,
                                "selecting another tab must not move surrounding tab allocations");
                            sibling.Bounds.Should().Be(allocations[sibling].Bounds,
                                "selecting another tab must not resize surrounding tab allocations");
                        }

                        Border layoutRoot = sibling.GetVisualDescendants()
                            .OfType<Border>()
                            .Single(border => border.Name == "PART_LayoutRoot");
                        layoutRoot.Margin.Top.Should().Be(
                            ReferenceEquals(sibling, page) ? 0 : 2,
                            "raising one native tab must not raise or lower the sibling headers");
                        ContentPresenter headerContent = sibling.GetVisualDescendants()
                            .OfType<ContentPresenter>()
                            .Single(presenter => presenter.Name == "PART_ContentPresenter");
                        Visual[] headerVisuals = sibling.GetVisualDescendants().ToArray();
                        Image icon = headerVisuals.OfType<Image>().Should().ContainSingle().Subject;
                        icon.Source.Should().BeSameAs(sibling.Icon);
                        icon.Bounds.Size.Should().Be(new Size(16, 16));
                        TextBlock caption = headerVisuals.OfType<TextBlock>().Should().ContainSingle().Subject;
                        caption.Text.Should().Be((string?)sibling.Header);
                        icon.TranslatePoint(new Point(icon.Bounds.Width, 0), sibling)!.Value.X
                            .Should().BeLessThan(caption.TranslatePoint(default, sibling)!.Value.X);
                        headerPositions[sibling].Add((
                            ReferenceEquals(sibling, page),
                            headerContent.TranslatePoint(default, form.CommitInfoTabControl)!.Value));
                    }
                }

                foreach (TabItem page in pages)
                {
                    Point selectedHeader = headerPositions[page].Single(position => position.IsSelected).HeaderOrigin;
                    Point[] unselectedHeaders = headerPositions[page]
                        .Where(position => !position.IsSelected)
                        .Select(position => position.HeaderOrigin)
                        .ToArray();
                    unselectedHeaders.Should().OnlyContain(
                        position => Math.Abs(position.X - selectedHeader.X) < 0.001,
                        "selection raises the complete icon/caption without moving it horizontally");
                    unselectedHeaders.Should().OnlyContain(
                        position => Math.Abs(position.Y - unselectedHeaders[0].Y) < 0.001,
                        "surrounding tab contents retain the same vertical baseline");
                    selectedHeader.Y.Should().BeApproximately(unselectedHeaders[0].Y - 2, 0.001,
                        "the selected tab's icon and caption rise by the native two DIPs");
                }
            }
            finally
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void FormBrowse_toolbars_should_stay_in_the_source_single_overflow_row()
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            FormBrowse form = new()
            {
                Width = 1400,
                Height = 700,
                RequestedThemeVariant = theme,
            };
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                GitUI.Compat.WinFormsControls.ToolStripContainer toolPanel = form.FindControl<GitUI.Compat.WinFormsControls.ToolStripContainer>("toolPanel")!;
                NativeToolStrip mainToolbar = form.FindControl<NativeToolStrip>("ToolStripMain")!;
                mainToolbar.Bounds.Height.Should().Be(25);
                toolPanel.Bounds.Height.Should().Be(673);
                mainToolbar.GetVisualDescendants().OfType<Button>()
                    .Where(button => !ReferenceEquals(button, mainToolbar.OverflowButton))
                    .Should().OnlyContain(button => button.Bounds.Height <= 23);

                ComboBox[] editableInputs = form.GetVisualDescendants()
                    .OfType<ComboBox>()
                    .Where(combo => combo.Classes.Contains("gitextensions-toolbar-input"))
                    .ToArray();
                editableInputs.Should().HaveCount(2);
                foreach (ComboBox input in editableInputs)
                {
                    TextBox editor = input.GetVisualDescendants()
                        .OfType<TextBox>()
                        .Single(textBox => textBox.Name == "PART_EditableTextBox");
                    ScrollViewer textViewport = editor.GetVisualDescendants()
                        .OfType<ScrollViewer>()
                        .Single();
                    TextPresenter textPresenter = editor.GetVisualDescendants()
                        .OfType<TextPresenter>()
                        .Single();

                    input.Bounds.Height.Should().Be(23);
                    NativeToolStrip owner = input.GetVisualAncestors().OfType<NativeToolStrip>().First();
                    input.Bounds.Y.Should().Be(Math.Floor((owner.Bounds.Height - input.Bounds.Height) / 2),
                        "the fixed hosted combo is centered in its actual AutoSize owner row");
                    textViewport.Bounds.Height.Should().BeGreaterThanOrEqualTo(textPresenter.Bounds.Height);
                    Point presenterPosition = textPresenter.TranslatePoint(default, input)!.Value;
                    double topInset = presenterPosition.Y;
                    double bottomInset = input.Bounds.Height - presenterPosition.Y - textPresenter.Bounds.Height;
                    Math.Abs(topInset - bottomInset).Should().BeLessThanOrEqualTo(1);

                    Grid templateGrid = editor.GetVisualAncestors().OfType<Grid>().First();
                    templateGrid.ColumnDefinitions[1].Width.Should().Be(new GridLength(16));
                    PathIcon dropDownGlyph = input.GetVisualDescendants()
                        .OfType<PathIcon>()
                        .Single(icon => icon.Name == "DropDownGlyph");
                    dropDownGlyph.Bounds.Size.Should().Be(new Size(7, 5));
                }

                SplitButton[] splitButtons = form.GetVisualDescendants()
                    .OfType<SplitButton>()
                    .Where(button => button.IsVisible
                                     && button.Classes.Contains("gitextensions-toolbar-button"))
                    .ToArray();
                splitButtons.Should().HaveCount(10);
                splitButtons.Select(button => button.Name).Should().Contain("toolStripWorktrees");
                splitButtons.Select(button => button.Name).Should().Contain(nameof(form.toolStripButtonLevelUp));
                splitButtons.Select(button => button.Name).Should().Contain(nameof(form.userShell));
                foreach (SplitButton splitButton in splitButtons)
                {
                    Button primaryButton = splitButton.GetVisualDescendants()
                        .OfType<Button>()
                        .Single(button => button.Name == "PART_PrimaryButton");
                    Button secondaryButton = splitButton.GetVisualDescendants()
                        .OfType<Button>()
                        .Single(button => button.Name == "PART_SecondaryButton");
                    PathIcon arrow = secondaryButton.GetVisualDescendants()
                        .OfType<PathIcon>()
                        .Single();

                    NativeToolStrip owner = splitButton.GetVisualAncestors().OfType<NativeToolStrip>().First();
                    double itemHeight = owner.Bounds.Height - splitButton.Margin.Top - splitButton.Margin.Bottom;
                    splitButton.Bounds.Height.Should().Be(itemHeight);
                    primaryButton.Bounds.Height.Should().Be(itemHeight);
                    if (splitButton is NativeToolStripSplitButton { UseNativeToolStripLayout: true } nativeSplitButton)
                    {
                        // The main source ToolStrip reserves eleven pixels for its
                        // drop-down plus one splitter; the separate filter adapter
                        // has not opted into that source-specific implementation.
                        secondaryButton.Bounds.Width.Should().Be(11);
                        primaryButton.Bounds.Width.Should().Be(splitButton.Bounds.Width - 12);
                        primaryButton.Bounds.Should().Be(nativeSplitButton.ButtonBounds);
                        secondaryButton.Bounds.Should().Be(nativeSplitButton.DropDownButtonBounds);
                        Border splitter = splitButton.GetVisualDescendants()
                            .OfType<Border>()
                            .Single(border => border.Name == "SeparatorBorder");
                        splitter.Bounds.Should().Be(nativeSplitButton.SplitterBounds);
                    }
                    else
                    {
                        secondaryButton.Bounds.Width.Should().Be(13);
                    }

                    secondaryButton.Bounds.Height.Should().Be(itemHeight);
                    arrow.Bounds.Size.Should().Be(splitButton is NativeToolStripSplitButton { UseNativeToolStripLayout: true }
                        ? new Size(5, 3) : new Size(7, 5));
                }

                IconSplitButton branchSelect = form.FindControl<IconSplitButton>("branchSelect")!;
                branchSelect.GetVisualDescendants().OfType<Image>().Should().ContainSingle();
                branchSelect.GetVisualDescendants().OfType<TextBlock>()
                    .Should().ContainSingle(text => text.Text == "Branch");
                foreach (IconSplitButton iconOnlyButton in new[]
                {
                    form.FindControl<IconSplitButton>("toolStripButtonPull")!,
                    form.FindControl<FilterToolBar>("ToolStripFilters")!
                        .FindControl<IconSplitButton>("tsbtnAdvancedFilter")!,
                })
                {
                    iconOnlyButton.GetVisualDescendants().OfType<Image>().Should().ContainSingle();
                    // Native DisplayStyle.Image neither paints a caption nor allocates
                    // caption space, even when the reusable presenter retains its child.
                    iconOnlyButton.GetVisualDescendants().OfType<TextBlock>()
                        .Should().OnlyContain(text => !text.IsVisible
                            && text.DesiredSize == default(Size) && text.Bounds.Size == default(Size));
                }

                form.Width = 900;
                Dispatcher.UIThread.RunJobs();
                toolPanel.Bounds.Height.Should().Be(673);
            }
            finally
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.2")]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Desktop_menus_should_not_reserve_touch_padding_or_empty_rows()
    {
        Button target = new() { Content = "Open" };
        Window window = new()
        {
            Width = 320,
            Height = 160,
            Content = target,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            MenuItem nestedContextItem = new() { Header = "Nested command" };
            MenuItem contextItem = new() { Header = "Context command", Items = { nestedContextItem } };
            ContextMenu contextMenu = new() { Items = { contextItem } };
            contextMenu.Open(target);
            Dispatcher.UIThread.RunJobs();
            AssertSingleItemPopupFits(contextItem);
            AssertDropDownMenuPaintOffsets(contextItem);
            contextItem.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            AssertDropDownMenuPaintOffsets(contextItem);
            contextItem.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            contextItem.FontFamily.Should().Be(GetResource<FontFamily>(Application.Current!, "GitExtensionsUiFontFamily"));
            contextItem.FontSize.Should().Be(GetResource<double>(Application.Current!, "GitExtensionsUiFontSize"));
            contextItem.FontStyle.Should().Be(GetResource<FontStyle>(Application.Current!, "GitExtensionsUiFontStyle"));
            contextItem.FontWeight.Should().Be(GetResource<FontWeight>(Application.Current!, "GitExtensionsUiFontWeight"));
            contextItem.Padding.Should().Be(new Thickness(0, 1));
            contextMenu.BorderBrush.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBorderBrush"));
            GetMenuLayoutRoot(contextItem).Background.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBackgroundBrush"));
            contextMenu.GetVisualDescendants()
                .OfType<ItemsPresenter>()
                .Single(presenter => presenter.Name == "PART_ItemsPresenter")
                .Margin.Should().Be(new Thickness(0));
            contextItem.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            AssertSingleItemPopupFits(nestedContextItem);
            GetMenuLayoutRoot(nestedContextItem).Background.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBackgroundBrush"));
            contextMenu.Close();

            MenuItem captionItem = new() { Header = "Branches", IsEnabled = false, Classes = { "gitextensions-menu-caption" } };
            ContextMenu captionMenu = new() { Items = { captionItem } };
            captionMenu.Open(target);
            Dispatcher.UIThread.RunJobs();
            captionItem.Opacity.Should().Be(1);
            GetMenuLayoutRoot(captionItem).Background.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBackgroundBrush"));
            ContentPresenter header = captionItem.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter");
            captionItem.FontStyle.Should().Be(FontStyle.Italic);
            header.Opacity.Should().Be(1);
            header.Foreground.Should().Be(GetThemeResource<IBrush>(Application.Current!, "GitExtensionsDisabledForegroundBrush"));
            captionMenu.Close();

            Separator contextSeparator = new();
            ContextMenu separatorMenu = new()
            {
                Items =
                {
                    new MenuItem { Header = "First command" },
                    contextSeparator,
                    new MenuItem { Header = "Second command" },
                },
            };
            separatorMenu.Open(target);
            Dispatcher.UIThread.RunJobs();
            contextSeparator.Height.Should().Be(6);
            contextSeparator.Margin.Should().Be(new Thickness(2, 0, 1, 0));
            contextSeparator.Foreground.Should().Be(GetThemeResource<IBrush>(Application.Current!, "GitExtensionsControlBorderBrush"));
            contextSeparator.Background.Should().Be(GetThemeResource<IBrush>(Application.Current!, "GitExtensionsControlBackgroundBrush"));
            AssertRenderedSeparatorPalette(contextSeparator);
            separatorMenu.Close();

            MenuItem flyoutItem = new() { Header = "Flyout command" };
            MenuFlyout flyout = new() { Items = { flyoutItem } };
            flyout.ShowAt(target);
            Dispatcher.UIThread.RunJobs();
            AssertSingleItemPopupFits(flyoutItem);
            AssertDropDownMenuPaintOffsets(flyoutItem);
            GetMenuLayoutRoot(flyoutItem).Background.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBackgroundBrush"));
            TopLevel flyoutRoot = TopLevel.GetTopLevel(flyoutItem)!;
            MenuFlyoutPresenter flyoutPresenter = flyoutRoot.GetVisualDescendants()
                .Prepend(flyoutRoot)
                .OfType<MenuFlyoutPresenter>()
                .Single();
            flyoutPresenter.MinHeight.Should().Be(0);
            flyoutPresenter.BorderBrush.Should().Be(
                GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBorderBrush"));
            flyout.Hide();

            Separator flyoutSeparator = new();
            MenuFlyout separatorFlyout = new()
            {
                Items =
                {
                    new MenuItem { Header = "First flyout command" },
                    flyoutSeparator,
                    new MenuItem { Header = "Second flyout command" },
                },
            };
            separatorFlyout.ShowAt(target);
            Dispatcher.UIThread.RunJobs();
            flyoutSeparator.Height.Should().Be(6);
            flyoutSeparator.Margin.Should().Be(new Thickness(0));
            flyoutSeparator.Foreground.Should().Be(GetThemeResource<IBrush>(Application.Current!, "GitExtensionsControlBorderBrush"));
            flyoutSeparator.Background.Should().Be(GetThemeResource<IBrush>(Application.Current!, "GitExtensionsControlBackgroundBrush"));
            AssertRenderedSeparatorPalette(flyoutSeparator);
            separatorFlyout.Hide();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void ToolStrip_submenu_should_measure_and_render_the_complete_shortcut_display()
    {
        MenuItem child = new()
        {
            Header = "Highlight selected branch (until refresh)",
            InputGesture = new KeyGesture(Key.B, KeyModifiers.Control | KeyModifiers.Shift),
        };
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(child, "Ctrl+Shift+B, Alt+LButton");
        GitUI.Compat.WinFormsControls.ToolStripDropDownItem owner = new()
        {
            Header = "View",
            Items = { child },
        };
        Window window = new()
        {
            Width = 640,
            Height = 240,
            Content = new Menu { Items = { owner } },
        };
        window.Show();
        try
        {
            owner.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            child.Width.Should().BeGreaterThan(0);
            TextBlock inputGesture = child.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(textBlock => textBlock.Name == "PART_InputGestureText");
            inputGesture.Text.Should().Be("Ctrl+Shift+B, Alt+LButton");
            inputGesture.Margin.Should().Be(new Thickness(7, 0, 10, 0));
        }
        finally
        {
            owner.IsSubMenuOpen = false;
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_start_menu_should_apply_the_source_menu_item_width_on_open()
    {
        StartToolStripMenuItem owner = new();
        MenuItem firstItem = owner.Items.OfType<MenuItem>().First();
        Window window = new()
        {
            Width = 640,
            Height = 240,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = new Menu { Items = { owner } },
        };
        window.Show();
        try
        {
            owner.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            firstItem.Width.Should().BeGreaterThan(0);
            firstItem.Width.Should().Be(Math.Ceiling(firstItem.Width));
            Visual popupHost = firstItem.GetVisualAncestors()
                .Single(ancestor => ancestor.GetType().Name == "OverlayPopupHost");
            popupHost.Bounds.Height.Should().Be(148);
            popupHost.Bounds.Width.Should().BeGreaterThanOrEqualTo(firstItem.Bounds.Width);
            popupHost.Bounds.Width.Should().Be(214);

            CaptureSurface capturedPopup = new AvaloniaControlTreeReader(window, renderScale: 1)
                .ReadSurface(
                    (Control)popupHost,
                    "popup:0",
                    new PixelRect(5, 23, (int)popupHost.Bounds.Width, (int)popupHost.Bounds.Height));
            capturedPopup.Root.BoundsDip.Width.Should().Be((decimal)popupHost.Bounds.Width);
            capturedPopup.Root.BoundsDip.Height.Should().Be((decimal)popupHost.Bounds.Height);
            capturedPopup.Root.ClientSizeDip.Width.Should().Be((decimal)popupHost.Bounds.Width);
            capturedPopup.Root.ClientSizeDip.Height.Should().Be((decimal)popupHost.Bounds.Height);

            ScrollViewer popupScroller = popupHost.GetVisualDescendants().OfType<ScrollViewer>().Single();
            popupScroller.Margin.Should().Be(new Thickness(0, 1));
            ((Border)popupScroller.Parent!).Bounds.Height.Should().Be(148);
            owner.Items.OfType<Separator>().Should().OnlyContain(separator => separator.Bounds.Height == 6);
        }
        finally
        {
            owner.IsSubMenuOpen = false;
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_full_window_start_menu_should_keep_the_source_popup_extent()
    {
        using FormBrowse form = new() { RequestedThemeVariant = ThemeVariant.Light };
        form.Show();
        try
        {
            form.fileToolStripMenuItem.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            MenuItem firstItem = form.fileToolStripMenuItem.Items.OfType<MenuItem>().First();
            Visual popupHost = firstItem.GetVisualAncestors()
                .Single(ancestor => ancestor.GetType().Name == "OverlayPopupHost");
            popupHost.Bounds.Height.Should().Be(148);
            popupHost.Bounds.Width.Should().BeGreaterThanOrEqualTo(firstItem.Bounds.Width);
            popupHost.Bounds.Width.Should().Be(214);

            ContentPresenter topLevelHeader = form.fileToolStripMenuItem
                .GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter");
            TranslateTransform topLevelTextOffset = topLevelHeader.RenderTransform
                .Should().BeOfType<TranslateTransform>().Subject;
            topLevelTextOffset.X.Should().Be(1);
            topLevelTextOffset.Y.Should().Be(-1);
        }
        finally
        {
            form.fileToolStripMenuItem.IsSubMenuOpen = false;
            Dispatcher.UIThread.RunJobs();
            form.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_menu_strip_should_round_auto_widths_and_remeasure_translations()
    {
        GitUI.Compat.WinFormsControls.ToolStripMenuItem automatic = new() { Header = "_Start" };
        GitUI.Compat.WinFormsControls.ToolStripMenuItem explicitWidth = new() { Header = "_Tools", Width = 47 };
        GitUI.Compat.WinFormsControls.MenuStripEx menu = new() { Items = { automatic, explicitWidth } };
        Window window = new() { Width = 320, Height = 160, Content = menu };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            double originalWidth = automatic.Width;
            originalWidth.Should().BeGreaterThan(0);
            originalWidth.Should().Be(Math.Ceiling(originalWidth));
            explicitWidth.Width.Should().Be(47);

            automatic.Header = "_A translated command with longer text";
            Dispatcher.UIThread.RunJobs();
            automatic.Width.Should().BeGreaterThan(originalWidth);
            automatic.Width.Should().Be(Math.Ceiling(automatic.Width));
            explicitWidth.Width.Should().Be(47);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_auto_size_menu_items_should_remeasure_for_font_and_translation_changes()
    {
        using FormBrowse form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Menu menu = form.FindControl<Menu>("mainMenuStrip")!;
            foreach (string name in new[] { "commandsToolStripMenuItem", "pluginsToolStripMenuItem", "toolsToolStripMenuItem", "helpToolStripMenuItem" })
            {
                MenuItem item = menu.Items.OfType<MenuItem>().Single(control => control.Name == name);
                item.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                item.Bounds.Width.Should().Be(MeasurePreferredWidth(item));
                double initialWidth = item.Bounds.Width;
                item.Header = "_A considerably longer translated command";
                Dispatcher.UIThread.RunJobs();
                item.Bounds.Width.Should().BeGreaterThan(initialWidth);
                item.Bounds.Width.Should().Be(MeasurePreferredWidth(item));
                item.Width.Should().Be(Math.Ceiling(item.Width));

                double translatedWidth = item.Bounds.Width;
                item.FontSize += 4;
                Dispatcher.UIThread.RunJobs();
                item.Bounds.Width.Should().BeGreaterThan(translatedWidth);
                item.Bounds.Width.Should().Be(MeasurePreferredWidth(item));
            }
        }
        finally
        {
            form.Close();
        }

        return;

        static double MeasurePreferredWidth(MenuItem item)
        {
            const int nativeItemBorderWidth = 2;
            string text = AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(item.Header as string ?? string.Empty);
            if (OperatingSystem.IsWindows())
            {
                text = text.Replace("&", "&&", StringComparison.Ordinal);
            }

            Thickness padding = GitUI.Compat.WinFormsControls.MenuStripEx.GetNativeItemPadding(item);
            return Math.Ceiling(Math.Max(item.MinWidth,
                WinFormsTextMeasurer.MeasureTextRenderer(item, text).Width
                + (nativeItemBorderWidth * 2) + padding.Left + padding.Right));
        }
    }

    [AvaloniaTest]
    public void Top_menu_should_keep_its_size_and_join_its_popup()
    {
        MenuItem child = new() { Header = "Child command" };
        MenuItem parent = new() { Header = "Commands", Items = { child } };
        Menu menu = new() { Items = { parent } };
        Window window = new()
        {
            Width = 320,
            Height = 160,
            Content = menu,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Rect closedBounds = parent.Bounds;
            Border layoutRoot = parent.GetVisualDescendants()
                .OfType<Border>()
                .Single(border => border.Name == "PART_LayoutRoot");

            parent.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            parent.Bounds.Should().Be(closedBounds);
            AssertSingleItemPopupFits(child);
            Point layoutPosition = layoutRoot.TranslatePoint(default, parent)!.Value;
            layoutPosition.Y.Should().Be(0);
            layoutRoot.Bounds.Height.Should().Be(parent.Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Ref_labels_should_use_the_WinForms_derived_text_outline_and_selected_capsule_colors()
    {
        AssertRefLabelRendering(
            ThemeVariant.Light,
            CreateRef("main", isHead: true),
            Color.Parse("#008000"),
            Color.Parse("#FFFFFF"));
        AssertRefLabelRendering(
            ThemeVariant.Dark,
            CreateRef("main", isHead: true),
            Color.Parse("#7FE28A"),
            Color.Parse("#323232"));
        AssertRefLabelRendering(
            ThemeVariant.Light,
            CreateRef("origin/main", isRemote: true),
            Color.Parse("#8B0009"),
            Color.Parse("#FFFFFF"));
        AssertRefLabelRendering(
            ThemeVariant.Dark,
            CreateRef("origin/main", isRemote: true),
            Color.Parse("#FD9797"),
            Color.Parse("#323232"));
        AssertRefLabelRendering(
            ThemeVariant.Light,
            CreateRef("v1.0", isTag: true),
            Color.Parse("#00008B"),
            Color.Parse("#FFFFFF"));
        AssertRefLabelRendering(
            ThemeVariant.Dark,
            CreateRef("v1.0", isTag: true),
            Color.Parse("#40BAF7"),
            Color.Parse("#323232"));
    }

    [AvaloniaTest]
    public void Ref_labels_should_render_the_checked_out_branch_and_nest_its_tracking_remote()
    {
        IGitRef local = CreateRef(
            "main",
            isHead: true,
            isSelected: true,
            localName: "main",
            mergeWith: "main",
            trackingRemote: "origin");
        IGitRef remote = CreateRef(
            "origin/main",
            isRemote: true,
            isSelectedHeadMergeSource: true,
            localName: "main",
            remote: "origin");

        RevisionGridRefRenderer.NestledRefLabelPanel pair =
            RevisionRefLabelFixture.Render([remote, local])
                .Should()
                .ContainSingle()
                .Which.Should()
                .BeOfType<RevisionGridRefRenderer.NestledRefLabelPanel>()
                .Subject;
        RevisionGridRefRenderer.RefLabelControl[] labels =
        [
            .. pair.Children.OfType<RevisionGridRefRenderer.RefLabelControl>(),
        ];
        RevisionGridRefRenderer.RefLabelControl standaloneTrackingRemote =
            RevisionRefLabelFixture.Render([CreateRef("origin/next", isRemote: true, isSelectedHeadMergeSource: true)])
                .Should()
                .ContainSingle()
                .Which.Should()
                .BeOfType<RevisionGridRefRenderer.RefLabelControl>()
                .Subject;

        Window window = new()
        {
            Width = 320,
            Height = 80,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = pair,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            labels.Should().HaveCount(2);
            labels[0].Label.Should().Be("main");
            labels[0].Shape.Should().Be(RefLabelShape.PointRight);
            labels[0].Icon.Should().Be(RefLabelIcon.Head);
            labels[0].FontWeight.Should().Be(FontWeight.Bold);
            labels[1].Label.Should().Be("origin");
            labels[1].Shape.Should().Be(RefLabelShape.NotchLeft);
            labels[1].Icon.Should().Be(RefLabelIcon.None);
            standaloneTrackingRemote.Icon.Should().Be(RefLabelIcon.HeadMergeSource);
            labels[1].Bounds.X.Should().BeLessThan(labels[0].Bounds.Right);
            pair.DesiredSize.Width.Should().BeLessThan(labels.Sum(label => label.DesiredSize.Width));
            double localMiddle = labels[0].Bounds.Height / 2;
            double localPointX = labels[0].Bounds.Width - 6;
            labels[0].Contains(new Point(localPointX, localMiddle)).Should().BeTrue();
            labels[0].Contains(new Point(localPointX, 1)).Should().BeFalse();
            double remoteMiddle = labels[1].Bounds.Height / 2;
            labels[1].Contains(new Point(1, remoteMiddle)).Should().BeFalse();
            labels[1].Contains(new Point(labels[1].PointWidth + 1, remoteMiddle)).Should().BeTrue();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void RepoObjectsTree_should_render_parent_child_connectors()
    {
        RepoObjectsTree control = new();
        control.SetRefs(
        [
            CreateRef("first", isHead: true),
            CreateRef("second", isHead: true),
        ], []);

        Window window = new()
        {
            Width = 260,
            Height = 220,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            TreeView tree = control.FindControl<TreeView>("treeMain")
                ?? throw new InvalidOperationException("The repository tree was not created.");
            TreeViewItem branches = tree.Items[0] as TreeViewItem
                ?? throw new InvalidOperationException("The branches group was not created.");
            TreeViewItem[] children = branches.Items
                .Cast<TreeViewItem>()
                .ToArray();
            TreeConnectorControl[] connectors = tree
                .GetVisualDescendants()
                .OfType<TreeConnectorControl>()
                .ToArray();

            children.Should().HaveCount(2);
            connectors.Should().HaveCount(8);
            TreeConnectorControl[] childConnectors = connectors
                .Where(connector => children.Contains(connector.Item))
                .ToArray();
            childConnectors.Should().HaveCount(2);
            childConnectors[0].IsLastSibling.Should().BeFalse();
            childConnectors[1].IsLastSibling.Should().BeTrue();
            children.Should().OnlyContain(child => child.Bounds.Width > 0 && child.Bounds.Height > 0);
            connectors.Should().OnlyContain(connector =>
                connector.Bounds.Width > 0
                && connector.Bounds.Height >= 17
                && connector.Bounds.Height <= 18);

            ContentPresenter parentHeader = branches.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter"
                    && presenter.FindAncestorOfType<TreeViewItem>() == branches);
            ContentPresenter childHeader = children[0].GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter"
                    && presenter.FindAncestorOfType<TreeViewItem>() == children[0]);
            Image parentIcon = parentHeader.GetVisualDescendants().OfType<Image>().Single();
            TextBlock parentText = parentHeader.GetVisualDescendants().OfType<TextBlock>().Single();
            Image childIcon = childHeader.GetVisualDescendants().OfType<Image>().Single();
            TextBlock childText = childHeader.GetVisualDescendants().OfType<TextBlock>().Single();
            TreeViewItem stashes = tree.Items.Cast<TreeViewItem>()
                .Single(item => item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Stashes"));
            ContentPresenter stashesHeader = stashes.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_HeaderPresenter"
                    && presenter.FindAncestorOfType<TreeViewItem>() == stashes);
            Image stashesIcon = stashesHeader.GetVisualDescendants().OfType<Image>().Single();
            double parentIconX = parentIcon.TranslatePoint(default, branches)!.Value.X;
            double parentTextX = parentText.TranslatePoint(default, branches)!.Value.X;
            double childIconX = childIcon.TranslatePoint(default, children[0])!.Value.X;
            double childTextX = childText.TranslatePoint(default, children[0])!.Value.X;
            double stashesIconX = stashesIcon.TranslatePoint(default, stashes)!.Value.X;

            ToggleButton parentChevron = branches.GetVisualDescendants()
                .OfType<ToggleButton>()
                .Single(toggle => toggle.Name == "PART_ExpandCollapseChevron"
                    && toggle.FindAncestorOfType<TreeViewItem>() == branches);
            Point parentChevronPosition = parentChevron.TranslatePoint(default, branches)!.Value;
            parentChevronPosition.X.Should().Be(4);
            parentChevron.Bounds.Size.Should().Be(new Size(12, 12));
            parentIconX.Should().BeApproximately(22, 0.1);
            (parentIconX - parentChevronPosition.X - parentChevron.Bounds.Width).Should().Be(6);
            childIconX.Should().Be(parentIconX + 19,
                "the child icon follows the native TreeView's 19-DIP default indent");
            childTextX.Should().Be(parentTextX + 19,
                "the repository tree inherits the native TreeView's 19-DIP default indent");
            stashesIconX.Should().Be(parentIconX,
                "native leaf roots reserve the same expander/connector slot as expandable roots");
            Panel stashesChevronHost = stashes.GetVisualDescendants()
                .OfType<Panel>()
                .Single(panel => panel.Name == "PART_ExpandCollapseChevronContainer");
            stashesChevronHost.Bounds.Width.Should().Be(12);
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void RepoObjectsTree_connectors_should_leave_the_chevron_rectangle_clear()
    {
        (Point Start, Point End)[] lines =
        [.. TreeConnectorControl.GetCurrentItemLines(x: 10, top: 0, bottom: 18, middle: 9, hasChevron: true)];

        lines.Should().Equal(
            (new Point(10, 0), new Point(10, 1)),
            (new Point(10, 17), new Point(10, 18)),
            (new Point(18, 9), new Point(20, 9)));
    }

    [AvaloniaTest]
    public void RepoObjectsTree_scrollbars_should_not_cover_the_last_expanded_item()
    {
        RepoObjectsTree control = new();
        control.SetRefs(
        [
            .. Enumerable.Range(0, 36)
                .Select(index => CreateRef(
                    $"feature/a-very-long-branch-name-{index:D2}",
                    isHead: true)),
            CreateRef(
                "origin/a-very-long-remote-branch-name",
                isRemote: true),
            CreateRef(
                "a-very-long-release-tag-name",
                isTag: true),
        ]);

        Window window = new()
        {
            Width = 190,
            Height = 180,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            TreeView tree = control.FindControl<TreeView>("treeMain")
                ?? throw new InvalidOperationException("The repository tree was not created.");
            TreeViewItem[] groups = tree.Items
                .Cast<TreeViewItem>()
                .Where(group => group.ItemCount > 0)
                .ToArray();
            groups.Should().HaveCount(3);
            foreach (TreeViewItem group in groups)
            {
                group.IsExpanded = true;
            }

            Dispatcher.UIThread.RunJobs();

            ScrollViewer scrollViewer = tree.GetVisualDescendants()
                .OfType<ScrollViewer>()
                .Single();
            ScrollBar[] scrollBars = scrollViewer.GetVisualDescendants()
                .OfType<ScrollBar>()
                .Where(scrollBar => scrollBar.IsVisible)
                .ToArray();
            scrollViewer.ScrollBarMaximum.X.Should().BeGreaterThan(0);
            scrollViewer.ScrollBarMaximum.Y.Should().BeGreaterThan(0);
            scrollBars.Should().Contain(scrollBar => scrollBar.Orientation == Orientation.Horizontal);
            scrollBars.Should().Contain(scrollBar => scrollBar.Orientation == Orientation.Vertical);
            ScrollViewer.GetAllowAutoHide(tree).Should().BeFalse();

            TreeViewItem lastItem = groups[^1].Items.Cast<TreeViewItem>().Last();
            lastItem.BringIntoView();
            Dispatcher.UIThread.RunJobs();

            Point lastItemBottom = lastItem.TranslatePoint(
                    new Point(0, lastItem.Bounds.Height),
                    scrollViewer)
                ?? throw new InvalidOperationException("The final tree item was not in the scroll viewer.");
            lastItemBottom.Y.Should().BeLessThanOrEqualTo(scrollViewer.Viewport.Height + 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Revision_grid_should_use_the_visible_lane_width_and_WinForms_left_margins()
    {
        RevisionGridControl control = new();
        ListBox revisions = control.FindControl<ListBox>("_gridView")
            ?? throw new InvalidOperationException("The revision list was not created.");
        revisions.ItemsSource = new[] { new GitRevision(ObjectId.Random()) };

        Window window = new()
        {
            Width = 700,
            Height = 180,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            Control graphCell = control.GetVisualDescendants()
                .OfType<Control>()
                .Single(item => item.Classes.Contains("revision-graph-cell"));
            Grid revisionRow = control.GetVisualDescendants()
                .OfType<Grid>()
                .Single(item => item.Classes.Contains("revision-row"));
            DockPanel messageCell = control.GetVisualDescendants()
                .OfType<DockPanel>()
                .Single(item => item.Classes.Contains("revision-message-cell"));

            graphCell.Margin.Left.Should().Be(6);
            revisionRow.ColumnDefinitions[0].Width.Value.Should().Be(22);
            messageCell.Margin.Left.Should().Be(0,
                "the original hit target is the full cell; ColumnLeftMargin offsets its painters only");
            Panel messageContent = messageCell.Children.OfType<Panel>().Should().ContainSingle().Which;
            messageContent.Margin.Left.Should().Be(6);
            messageContent.TranslatePoint(default, messageCell)!.Value.X.Should().Be(6);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Revision_grid_should_not_draw_an_outer_focus_frame()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateRevisionGridCommandsSource() };
        ListBox revisions = control.FindControl<ListBox>("_gridView")
            ?? throw new InvalidOperationException("The revision list was not created.");
        revisions.ItemsSource = new[] { new GitRevision(ObjectId.Random()) };
        Window window = new() { Width = 700, Height = 180, Content = control };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            revisions.Focus();
            Dispatcher.UIThread.RunJobs();
            revisions.IsFocused.Should().BeTrue();
            revisions.FocusAdorner.Should().BeNull(
                "the original borderless revision grid has no container-level focus frame");

            revisions.SelectedIndex = 0;
            ListBoxItem item = revisions.ContainerFromIndex(0) as ListBoxItem
                ?? throw new InvalidOperationException("The revision row was not realized.");
            item.Focus();
            Dispatcher.UIThread.RunJobs();
            item.IsFocused.Should().BeTrue();
            revisions.FocusAdorner.Should().BeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b")]
    [Category("P8.6h.3b.2b.2a")]
    public void Revision_grid_should_use_the_original_background_and_active_inactive_selection_colors()
    {
        bool originalDrawNonRelativesTextGray = AppSettings.RevisionGraphDrawNonRelativesTextGray;
        AppSettings.RevisionGraphDrawNonRelativesTextGray.Value = false;
        AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        RevisionGridControl control = new() { UICommandsSource = CreateRevisionGridCommandsSource() };
        ListBox revisions = control.FindControl<ListBox>("_gridView")
            ?? throw new InvalidOperationException("The revision list was not created.");
        revisions.ItemsSource = new[] { new GitRevision(ObjectId.Random()) { Subject = "selected revision" } };
        Button focusTarget = new() { Content = "focus target" };
        DockPanel host = new();
        DockPanel.SetDock(focusTarget, Dock.Bottom);
        host.Children.Add(focusTarget);
        host.Children.Add(control);
        Window window = new() { Width = 700, Height = 180, Content = host };
        window.Show();
        try
        {
            revisions.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            ListBoxItem item = revisions.ContainerFromIndex(0) as ListBoxItem
                ?? throw new InvalidOperationException("The revision row was not realized.");
            item.Focus();
            control.RefreshRealizedRows();
            Dispatcher.UIThread.RunJobs();
            ContentPresenter presenter = item.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(control => control.Name == "PART_ContentPresenter");
            Grid row = item.GetVisualDescendants()
                .OfType<Grid>()
                .Single(control => control.Classes.Contains("revision-row"));
            TextBlock subject = row.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(control => control.Classes.Contains("revision-subject"));
            TextBlock body = row.GetVisualDescendants()
                .OfType<TextBlock>()
                .Single(control => control.Classes.Contains("revision-body"));
            bool isDark = ThemeModule.Settings.Theme.SystemColorMode == WinFormsShims.SystemColorMode.Dark;
            System.Drawing.Color panelColor = AvaloniaThemeResources.ResolveAppColor(
                ThemeModule.Settings,
                AppColor.PanelBackground);
            System.Drawing.Color highlightColor = AvaloniaThemeResources.ResolveSystemColor(
                ThemeModule.Settings,
                System.Drawing.KnownColor.Highlight);
            System.Drawing.Color inactiveSelectionColor = AvaloniaThemeResources.ResolveAppColor(
                ThemeModule.Settings,
                AppColor.InactiveSelectionHighlight);

            GetColor(revisions.Background).Should().Be(ToMediaColor(panelColor));
            GetColor(presenter.Background).Should().Be(ToMediaColor(highlightColor));
            GetColor(subject.Foreground).Should().Be(ToMediaColor(isDark
                ? AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.ControlText)
                : AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.HighlightText)));
            GetColor(body.Foreground).Should().Be(isDark
                ? Color.Parse("#AAAA96")
                : Color.Parse("#BCBCBC"));
            GetColor(row.Background).Should().Be(Colors.Transparent);

            AppSettings.RevisionGraphDrawNonRelativesTextGray.Value = true;
            control.RefreshRealizedRows();
            Dispatcher.UIThread.RunJobs();
            GetColor(subject.Foreground).Should().Be(isDark
                ? Color.Parse("#EBEBD7")
                : Color.Parse("#BCBCBC"));
            GetColor(body.Foreground).Should().Be(isDark
                ? Color.Parse("#AAAA96")
                : Color.Parse("#A1A1A1"));

            focusTarget.Focus();
            Dispatcher.UIThread.RunJobs();

            GetColor(presenter.Background).Should().Be(ToMediaColor(inactiveSelectionColor));

            ContextMenu contextMenu = control.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new InvalidOperationException("The revision context menu was not created.");
            contextMenu.Open(revisions);
            Dispatcher.UIThread.RunJobs();
            revisions.Classes.Should().Contain("context-menu-open");
            GetColor(presenter.Background).Should().Be(ToMediaColor(highlightColor));

            contextMenu.Close();
            Dispatcher.UIThread.RunJobs();
            revisions.Classes.Should().NotContain("context-menu-open");
            GetColor(presenter.Background).Should().Be(ToMediaColor(inactiveSelectionColor));
        }
        finally
        {
            window.Close();
            AppSettings.RevisionGraphDrawNonRelativesTextGray.Value = originalDrawNonRelativesTextGray;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Revision_grid_should_paint_panel_alternating_and_authored_row_backgrounds()
    {
        bool originalAlternateBackColor = AppSettings.RevisionGraphDrawAlternateBackColor;
        bool originalHighlightAuthored = AppSettings.HighlightAuthoredRevisions;
        try
        {
            AppSettings.RevisionGraphDrawAlternateBackColor.Value = true;
            AppSettings.HighlightAuthoredRevisions.Value = true;
            AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
            RevisionGridControl control = new() { UICommandsSource = CreateRevisionGridCommandsSource() };
            GitRevision[] revisions =
            [
                new GitRevision(ObjectId.Random()) { AuthorEmail = "author@example.com", Subject = "authored" },
                new GitRevision(ObjectId.Random()) { AuthorEmail = "author@example.com", Subject = "selected" },
                new GitRevision(ObjectId.Random()) { AuthorEmail = "other@example.com", Subject = "alternating" },
                new GitRevision(ObjectId.Random()) { AuthorEmail = "other@example.com", Subject = "panel" },
            ];
            control.GetNativeTestAccessor().SetRevisions(revisions);
            ListBox gridView = control._gridView;
            Window window = new() { Width = 700, Height = 180, Content = control };
            window.Show();
            try
            {
                gridView.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                control.RefreshRealizedRows();
                Dispatcher.UIThread.RunJobs();

                Dictionary<string, Grid> rows = gridView.GetVisualDescendants()
                    .OfType<Grid>()
                    .Where(row => row.Classes.Contains("revision-row"))
                    .ToDictionary(row => ((GitRevision)row.DataContext!).Subject, StringComparer.Ordinal);
                bool isDark = ThemeModule.Settings.Theme.SystemColorMode == WinFormsShims.SystemColorMode.Dark;
                System.Drawing.Color panel = AvaloniaThemeResources.ResolveAppColor(
                    ThemeModule.Settings,
                    AppColor.PanelBackground);
                System.Drawing.Color authored = AvaloniaThemeResources.ResolveAppColor(
                    ThemeModule.Settings,
                    AppColor.AuthoredHighlight);
                System.Drawing.Color alternating = panel.MakeDarkerBy(isDark ? -0.018 : 0.025);

                rows["authored"].Classes.Should().Contain("revision-authored");
                rows["alternating"].Classes.Should().Contain("revision-alternate");
                gridView.Background.Should().NotBeNull("the revision surface paints AppColor.PanelBackground");
                rows["authored"].Background.Should().NotBeNull("authored rows paint AppColor.AuthoredHighlight");
                rows["alternating"].Background.Should().NotBeNull("alternating rows paint the derived panel color");
                rows["panel"].Background.Should().NotBeNull("ordinary rows paint AppColor.PanelBackground");
                GetColor(gridView.Background).Should().Be(ToMediaColor(panel));
                GetColor(rows["authored"].Background).Should().Be(ToMediaColor(authored));
                GetColor(rows["alternating"].Background).Should().Be(ToMediaColor(alternating));
                GetColor(rows["panel"].Background).Should().Be(ToMediaColor(panel));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            AppSettings.RevisionGraphDrawAlternateBackColor.Value = originalAlternateBackColor;
            AppSettings.HighlightAuthoredRevisions.Value = originalHighlightAuthored;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Application_theme_should_follow_built_in_Git_Extensions_settings()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");
        bool originalVisualStyle = AppSettings.UseSystemVisualStyle;
        ThemeId originalTheme = AppSettings.ThemeId;
        string[] originalThemeVariations = AppSettings.ThemeVariations;
        ThemeVariant? originalVariant = application.RequestedThemeVariant;
        System.Drawing.Color firstUseGraphNonRelativeColor = RevisionGraphLaneColor.NonRelativeColor;
        IBrush firstUseGraphNonRelativeBrush = RevisionGraphLaneColor.NonRelativeBrush;
        try
        {
            AppSettings.ThemeVariations = ThemeVariations.None;
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant.Should().Be(ThemeVariant.Light);
            ThemeModule.Settings.Theme.Id.Should().Be(ThemeId.DefaultLight);
            WinFormsShims.Application.SystemColorMode.Should().Be(WinFormsShims.SystemColorMode.Classic);
            GetResourceBrushColor(application, "GitExtensionsPanelBackgroundBrush", ThemeVariant.Light).Should().Be(Color.Parse("#FFFFFF"));
            GetResourceBrushColor(application, "GitExtensionsAppColorBranchBrush", ThemeVariant.Light).Should().Be(Color.Parse("#008000"));
            GetResourceBrushColor(application, "GitExtensionsKnownColorWindowTextBrush", ThemeVariant.Light).Should().Be(Colors.Black);
            GetResourceBrushColor(application, "GitExtensionsSelectionBackgroundBrush", ThemeVariant.Light).Should().Be(Color.Parse("#C3C3FF"));
            AssertPublishedThemeColors(application, ThemeVariant.Light);
            AssertDerivedThemeColors(application, ThemeVariant.Light);
            RevisionGraphLaneColor.NonRelativeColor.Should().Be(firstUseGraphNonRelativeColor);
            RevisionGraphLaneColor.NonRelativeBrush.Should().BeSameAs(firstUseGraphNonRelativeBrush);

            AppSettings.UseSystemVisualStyle.Value = false;
            AppSettings.ThemeId = ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant.Should().Be(ThemeVariant.Dark);
            ThemeModule.Settings.Theme.Id.Should().Be(ThemeId.DefaultDark);
            WinFormsShims.Application.SystemColorMode.Should().Be(WinFormsShims.SystemColorMode.Dark);
            ThemeModule.Settings.Theme.GetColor(AppColor.PanelBackground).IsEmpty.Should().BeFalse();
            AppColor.PanelBackground.GetThemeColor().Should().Be(
                ThemeModule.Settings.Theme.GetColor(AppColor.PanelBackground));
            GetResourceBrushColor(application, "GitExtensionsPanelBackgroundBrush", ThemeVariant.Dark).Should().Be(Color.Parse("#323232"));
            GetResourceBrushColor(application, "GitExtensionsBranchRefBrush", ThemeVariant.Dark).Should().Be(Color.Parse("#7FE28A"));
            GetResourceBrushColor(application, "GitExtensionsDiffRemovedBrush", ThemeVariant.Dark).Should().Be(Color.Parse("#6E1919"));
            GetResourceBrushColor(application, "GitExtensionsKnownColorWindowTextBrush", ThemeVariant.Dark).Should().Be(Color.Parse("#F0F0F0"));
            GetResourceBrushColor(application, "GitExtensionsSelectionBackgroundBrush", ThemeVariant.Dark).Should().Be(Color.Parse("#00009B"));
            AssertPublishedThemeColors(application, ThemeVariant.Dark);
            AssertDerivedThemeColors(application, ThemeVariant.Dark);
            RevisionGraphLaneColor.NonRelativeColor.Should().Be(firstUseGraphNonRelativeColor,
                "the source graph palette is cached at first use even when other theme resources reload");
            RevisionGraphLaneColor.NonRelativeBrush.Should().BeSameAs(firstUseGraphNonRelativeBrush);

            AppSettings.UseSystemVisualStyle.Value = true;
            AvaloniaThemeSettings.ApplyAppSettings();
            GetResourceBrushColor(application, "GitExtensionsNativeTabBorderBrush", ThemeVariant.Dark).Should().Be(Colors.Black);
            foreach (string tabRole in new[] { "NativeTabSelected", "NativeTabUnselected", "NativeTabHover", "BrowseTabSelected", "BrowseTabUnselected" })
            {
                GetResourceBrushColor(application, $"GitExtensions{tabRole}BackgroundBrush", ThemeVariant.Dark)
                    .Should().Be(Color.Parse("#333333"));
            }

            AppSettings.ThemeId = ThemeId.WindowsAppColorModeId;
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant.Should().Be(ThemeVariant.Default);
            ThemeModule.Settings.Theme.Id.Should().Be(ThemeId.ColorModeThemeId);
            WinFormsShims.Application.SystemColorMode.Should().Be(
                application.ActualThemeVariant == ThemeVariant.Dark
                    ? WinFormsShims.SystemColorMode.Dark
                    : WinFormsShims.SystemColorMode.Classic);

            ThemeVariant simulatedPlatformVariant = application.ActualThemeVariant == ThemeVariant.Dark
                ? ThemeVariant.Light
                : ThemeVariant.Dark;
            application.RequestedThemeVariant = simulatedPlatformVariant;
            Dispatcher.UIThread.RunJobs();
            ThemeModule.Settings.Theme.SystemColorMode.Should().Be(
                simulatedPlatformVariant == ThemeVariant.Dark
                    ? WinFormsShims.SystemColorMode.Dark
                    : WinFormsShims.SystemColorMode.Classic);
            GetResourceBrushColor(application, "GitExtensionsPanelBackgroundBrush", simulatedPlatformVariant).Should().Be(
                simulatedPlatformVariant == ThemeVariant.Dark ? Color.Parse("#323232") : Colors.White);
        }
        finally
        {
            AppSettings.UseSystemVisualStyle.Value = originalVisualStyle;
            AppSettings.ThemeId = originalTheme;
            AppSettings.ThemeVariations = originalThemeVariations;
            AvaloniaThemeSettings.ApplyAppSettings();
            application.RequestedThemeVariant = originalVariant;
        }
    }

    [AvaloniaTest]
    [TestCase(true, "#EDEDED")]
    [TestCase(false, "#305070")]
    public void Tab_hover_should_blend_Control_and_HotTrack_only_for_custom_paint(bool useSystemVisualStyle, string expected)
    {
        Application application = Application.Current!;
        ThemeVariant variant = ThemeVariant.Light;
        bool hadResources = application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? previous);
        ThemeSettings previousSettings = ThemeModule.Settings;
        Theme custom = new(
            new Dictionary<AppColor, System.Drawing.Color> { [AppColor.PanelBackground] = System.Drawing.Color.White },
            new Dictionary<System.Drawing.KnownColor, System.Drawing.Color>
            {
                [System.Drawing.KnownColor.Control] = System.Drawing.Color.FromArgb(32, 64, 96),
                [System.Drawing.KnownColor.HotTrack] = System.Drawing.Color.FromArgb(96, 128, 160),
            },
            new ThemeId("tab-hover"));
        application.Resources.ThemeDictionaries[variant] = new ResourceDictionary();
        try
        {
            AvaloniaThemeResources.Apply(application, new ThemeSettings(custom, Theme.Default, ThemeVariations.None, useSystemVisualStyle));
            GetResourceBrushColor(application, "GitExtensionsNativeTabHoverBackgroundBrush", variant).Should().Be(Color.Parse(expected));
        }
        finally
        {
            if (hadResources)
            {
                application.Resources.ThemeDictionaries[variant] = previous!;
            }
            else
            {
                application.Resources.ThemeDictionaries.Remove(variant);
            }

            GitExtUtils.GitUI.Theming.ColorHelper.ThemeSettings = previousSettings;
        }
    }

    [Test]
    public void Theme_paths_should_be_resolved_from_the_Avalonia_application_directory()
    {
        ThemePathProvider provider = new();
        string applicationDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

        provider.AppThemesDirectory.Should().Be(Path.Combine(applicationDirectory, "Themes"));
        provider.GetThemePath(ThemeId.DefaultLight).Should().Be(
            Path.Combine(applicationDirectory, "Themes", ThemeId.InvariantThemeFileName + provider.ThemeExtension));
        File.Exists(provider.GetThemePath(ThemeId.DefaultLight)).Should().BeTrue();
    }

    private static void AssertListAndTreeStyles(
        ThemeVariant themeVariant,
        Color nativeSelectionColor,
        Color nativeSelectionForegroundColor,
        Color editorSelectionColor,
        Color editorSelectionForegroundColor)
    {
        ListBox list = new()
        {
            ItemsSource = new[] { "revision" },
            SelectedIndex = 0,
        };
        TreeViewItem treeItem = new()
        {
            Header = "main",
            IsSelected = true,
        };
        ThemeAwareTextEditor editor = new()
        {
            Text = "selected text",
            SelectionStart = 0,
            SelectionLength = 8,
            Classes = { "gitextensions-diff-editor" },
        };
        TextBox textBox = new()
        {
            Text = "selected text",
            SelectionStart = 0,
            SelectionEnd = 8,
        };
        Grid content = new()
        {
            RowDefinitions = new RowDefinitions("*,*,*,*"),
            Children =
            {
                list,
                treeItem,
                editor,
                textBox,
            },
        };
        Grid.SetRow(treeItem, 1);
        Grid.SetRow(editor, 2);
        Grid.SetRow(textBox, 3);

        Window window = new()
        {
            Width = 400,
            Height = 320,
            RequestedThemeVariant = themeVariant,
            Content = content,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            ListBoxItem listItem = list.ContainerFromIndex(0) as ListBoxItem
                ?? throw new InvalidOperationException("The list item was not realized.");
            ContentPresenter listPresenter = listItem.GetVisualDescendants()
                .OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ContentPresenter");
            Border treeLayoutRoot = treeItem.GetVisualDescendants()
                .OfType<Border>()
                .Single(border => border.Name == "PART_LayoutRoot");

            listItem.Focus();
            Dispatcher.UIThread.RunJobs();

            listItem.MinHeight.Should().Be(24);
            listItem.Padding.Should().Be(new Thickness(6, 2));
            GetColor(listPresenter.Background).Should().Be(nativeSelectionColor);
            GetColor(listPresenter.Foreground).Should().Be(nativeSelectionForegroundColor);
            treeItem.MinHeight.Should().Be(24);
            GetColor(treeLayoutRoot.Background).Should().Be(nativeSelectionColor);
            editor.FontSize.Should().Be(GetResource<double>(Application.Current!, "GitExtensionsFixedWidthFontSize"));
            GetColor(editor.TextArea.SelectionBrush).Should().Be(editorSelectionColor);
            GetColor(editor.TextArea.SelectionForeground).Should().Be(editorSelectionForegroundColor);
            GetColor(textBox.SelectionBrush).Should().Be(Color.Parse("#0078D7"));
            GetColor(textBox.SelectionForegroundBrush).Should().Be(Colors.White);

            treeItem.Focus();
            Dispatcher.UIThread.RunJobs();
            Application application = Application.Current
                ?? throw new InvalidOperationException("The Avalonia application was not created.");
            GetColor(listPresenter.Background).Should().Be(
                GetResourceBrushColor(application, "GitExtensionsInactiveSelectionBackgroundBrush", themeVariant));
            GetColor(listPresenter.Foreground).Should().Be(
                GetResourceBrushColor(application, "GitExtensionsInactiveSelectionForegroundBrush", themeVariant));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Filter_dropdown_buttons_should_keep_native_image_item_widths_without_a_Browse_parent_style()
    {
        FilterToolBar filter = new();
        Window window = new() { Width = 800, Height = 120, Content = filter };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            foreach (string name in new[] { "tsddbtnBranchFilter", "tsddbtnRevisionFilter" })
            {
                filter.FindControl<Control>(name)!.Bounds.Width.Should().Be(29, name);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertSingleItemPopupFits(MenuItem item)
    {
        Visual[] ancestors = [.. item.GetVisualAncestors()];
        Control? popupSurface = ancestors.OfType<ContextMenu>().FirstOrDefault();
        popupSurface ??= ancestors.OfType<MenuFlyoutPresenter>().FirstOrDefault();
        popupSurface ??= ancestors.OfType<Border>().LastOrDefault();
        if (popupSurface is null)
        {
            throw new InvalidOperationException("The popup chrome was not created.");
        }

        Point itemPosition = item.TranslatePoint(default, popupSurface)
            ?? throw new InvalidOperationException("The menu item position was not available.");
        double topInset = itemPosition.Y;
        double bottomInset = popupSurface.Bounds.Height - itemPosition.Y - item.Bounds.Height;

        item.Bounds.Height.Should().Be(22);
        topInset.Should().BeLessThanOrEqualTo(2);
        bottomInset.Should().BeLessThanOrEqualTo(2);
    }

    private static Border GetMenuLayoutRoot(MenuItem item)
        => item.GetVisualDescendants()
            .OfType<Border>()
            .Single(border => border.Name == "PART_LayoutRoot");

    private static void AssertDropDownMenuPaintOffsets(MenuItem item)
    {
        Control iconPresenter = item.GetVisualDescendants().OfType<Control>()
            .Single(control => control.Name == "PART_IconPresenter");
        ContentPresenter headerPresenter = item.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(control => control.Name == "PART_HeaderPresenter");
        TextBlock inputGestureText = item.GetVisualDescendants().OfType<TextBlock>()
            .Single(control => control.Name == "PART_InputGestureText");
        Control chevron = item.GetVisualDescendants().OfType<Control>()
            .Single(control => control.Name == "PART_ChevronPath");

        TranslateTransform iconOffset = iconPresenter.RenderTransform
            .Should().BeOfType<TranslateTransform>().Subject;
        iconOffset.X.Should().Be(5);
        iconOffset.Y.Should().Be(0);
        TranslateTransform headerOffset = headerPresenter.RenderTransform
            .Should().BeOfType<TranslateTransform>().Subject;
        (headerPresenter.Margin.Left + headerOffset.X).Should().Be(9);
        headerOffset.Y.Should().Be(-1);
        TranslateTransform gestureOffset = inputGestureText.RenderTransform
            .Should().BeOfType<TranslateTransform>().Subject;
        (gestureOffset.X - inputGestureText.Margin.Right).Should().Be(-10);
        gestureOffset.Y.Should().Be(-1);
        NativeToolStripMenuArrow arrow = chevron.Should().BeOfType<NativeToolStripMenuArrow>().Subject;
        arrow.RenderTransform.Should().BeNull();
        arrow.Width.Should().Be(10);
        arrow.Margin.Should().Be(new Thickness(0, 1, 8, 1));
        arrow.IsVisible.Should().Be(item.HasSubMenu);
        arrow.IsHitTestVisible.Should().BeFalse();
        arrow.Focusable.Should().BeFalse();
        if (item.HasSubMenu)
        {
            TopLevel root = TopLevel.GetTopLevel(item)
                ?? throw new AssertionException("The source arrow must belong to the actual open popup.");
            Point first = item.TranslatePoint(default, root)
                ?? throw new AssertionException("The menu item must have an actual popup coordinate.");
            Point last = item.TranslatePoint(new Point(item.Bounds.Width, 0), root)
                ?? throw new AssertionException("The complete item width must belong to the popup.");
            double arrowX = item.FlowDirection == FlowDirection.RightToLeft ? 8 : item.Bounds.Width - 18;
            arrow.TranslatePoint(default, root).Should().Be(new Point(Math.Min(first.X, last.X) + arrowX, first.Y + 1));
            arrow.Bounds.Size.Should().Be(new Size(10, 20));
        }

        arrow.Foreground.Should().Be(GetThemeResource<IBrush>(Application.Current!, item.IsEnabled
            ? "GitExtensionsNativeToolStripArrowBrush" : "GitExtensionsNativeMenuDisabledArrowBrush"));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Browse_tools_menu_should_match_the_native_popup_width_with_configured_shortcuts()
    {
        ToolsToolStripMenuItem owner = new();
        MenuItem firstItem = owner.Items.OfType<MenuItem>().First();
        owner.RefreshShortcutKeys(
        [
            new HotkeyCommand((int)FormBrowse.Command.GitBash, nameof(FormBrowse.Command.GitBash))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.G,
            },
            new HotkeyCommand((int)FormBrowse.Command.OpenSettings, nameof(FormBrowse.Command.OpenSettings))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.Oemcomma,
            },
        ]);
        Window window = new()
        {
            Width = 640,
            Height = 240,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = new Menu { Items = { owner } },
        };
        window.Show();
        try
        {
            owner.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();

            Visual popupHost = firstItem.GetVisualAncestors()
                .Single(ancestor => ancestor.GetType().Name == "OverlayPopupHost");
            popupHost.Bounds.Width.Should().Be(204);
        }
        finally
        {
            owner.IsSubMenuOpen = false;
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }
    }

    private static void AssertRenderedSeparatorPalette(Separator separator)
    {
        Border[] borders = [.. separator.GetVisualDescendants().OfType<Border>()];
        borders.Should().HaveCount(1);
        borders[0].Background.Should().Be(
            GetThemeResource<IBrush>(Application.Current!, "GitExtensionsMenuRenderedBackgroundBrush"));
        NativeMenuSeparatorChrome chrome = separator.GetVisualDescendants()
            .OfType<NativeMenuSeparatorChrome>().Should().ContainSingle().Which;
        chrome.DarkBrush.Should().Be(
            GetThemeResource<IBrush>(Application.Current!, "GitExtensionsToolStripSeparatorDarkBrush"));
        chrome.Margin.Should().Be(new Thickness(28, 0, 1, 0));
        chrome.Bounds.Height.Should().Be(6);
    }

    private static void AssertRefLabelRendering(
        ThemeVariant themeVariant,
        IGitRef gitRef,
        Color expectedForeground,
        Color expectedBackground)
    {
        RevisionGridRefRenderer.RefLabelControl label =
            RevisionRefLabelFixture.Render([gitRef])
                .Should()
                .ContainSingle()
                .Which.Should()
                .BeOfType<RevisionGridRefRenderer.RefLabelControl>()
                .Subject;
        Window window = new()
        {
            Width = 320,
            Height = 120,
            RequestedThemeVariant = themeVariant,
            Content = label,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            GetColor(label.RefBrush).Should().Be(expectedForeground);
            GetColor(label.CapsuleBackgroundBrush).Should().Be(expectedBackground);
            System.Drawing.Color head = System.Drawing.Color.FromArgb(
                expectedForeground.A,
                expectedForeground.R,
                expectedForeground.G,
                expectedForeground.B);
            System.Drawing.Color windowBackground = System.Drawing.Color.FromArgb(
                expectedBackground.A,
                expectedBackground.R,
                expectedBackground.G,
                expectedBackground.B);
            GetColor(label.TextBrush).Should().Be(ToMediaColor(
                GitExtUtils.GitUI.Theming.ColorHelper.Lerp(head, System.Drawing.Color.Black, 0.25F)));
            GetColor(label.OutlineBrush).Should().Be(ToMediaColor(
                GitExtUtils.GitUI.Theming.ColorHelper.Lerp(head, windowBackground, 0.5F)));
            label.Bounds.Height.Should().Be(RevisionGridControl.GetRowHeight(label));
            label.FontSize.Should().BeGreaterThan(11);
            label.Shape.Should().Be(gitRef.IsTag ? RefLabelShape.PointLeft : RefLabelShape.Rect);
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
        }
    }

    private static IGitRef CreateRef(
        string name,
        bool isHead = false,
        bool isRemote = false,
        bool isTag = false,
        bool isSelected = false,
        bool isSelectedHeadMergeSource = false,
        string? localName = null,
        string mergeWith = "",
        string remote = "",
        string trackingRemote = "")
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        IGitModule module = Substitute.For<IGitModule>();
        module.GetRemoteColors().Returns(FrozenDictionary<string, System.Drawing.Color>.Empty);
        module.GetAllLocalSettings().Returns([]);
        gitRef.Module.Returns(module);
        gitRef.Name.Returns(name);
        gitRef.IsHead.Returns(isHead);
        gitRef.IsRemote.Returns(isRemote);
        gitRef.IsTag.Returns(isTag);
        gitRef.IsSelected.Returns(isSelected);
        gitRef.IsSelectedHeadMergeSource.Returns(isSelectedHeadMergeSource);
        gitRef.ObjectId.Returns(ObjectId.Random());
        gitRef.LocalName.Returns(localName ?? name);
        gitRef.MergeWith.Returns(mergeWith);
        gitRef.Remote.Returns(remote);
        gitRef.TrackingRemote.Returns(trackingRemote);
        gitRef.IsTrackingRemote(Arg.Any<IGitRef>()).Returns(callInfo =>
        {
            IGitRef candidate = callInfo.Arg<IGitRef>();
            return isHead && candidate.IsRemote
                && mergeWith == candidate.LocalName
                && trackingRemote == candidate.Remote;
        });
        return gitRef;
    }

    private static Color GetColor(IBrush? brush)
        => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;

    private static Color ToMediaColor(System.Drawing.Color color)
        => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static T GetResource<T>(Application application, string key)
    {
        application.TryGetResource(key, theme: null, out object? resource).Should().BeTrue();
        return resource.Should().BeOfType<T>().Subject;
    }

    private static T GetThemeResource<T>(Application application, string key)
    {
        application.TryGetResource(key, application.ActualThemeVariant, out object? resource).Should().BeTrue();
        return resource.Should().BeAssignableTo<T>().Subject;
    }

    private static IGitUICommandsSource CreateRevisionGridCommandsSource()
    {
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        commands.GetService(typeof(ResourceManager.IHotkeySettingsLoader))
            .Returns(Substitute.For<ResourceManager.IHotkeySettingsLoader>());
        source.UICommands.Returns(commands);
        return source;
    }

    private static Color GetResourceBrushColor(Application application, string key, ThemeVariant themeVariant)
    {
        application.TryGetResource(key, themeVariant, out object? resource).Should().BeTrue();
        return resource.Should().BeOfType<SolidColorBrush>().Which.Color;
    }

    private static void AssertPublishedThemeColors(Application application, ThemeVariant themeVariant)
    {
        foreach (AppColor name in Enum.GetValues<AppColor>())
        {
            System.Drawing.Color expected = ThemeModule.Settings.Theme.GetColor(name);
            if (expected.IsEmpty)
            {
                expected = ThemeModule.Settings.InvariantTheme.GetColor(name);
            }

            if (expected.IsEmpty)
            {
                application.TryGetResource(
                    AvaloniaThemeResources.AppColorPrefix + name + "Brush",
                    themeVariant,
                    out _).Should().BeFalse();
                continue;
            }

            GetResourceBrushColor(application, AvaloniaThemeResources.AppColorPrefix + name + "Brush", themeVariant)
                .Should().Be(Color.FromArgb(expected.A, expected.R, expected.G, expected.B));
        }

        foreach (System.Drawing.KnownColor name in AvaloniaThemeResources.MappedSystemColors)
        {
            application.TryGetResource(
                AvaloniaThemeResources.KnownColorPrefix + name + "Brush",
                themeVariant,
                out object? resource).Should().BeTrue();
            resource.Should().BeOfType<SolidColorBrush>();
        }
    }

    private static void AssertDerivedThemeColors(Application application, ThemeVariant themeVariant)
    {
        ThemeSettings settings = ThemeModule.Settings;
        bool isDark = settings.Theme.SystemColorMode == WinFormsShims.SystemColorMode.Dark;
        System.Drawing.Color panel = AvaloniaThemeResources.ResolveAppColor(settings, AppColor.PanelBackground);
        System.Drawing.Color editor = AvaloniaThemeResources.ResolveAppColor(settings, AppColor.EditorBackground);
        System.Drawing.Color removed = AvaloniaThemeResources.ResolveAppColor(
            settings,
            AppColor.AnsiTerminalRedBackNormal);
        System.Drawing.Color added = AvaloniaThemeResources.ResolveAppColor(
            settings,
            AppColor.AnsiTerminalGreenBackNormal);

        GetResourceBrushColor(application, "GitExtensionsRevisionAlternatingRowBrush", themeVariant)
            .Should().Be(ToMediaColor(panel.MakeDarkerBy(isDark ? -0.018 : 0.025)));
        GetResourceBrushColor(application, "GitExtensionsDataGridViewSelectionBackgroundBrush", themeVariant)
            .Should().Be(ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                settings,
                System.Drawing.KnownColor.Highlight)));
        GetResourceBrushColor(application, "GitExtensionsNativeSelectionBackgroundBrush", themeVariant)
            .Should().Be(ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                settings,
                System.Drawing.KnownColor.Highlight)));
        GetResourceBrushColor(application, "GitExtensionsNativeSelectionForegroundBrush", themeVariant)
            .Should().Be(ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(
                settings,
                System.Drawing.KnownColor.HighlightText)));
        GetResourceBrushColor(application, "GitExtensionsToolStripCheckedBackgroundBrush", themeVariant)
            .Should().Be(settings.UseSystemVisualStyle ? Color.Parse("#CCE8FF") : Color.Parse("#00000000"));
        GetResourceBrushColor(application, "GitExtensionsNativeTabBorderBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#3B3B3B" : "#E5E5E5"));
        GetResourceBrushColor(application, "GitExtensionsBrowseTabUnselectedBackgroundBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#202020" : "#F3F3F3"));
        GetResourceBrushColor(application, "GitExtensionsNativeTabSelectedBackgroundBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#323232" : "#F9F9F9"));
        GetResourceBrushColor(application, "GitExtensionsNativeTabUnselectedBackgroundBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#202020" : "#F3F3F3"));
        GetResourceBrushColor(application, "GitExtensionsNativeTabHoverBackgroundBrush", themeVariant)
            .Should().Be(Color.Parse(settings.UseSystemVisualStyle ? "#EDEDED" : "#232F43"));
        GetResourceBrushColor(application, "GitExtensionsNativeScrollBarBackgroundBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#171717" : "#F0F0F0"));
        GetResourceBrushColor(application, "GitExtensionsNativeScrollBarThumbBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#959595" : "#858585"));
        GetResourceBrushColor(application, "GitExtensionsTreeConnectorBrush", themeVariant)
            .Should().Be(Color.Parse("#6D6D6D"));
        GetResourceBrushColor(application, "GitExtensionsTreeCollapsedBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#D9D9D9" : "#8B8B8B"));
        GetResourceBrushColor(application, "GitExtensionsTreeExpandedBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#FFFFFF" : "#1B1B1B"));
        GetResourceBrushColor(application, "GitExtensionsTreeExpandedHoverBrush", themeVariant)
            .Should().Be(Color.Parse(isDark ? "#D9D9D9" : "#6A6A6A"));
        GetResourceBrushColor(application, "GitExtensionsRevisionAuthoredBrush", themeVariant)
            .Should().Be(ToMediaColor(AvaloniaThemeResources.ResolveAppColor(settings, AppColor.AuthoredHighlight)));
        GetResourceBrushColor(application, "GitExtensionsRevisionSelectedSubjectBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? AvaloniaThemeResources.ResolveSystemColor(settings, System.Drawing.KnownColor.ControlText)
                : AvaloniaThemeResources.ResolveSystemColor(settings, System.Drawing.KnownColor.HighlightText)));
        GetResourceBrushColor(application, "GitExtensionsRevisionNonRelativeSubjectBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? System.Drawing.Color.FromArgb(192, 192, 192)
                : AvaloniaThemeResources.ResolveSystemColor(settings, System.Drawing.KnownColor.GrayText)));
        GetResourceBrushColor(application, "GitExtensionsRevisionNonRelativeSelectedSubjectBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? System.Drawing.Color.FromArgb(235, 235, 215)
                : System.Drawing.Color.FromArgb(188, 188, 188)));
        GetResourceBrushColor(application, "GitExtensionsRevisionSelectedBodyBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? System.Drawing.Color.FromArgb(170, 170, 150)
                : System.Drawing.Color.FromArgb(188, 188, 188)));
        GetResourceBrushColor(application, "GitExtensionsRevisionNonRelativeBodyBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? System.Drawing.Color.FromArgb(130, 130, 130)
                : System.Drawing.Color.FromArgb(152, 152, 152)));
        GetResourceBrushColor(application, "GitExtensionsRevisionNonRelativeSelectedBodyBrush", themeVariant)
            .Should().Be(ToMediaColor(isDark
                ? System.Drawing.Color.FromArgb(170, 170, 150)
                : System.Drawing.Color.FromArgb(161, 161, 161)));
        GetResourceBrushColor(application, "GitExtensionsDiffRemovedDimBrush", themeVariant)
            .Should().Be(ToMediaColor(removed.DimColor().DimColor()));
        GetResourceBrushColor(application, "GitExtensionsDiffAddedDimBrush", themeVariant)
            .Should().Be(ToMediaColor(added.DimColor().DimColor()));
        GetResourceBrushColor(application, "GitExtensionsBlameHighlightBrush", themeVariant)
            .Should().Be(ToMediaColor(
                isDark
                    ? editor.MakeDarkerBy(-0.06)
                    : AvaloniaThemeResources.ResolveSystemColor(settings, System.Drawing.KnownColor.ControlLight)));
        GetResourceBrushColor(application, "GitExtensionsInteractiveActionBackgroundBrush", themeVariant)
            .Should().Be(ToMediaColor(System.Drawing.Color.LightSkyBlue.AdaptBackColor()));

        System.Drawing.Color[] blameAges =
        [
            System.Drawing.Color.FromArgb(247, 252, 245),
            System.Drawing.Color.FromArgb(199, 233, 192),
            System.Drawing.Color.FromArgb(161, 217, 155),
            System.Drawing.Color.FromArgb(116, 196, 118),
            System.Drawing.Color.FromArgb(65, 171, 93),
            System.Drawing.Color.FromArgb(35, 139, 69),
            System.Drawing.Color.FromArgb(0, 68, 27),
        ];
        for (int index = 0; index < blameAges.Length; index++)
        {
            GetResourceBrushColor(application, $"GitExtensionsBlameAge{index}Brush", themeVariant)
                .Should().Be(ToMediaColor(blameAges[index].AdaptBackColor()));
        }
    }
}
