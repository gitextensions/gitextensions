using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Compat;
using GitUI.Theming;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;
using SkiaSharp;
using DrawingColor = System.Drawing.Color;
using KnownColor = System.Drawing.KnownColor;
using Point = Avalonia.Point;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FilterToolBarInteractionTests
{
    [AvaloniaTest]
    public void Disposing_the_filter_toolbar_should_release_its_revision_filter_subscription()
    {
        using FilterFixture fixture = new();
        TemplatedControl owner = fixture.Menu("tsbtnAdvancedFilter").Owner;
        FilterChangedEventArgs beforeClose = new(new FilterInfo { ByDateFrom = true, DateFrom = new DateTime(2026, 1, 2) });
        fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, beforeClose);
        ToolTip.GetTip(owner).Should().Be(beforeClose.FilterSummary);

        ((IDisposable)fixture.Toolbar).Dispose();
        FilterChangedEventArgs afterClose = new(new FilterInfo { ByDateFrom = true, DateFrom = new DateTime(2026, 6, 15) });
        fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, afterClose);

        fixture.RevisionGridFilter.Received(1).FilterChanged -= Arg.Any<EventHandler<FilterChangedEventArgs>>();
        ToolTip.GetTip(owner).Should().NotBe(afterClose.FilterSummary);
    }

    [AvaloniaTest]
    [TestCase("tsmiCommitFilter", false)]
    [TestCase("tsmiCommitterFilter", false)]
    [TestCase("tsmiAuthorFilter", false)]
    [TestCase("tsmiDiffContainsFilter", false)]
    [TestCase("tsmiAuthorFilter", true)]
    public void Revision_filter_option_should_apply_a_nonempty_query_when_its_check_changes(string name, bool byPointer)
    {
        using FilterFixture fixture = new();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnRevisionFilter");
        MenuItem item = menu.Items.OfType<MenuItem>().Single(option => option.Name == name);
        ComboBox text = fixture.Toolbar.FindControl<ComboBox>("tstxtRevisionFilter")!;
        bool original = item.IsChecked;
        item.IsChecked = !original;
        fixture.RevisionGridFilter.DidNotReceive().SetAndApplyRevisionFilter(Arg.Any<RevisionFilter>());
        item.IsChecked = original;
        text.Text = "  search terms  ";
        fixture.RevisionGridFilter.ClearReceivedCalls();

        if (byPointer)
        {
            fixture.Click(owner);
            menu.IsOpen.Should().BeTrue();
            fixture.Click(item);
        }
        else
        {
            item.IsChecked = !original;
        }

        item.IsChecked.Should().Be(!original);
        bool byCommit = menu.Items.OfType<MenuItem>().Single(option => option.Name == "tsmiCommitFilter").IsChecked;
        bool byCommitter = menu.Items.OfType<MenuItem>().Single(option => option.Name == "tsmiCommitterFilter").IsChecked;
        bool byAuthor = menu.Items.OfType<MenuItem>().Single(option => option.Name == "tsmiAuthorFilter").IsChecked;
        bool byDiffContent = menu.Items.OfType<MenuItem>().Single(option => option.Name == "tsmiDiffContainsFilter").IsChecked;
        fixture.RevisionGridFilter.Received(1).SetAndApplyRevisionFilter(Arg.Is<RevisionFilter>(filter =>
            filter.Text == "search terms" && filter.FilterByCommit == byCommit && filter.FilterByCommitter == byCommitter
            && filter.FilterByAuthor == byAuthor && filter.FilterByDiffContent == byDiffContent));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Advanced_filter_tooltip_should_follow_the_actual_summary_without_suppressing_an_open_menu(bool openMenu)
    {
        bool branchFilterEnabled = AppSettings.BranchFilterEnabled;
        bool showCurrentBranchOnly = AppSettings.ShowCurrentBranchOnly;
        bool showOnlyFirstParent = AppSettings.ShowOnlyFirstParent;
        bool showReflogReferences = AppSettings.ShowReflogReferences;
        bool showSimplifyByDecoration = AppSettings.ShowSimplifyByDecoration;
        try
        {
            AppSettings.BranchFilterEnabled.Value = false;
            AppSettings.ShowCurrentBranchOnly.Value = false;
            AppSettings.ShowOnlyFirstParent.Value = false;
            AppSettings.ShowReflogReferences.Value = false;
            AppSettings.ShowSimplifyByDecoration.Value = false;
            using FilterFixture fixture = new();
            (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsbtnAdvancedFilter");
            try
            {
                FilterChangedEventArgs empty = new(new FilterInfo());
                empty.FilterSummary.Should().BeEmpty();
                fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, empty);
                ToolTip.GetTip(owner).Should().BeNull("the source clears its Designer tooltip when no filter summary remains");
                if (openMenu)
                {
                    menu.ShowAt(owner);
                    fixture.Settle();
                }

                ToolTip.SetIsOpen(owner, true);
                ToolTip.GetIsOpen(owner).Should().BeFalse("a source-empty tooltip must not cover the popup's first row");
                FilterChangedEventArgs applied = new(new FilterInfo
                {
                    ByDateFrom = true,
                    DateFrom = new DateTime(2026, 1, 2),
                });
                applied.FilterSummary.Should().NotBeEmpty();
                fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, applied);
                ToolTip.GetTip(owner).Should().Be(applied.FilterSummary);
                ToolTip.SetIsOpen(owner, true);
                fixture.Settle();
                ToolTip.GetIsOpen(owner).Should().BeTrue("the source permits a configured tooltip while its dropdown is open");
                menu.IsOpen.Should().Be(openMenu);

                fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, empty);
                fixture.Settle();
                ToolTip.GetTip(owner).Should().BeNull();
                ToolTip.GetIsOpen(owner).Should().BeFalse("clearing the summary must also close a tooltip already visible");
                menu.IsOpen.Should().Be(openMenu);
                menu.Hide();
                fixture.Settle();
                fixture.RevisionGridFilter.FilterChanged += Raise.EventWith(fixture.RevisionGridFilter, applied);
                ToolTip.SetIsOpen(owner, true);
                ToolTip.GetTip(owner).Should().Be(applied.FilterSummary);
                ToolTip.GetIsOpen(owner).Should().BeTrue("closing the menu must leave summary tooltips available");
            }
            finally
            {
                ToolTip.SetIsOpen(owner, false);
            }
        }
        finally
        {
            AppSettings.BranchFilterEnabled.Value = branchFilterEnabled;
            AppSettings.ShowCurrentBranchOnly.Value = showCurrentBranchOnly;
            AppSettings.ShowOnlyFirstParent.Value = showOnlyFirstParent;
            AppSettings.ShowReflogReferences.Value = showReflogReferences;
            AppSettings.ShowSimplifyByDecoration.Value = showSimplifyByDecoration;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Branch_completion_should_survive_the_actual_opening_release_and_editor_input(bool editorClick)
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        TextBox editor = Editor(combo);
        int opened = 0;
        int closed = 0;
        combo.DropDownOpened += (_, _) => opened++;
        combo.DropDownClosed += (_, _) => closed++;
        fixture.Click(editorClick ? editor : combo, editorClick ? null : new Point(combo.Bounds.Width - 4, combo.Bounds.Height / 2));
        combo.IsDropDownOpen.Should().BeTrue();
        opened.Should().Be(1);
        closed.Should().Be(0, "the opening click must not be toggled closed on its release");
        combo.Items.Cast<string>().Should().Equal("main", "feature/filters", "feature/other");
        editor.Focus();
        fixture.Window.KeyTextInput("fea");
        fixture.Settle();
        combo.IsDropDownOpen.Should().BeTrue();
        Editor(combo).Should().BeSameAs(editor);
        editor.IsFocused.Should().BeTrue();
        combo.Text.Should().Be("fea");
        combo.Items.Cast<string>().Should().Equal("feature/filters", "feature/other");
        closed.Should().Be(0);
        fixture.Window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
        fixture.Settle();
        combo.Text.Should().Be("fe");
        combo.Items.Cast<string>().Should().Equal("feature/filters", "feature/other");
        combo.IsDropDownOpen.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Typing_in_the_branch_editor_should_open_the_closed_completion_popup()
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        TextBox editor = Editor(combo);
        fixture.Click(combo, new Point(combo.Bounds.Width - 4, combo.Bounds.Height / 2));
        combo.IsDropDownOpen.Should().BeTrue();
        editor.Focus().Should().BeTrue();
        fixture.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
        fixture.Settle();
        combo.IsDropDownOpen.Should().BeFalse();
        editor.Focus().Should().BeTrue();
        int opened = 0;
        combo.DropDownOpened += (_, _) => opened++;

        fixture.Window.KeyTextInput("fea");
        fixture.Settle();

        combo.Text.Should().Be("fea");
        combo.IsDropDownOpen.Should().BeTrue();
        opened.Should().Be(1);
        combo.Items.Cast<string>().Should().Equal("feature/filters", "feature/other");
        editor.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Branch_completion_should_keep_cached_ref_order_and_duplicate_display_names()
    {
        using FilterFixture fixture = new();
        FilterToolBar.TestAccessor accessor = fixture.Toolbar.GetTestAccessor();
        accessor.tsmiBranchTag.IsChecked = true;
        IGitModule module = Substitute.For<IGitModule>();
        IReadOnlyList<IGitRef> refs =
        [
            new GitRef(module, ObjectId.Random(), "refs/heads/main"),
            new GitRef(module, ObjectId.Random(), "refs/heads/feature/zeta"),
            new GitRef(module, ObjectId.Random(), "refs/tags/main"),
            new GitRef(module, ObjectId.Random(), "refs/heads/feature/alpha"),
        ];
        fixture.Toolbar.RefreshRevisionFunction(_ => refs);
        ToolbarComboBox combo = accessor.tscboBranchFilter;

        fixture.Click(combo, new Point(combo.Bounds.Width - 4, combo.Bounds.Height / 2));

        combo.IsDropDownOpen.Should().BeTrue();
        combo.Items.Cast<string>().Should().Equal("main", "feature/zeta", "main", "feature/alpha");
    }

    [AvaloniaTest]
    public void Setting_the_branch_text_should_mark_it_changed_and_leave_the_popup_closed()
    {
        using FilterFixture fixture = new();
        FilterToolBar.TestAccessor accessor = fixture.Toolbar.GetTestAccessor();
        accessor.ApplyCustomBranchFilter(checkBranch: false);
        accessor._filterBeingChanged.Should().BeFalse();

        accessor.tscboBranchFilter.Text = "feature";
        fixture.Settle();

        accessor._filterBeingChanged.Should().BeTrue();
        accessor.tscboBranchFilter.IsDropDownOpen.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Selecting_an_actual_completion_row_should_close_the_popup_without_the_owner_reopening_it()
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        fixture.Click(combo, new Point(combo.Bounds.Width - 4, combo.Bounds.Height / 2));
        combo.IsDropDownOpen.Should().BeTrue();
        ComboBoxItem row = combo.ContainerFromIndex(1) as ComboBoxItem
            ?? throw new InvalidOperationException("The opened native completion list has no retained row.");
        fixture.Click(row);
        combo.SelectedItem.Should().Be("feature/filters");
        combo.Text.Should().Be("feature/filters");
        combo.Items.Cast<string>().Should().Equal("main", "feature/filters", "feature/other");
        combo.IsDropDownOpen.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Branch_completion_should_keep_framework_Escape_and_outside_pointer_dismissal(bool escape)
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        fixture.Click(combo, new Point(combo.Bounds.Width - 4, combo.Bounds.Height / 2));
        combo.IsDropDownOpen.Should().BeTrue();
        if (escape)
        {
            Editor(combo).Focus();
            fixture.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
        }
        else
        {
            Point outside = new(fixture.Window.Bounds.Width - 20, fixture.Window.Bounds.Height - 20);
            fixture.Window.MouseDown(outside, MouseButton.Left);
            fixture.Window.MouseUp(outside, MouseButton.Left);
        }

        fixture.Settle();
        combo.IsDropDownOpen.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase("tsbtnAdvancedFilter", false, false)]
    [TestCase("tsbtnAdvancedFilter", true, true)]
    [TestCase("tssbtnShowBranches", false, false)]
    [TestCase("tssbtnShowBranches", true, true)]
    [TestCase("tsddbtnBranchFilter", false, false)]
    [TestCase("tsddbtnBranchFilter", true, true)]
    [TestCase("tsddbtnRevisionFilter", false, false)]
    [TestCase("tsddbtnRevisionFilter", true, true)]
    public void Opened_filter_menus_should_use_actual_owner_font_native_item_metrics_and_directional_edges(
        string name, bool rightToLeft, bool dark)
    {
        using FilterFixture fixture = new(rightToLeft, dark);
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu(name);
        object?[] retained = menu.Items.ToArray();
        menu.ShowAt(owner);
        fixture.Settle();
        menu.IsOpen.Should().BeTrue();
        NativeToolStripDropDownLayout.Group sourceMetrics = new(owner, menu.Items.OfType<Control>().ToArray(), null, null);
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
        {
            item.Classes.Should().Contain("gitextensions-filter-menu");
            item.FontFamily.Should().Be(owner.FontFamily);
            item.FontSize.Should().Be(owner.FontSize);
            item.FontSize.Should().Be(8.5 * (96d / 72), "the source ToolStrip's default menu font is independent of the ambient eleven-point Form font");
            item.Bounds.Width.Should().Be(sourceMetrics.ItemWidth);
            item.Bounds.Height.Should().Be(sourceMetrics.ItemHeight);
            item.FlowDirection.Should().Be(owner.FlowDirection);
            Border chrome = item.GetVisualDescendants().OfType<Border>()
                .Single(part => part.Name == "PART_LayoutRoot" && ReferenceEquals(part.TemplatedParent, item));
            bool systemRenderer = item.GetValue(NativeToolStripDropDownMenuItem.UseSystemVisualStyleProperty);
            TestContext.Out.WriteLine($"{name}/{item.Name}: system={systemRenderer}, selected={item.IsSelected}, pointer={item.IsPointerOver}, normalBackground={chrome.Background}, foreground={item.Foreground}");
            ColorOf(chrome.Background).Should().Be(ColorOf(fixture.ResourceBrush(systemRenderer
                ? "GitExtensionsMenuBackgroundBrush" : "GitExtensionsMenuRenderedBackgroundBrush")));
            if (item.IsEnabled)
            {
                ContentPresenter caption = item.GetVisualDescendants().OfType<ContentPresenter>()
                    .Single(part => part.Name == "PART_HeaderPresenter" && ReferenceEquals(part.TemplatedParent, item));
                caption.Foreground.Should().NotBeNull("normal menu text must not rely on pointer-over paint to become visible");
            }
        }

        menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft,
            "Avalonia already mirrors its logical popup anchors for the RTL owner");
        menu.Popup.VerticalOffset.Should().Be(-1);
        Control presenter = menu.Popup.Child ?? throw new InvalidOperationException("The actual filter popup presenter is missing.");
        presenter.Classes.Should().Contain("gitextensions-filter-menu");
        PixelRect menuBounds = PhysicalBounds(presenter);
        PixelRect ownerBounds = PhysicalBounds(owner);
        menuBounds.X.Should().Be(rightToLeft ? ownerBounds.Right - menuBounds.Width : ownerBounds.X);
        menuBounds.Y.Should().Be(ownerBounds.Bottom - 1);
        menu.Hide();
        fixture.Settle();
        menu.ShowAt(owner);
        fixture.Settle();
        menu.Items.Should().Equal(retained);
        menu.Items.OfType<MenuItem>().Should().OnlyContain(item => item.Bounds.Width == sourceMetrics.ItemWidth);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Filter_menu_palette_should_follow_the_source_renderer_flag_and_live_resolved_colors(bool systemRenderer)
    {
        using FilterFixture fixture = new();
        fixture.Window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = systemRenderer;
        SolidColorBrush systemSurface = new(Color.Parse("#37434F"));
        SolidColorBrush professionalSurface = new(Color.Parse("#52606E"));
        fixture.Window.Resources["GitExtensionsMenuBackgroundBrush"] = systemSurface;
        fixture.Window.Resources["GitExtensionsMenuRenderedBackgroundBrush"] = professionalSurface;
        fixture.Window.Resources["GitExtensionsHighlightBackgroundBrush"] = new SolidColorBrush(Color.Parse("#213141"));
        fixture.Window.Resources["GitExtensionsHighlightForegroundBrush"] = new SolidColorBrush(Color.Parse("#ECDFCA"));
        fixture.Window.Resources["GitExtensionsWindowTextBrush"] = new SolidColorBrush(Color.Parse("#DFE4E9"));
        fixture.Window.Resources["GitExtensionsControlForegroundBrush"] = new SolidColorBrush(Color.Parse("#E9E4DF"));
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnBranchFilter");
        menu.ShowAt(owner);
        fixture.Settle();
        MenuItem row = menu.Items.OfType<MenuItem>().First();
        fixture.Move(menu.Items.OfType<MenuItem>().Last(item => item.IsEnabled));
        row.IsSelected.Should().BeFalse("the normal-color probe must leave the first row unselected through real pointer input");
        row.IsPointerOver.Should().BeFalse();
        Border chrome = row.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_LayoutRoot" && ReferenceEquals(part.TemplatedParent, row));
        ContentPresenter caption = row.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_HeaderPresenter" && ReferenceEquals(part.TemplatedParent, row));
        TestContext.Out.WriteLine($"Custom filter palette: system={row.GetValue(NativeToolStripDropDownMenuItem.UseSystemVisualStyleProperty)}, selected={row.IsSelected}, pointer={row.IsPointerOver}, background={chrome.Background}, itemForeground={row.Foreground}, captionForeground={caption.Foreground}");
        row.GetValue(NativeToolStripDropDownMenuItem.UseSystemVisualStyleProperty).Should().Be(systemRenderer);
        ColorOf(chrome.Background).Should().Be((systemRenderer ? systemSurface : professionalSurface).Color);
        ColorOf(caption.Foreground).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsWindowTextBrush")));
        row.IsChecked.Should().BeTrue("checked is retained source state, not a reason to replace its normal menu surface");
        fixture.Move(row);
        Border selection = row.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "PART_NativeSelectionBorder" && ReferenceEquals(part.TemplatedParent, row));
        string selectedBackground = systemRenderer ? "GitExtensionsHighlightBackgroundBrush" : "GitExtensionsNativeMenuSelectedBackgroundBrush";
        string selectedForeground = systemRenderer ? "GitExtensionsHighlightForegroundBrush" : "GitExtensionsControlForegroundBrush";
        ColorOf(chrome.Background).Should().Be((systemRenderer ? systemSurface : professionalSurface).Color);
        selection.IsVisible.Should().BeTrue();
        ColorOf(selection.Background).Should().Be(ColorOf(fixture.ResourceBrush(selectedBackground)));
        ColorOf(caption.Foreground).Should().Be(ColorOf(fixture.ResourceBrush(selectedForeground)));
        fixture.Window.Resources["GitExtensionsHighlightBackgroundBrush"] = new SolidColorBrush(Color.Parse("#192B3D"));
        fixture.Settle();
        ColorOf(selection.Background).Should().Be(ColorOf(fixture.ResourceBrush(selectedBackground)));
        fixture.Window.Resources["GitExtensionsNativeMenuSelectedBackgroundBrush"] = new SolidColorBrush(Color.Parse("#354759"));
        fixture.Settle();
        ColorOf(selection.Background).Should().Be(ColorOf(fixture.ResourceBrush(selectedBackground)));
    }

    [AvaloniaTest]
    [TestCase("tsddbtnBranchFilter", false, "light")]
    [TestCase("tsddbtnBranchFilter", true, "light")]
    [TestCase("tsddbtnRevisionFilter", false, "light")]
    [TestCase("tsddbtnRevisionFilter", true, "light")]
    [TestCase("tsddbtnBranchFilter", false, "dark")]
    [TestCase("tsddbtnBranchFilter", true, "dark")]
    [TestCase("tsddbtnRevisionFilter", false, "dark")]
    [TestCase("tsddbtnRevisionFilter", true, "dark")]
    [TestCase("tsddbtnBranchFilter", false, "custom")]
    [TestCase("tsddbtnBranchFilter", true, "custom")]
    [TestCase("tsddbtnRevisionFilter", false, "custom")]
    [TestCase("tsddbtnRevisionFilter", true, "custom")]
    public void Filter_dropdown_presenter_should_not_cover_its_native_hover_outline(
        string name, bool rightToLeft, string theme)
    {
        bool systemRenderer = theme == "light";
        using FilterFixture fixture = new(rightToLeft, dark: !systemRenderer);
        fixture.Window.Resources["GitExtensionsToolStripSeparatorUseSystemVisualStyle"] = systemRenderer;
        if (theme == "custom")
        {
            fixture.Window.Resources["GitExtensionsPanelBackgroundBrush"] = new SolidColorBrush(Color.Parse("#293847"));
            fixture.Window.Resources["GitExtensionsWindowTextBrush"] = new SolidColorBrush(Color.Parse("#DFEAF5"));
        }

        SolidColorBrush underlying = new(Color.Parse("#314253"));
        fixture.Window.Background = underlying;
        fixture.Settle();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu(name);
        Border outline = owner.GetVisualDescendants().OfType<Border>()
            .Single(part => part.Name == "RootBorder" && ReferenceEquals(part.TemplatedParent, owner));
        ContentPresenter content = owner.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_ContentPresenter" && ReferenceEquals(part.TemplatedParent, owner));
        Size size = owner.Bounds.Size;
        fixture.Move(fixture.Window);
        ColorOf(outline.BorderBrush).A.Should().Be(0);
        fixture.AssertPixel(owner, new Point(0, 2), underlying.Color);
        fixture.Move(owner);
        owner.IsPointerOver.Should().BeTrue();
        ColorOf(content.Background).A.Should().Be(0);
        content.BorderThickness.Should().Be(default(Thickness));
        outline.Margin.Should().Be(new Thickness(0, 0, 0, systemRenderer ? 1 : 0));
        Color border = ColorOf(fixture.ResourceBrush("GitExtensionsHighlightBackgroundBrush"));
        Color fill = ColorOf(fixture.ResourceBrush("GitExtensionsToolStripPointerOverBackgroundBrush"));
        Control arrow = owner.GetVisualDescendants().OfType<NativeToolStripDropDownButtonContent>().Single().Children.Last();
        fixture.AssertPixel(arrow, new Point(2, 0), systemRenderer ? Colors.Black : Colors.White);
        fixture.AssertPixel(owner, new Point(0, 2), border);
        fixture.AssertPixel(owner, new Point(owner.Bounds.Width - 1, 2), border);
        fixture.AssertPixel(owner, new Point(10, 0), border);
        fixture.AssertPixel(owner, new Point(10, owner.Bounds.Height - (systemRenderer ? 2 : 1)), border);
        fixture.AssertPixel(owner, new Point(1, 2), fill);
        if (systemRenderer)
        {
            fixture.AssertPixel(owner, new Point(10, owner.Bounds.Height - 1), underlying.Color);
        }

        owner.Bounds.Size.Should().Be(size, "the selected outline is paint, not another source layout inset");

        menu.ShowAt(owner);
        fixture.Settle();
        menu.IsOpen.Should().BeTrue();
        ColorOf(outline.BorderBrush).Should().Be(border, "ToolStripEx freezes the actual pre-open selected owner paint");
        fixture.AssertPixel(owner, new Point(0, 2), border);
        menu.Hide();
        fixture.Settle();
        owner.IsEnabled = false;
        fixture.Move(fixture.Window);
        fixture.Move(owner);
        fixture.Pixel(owner, new Point(0, 2)).Should().NotBe(border);
        owner.Bounds.Size.Should().Be(size);
    }

    [AvaloniaTest]
    [TestCase("tsddbtnBranchFilter", "light")]
    [TestCase("tsddbtnRevisionFilter", "light")]
    [TestCase("tsddbtnBranchFilter", "dark")]
    [TestCase("tsddbtnRevisionFilter", "dark")]
    [TestCase("tsddbtnBranchFilter", "custom")]
    [TestCase("tsddbtnRevisionFilter", "custom")]
    public void Filter_enabled_dropdown_arrow_should_keep_raw_native_ControlText_separate_from_item_foreground(
        string name, string theme)
    {
        bool dark = theme != "light";
        using FilterFixture fixture = new(dark: dark);
        (TemplatedControl owner, _) = fixture.Menu(name);
        Color expectedArrow = dark ? Colors.White : Colors.Black;
        ColorOf(owner.Foreground).Should().Be(dark ? Color.Parse("#F0F0F0") : Colors.Black);
        Control arrow = owner.GetVisualDescendants().OfType<NativeToolStripDropDownButtonContent>().Single().Children.Last();
        fixture.AssertPixel(arrow, new Point(2, 0), expectedArrow);
        if (theme == "custom")
        {
            fixture.Window.Resources["GitExtensionsKnownColorControlTextBrush"] = Brushes.Magenta;
            fixture.Window.Resources["GitExtensionsControlForegroundBrush"] = Brushes.Magenta;
            fixture.Window.Resources["GitExtensionsWindowTextBrush"] = new SolidColorBrush(Color.Parse("#ADCDEF"));
            fixture.Settle();
            ColorOf(owner.Foreground).Should().Be(Color.Parse("#ADCDEF"));
            fixture.AssertPixel(arrow, new Point(2, 0), expectedArrow);
        }

        owner.Foreground = Brushes.Blue;
        fixture.Settle();
        fixture.AssertPixel(arrow, new Point(2, 0), expectedArrow);
        fixture.Move(owner);
        fixture.AssertPixel(arrow, new Point(2, 0), expectedArrow);
        SolidColorBrush replacement = new(Color.Parse("#192B3D"));
        fixture.Window.Resources["GitExtensionsNativeToolStripArrowBrush"] = replacement;
        fixture.Settle();
        fixture.AssertPixel(arrow, new Point(2, 0), replacement.Color);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_toolstrip_arrow_palette_should_not_accept_configurable_CSS_ControlText(bool dark)
    {
        Application application = Application.Current!;
        ThemeVariant variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        bool hadResources = application.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? originalResources);
        ThemeSettings originalSettings = ThemeModule.Settings;
        ResourceDictionary resources = new();
        application.Resources.ThemeDictionaries[variant] = resources;
        Theme theme = new(
            new Dictionary<AppColor, DrawingColor> { [AppColor.PanelBackground] = dark ? DrawingColor.Black : DrawingColor.White },
            new Dictionary<KnownColor, DrawingColor> { [KnownColor.ControlText] = DrawingColor.Magenta },
            new ThemeId("native-toolstrip-arrow-custom"));
        try
        {
            AvaloniaThemeResources.Apply(application, new ThemeSettings(theme, Theme.Default, ThemeVariations.None, useSystemVisualStyle: false));
            ColorOf((IBrush)resources["GitExtensionsNativeToolStripArrowBrush"]!).Should().Be(dark ? Colors.White : Colors.Black);
            ColorOf((IBrush)resources["GitExtensionsKnownColorControlTextBrush"]!).Should().Be(Colors.Magenta,
                "the native arrow boundary must not remove the source's separate configurable ControlText role");
        }
        finally
        {
            if (hadResources)
            {
                application.Resources.ThemeDictionaries[variant] = originalResources!;
            }
            else
            {
                application.Resources.ThemeDictionaries.Remove(variant);
            }

            GitExtUtils.GitUI.Theming.ColorHelper.ThemeSettings = originalSettings;
        }
    }

    [AvaloniaTest]
    public void Open_filter_menu_should_follow_live_owner_font_and_preserve_authored_item_typography()
    {
        using FilterFixture fixture = new();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnRevisionFilter");
        MenuItem[] rows = menu.Items.OfType<MenuItem>().ToArray();
        rows[0].FontWeight = FontWeight.Bold;
        rows[0].FontSize = 16;
        menu.ShowAt(owner);
        fixture.Settle();
        rows[0].FontWeight.Should().Be(FontWeight.Bold);
        rows[0].FontSize.Should().Be(16);
        fixture.Toolbar.FontSize = 11 * 96d / 72;
        fixture.Settle();
        menu.IsOpen.Should().BeTrue();
        menu.Items.OfType<MenuItem>().Should().Equal(rows);
        rows[0].FontSize.Should().Be(16);
        rows.Skip(1).Should().OnlyContain(item => item.FontSize == owner.FontSize);
        NativeToolStripDropDownLayout.Group sourceMetrics = new(owner, menu.Items.OfType<Control>().ToArray(), null, null);
        rows.Should().OnlyContain(item => item.Bounds.Width == sourceMetrics.ItemWidth && item.Bounds.Height == sourceMetrics.ItemHeight);
    }

    [AvaloniaTest]
    [TestCase(9)]
    [TestCase(11)]
    public void Branches_and_Filter_labels_should_center_content_in_the_native_owner_row(int ownerPoints)
    {
        using FilterFixture fixture = new();
        fixture.Toolbar.FontSize = ownerPoints * 96d / 72;
        fixture.Settle();
        foreach (Label label in fixture.Toolbar.Strip.Items.OfType<Label>())
        {
            label.VerticalContentAlignment.Should().Be(VerticalAlignment.Center);
            label.HorizontalContentAlignment.Should().Be(HorizontalAlignment.Center);
            ContentPresenter caption = label.GetVisualDescendants().OfType<ContentPresenter>().Single();
            caption.VerticalContentAlignment.Should().Be(VerticalAlignment.Center);
            caption.Bounds.Height.Should().BeGreaterThan(0);
            label.Bounds.Top.Should().Be(1, "the source label retains its one-pixel item margin; centering belongs to its content");
        }
    }

    private static int ExpectedListWidth(ToolbarComboBox combo, string caption)
    {
        TextBlock text = new()
        {
            Text = caption,
            FontFamily = combo.FontFamily,
            FontSize = combo.FontSize,
            FontStyle = combo.FontStyle,
            FontWeight = combo.FontWeight,
        };
        text.Measure(Size.Infinity);
        int nativeWidth = (int)WinFormsGraphicsTextMeasurer.MeasureSize(combo, caption).Width;
        return Math.Max(nativeWidth, (int)Math.Ceiling(text.DesiredSize.Width) + 8);
    }

    [AvaloniaTest]
    public void Hovered_branch_filter_row_should_fit_the_last_letter_inside_the_list_frame()
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        const string Caption = "topics/feature-documentation-on-the-release-line-with-a-long-name-end";
        IGitModule module = Substitute.For<IGitModule>();
        fixture.Toolbar.RefreshRevisionFunction(_ =>
        [
            new GitRef(module, ObjectId.Random(), "refs/heads/main"),
            new GitRef(module, ObjectId.Random(), "refs/heads/" + Caption),
        ]);
        combo.IsDropDownOpen = true;
        fixture.Settle();
        ComboBoxItem item = (ComboBoxItem)combo.ContainerFromIndex(1)!;
        fixture.Move(item);
        item.IsPointerOver.Should().BeTrue();
        TextBlock caption = item.GetVisualDescendants().OfType<TextBlock>().Single();
        caption.Text.Should().Be(Caption);
        caption.TextLayout.Width.Should().BeLessThanOrEqualTo(caption.Bounds.Width);
        caption.TextLayout.TextLines.Should().ContainSingle();
        caption.TextLayout.TextLines[0].HasCollapsed.Should().BeFalse();
        combo.DropDownWidth.Should().Be(ExpectedListWidth(combo, Caption));
        combo.Bounds.Width.Should().Be(100);
    }

    [AvaloniaTest]
    [TestCase("")]
    [TestCase("main")]
    [TestCase("a deliberately long feature branch caption with enough characters to measure independently of its editor")]
    [TestCase("a deliberately extremely long feature branch caption repeated a deliberately extremely long feature branch caption repeated a deliberately extremely long feature branch caption repeated")]
    public void Source_combo_width_should_use_Graphics_metrics_and_the_original_bounds_without_widening_the_editor(string caption)
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tstxtRevisionFilter;
        combo.ItemsSource = new[] { caption };
        combo.ResizeDropDownWidth();
        fixture.Settle();
        int measured = ExpectedListWidth(combo, caption);
        combo.DropDownWidth.Should().Be(Math.Min(Math.Max(measured, 200), 600));
        combo.Bounds.Width.Should().Be(100);
        combo.IsDropDownOpen = true;
        fixture.Settle();
        Popup popup = combo.GetVisualDescendants().OfType<Popup>().Single(part => part.Name == "PART_Popup");
        popup.Width.Should().Be(combo.DropDownWidth);
        popup.MaxWidth.Should().Be(combo.DropDownWidth);
        Control list = popup.Child ?? throw new InvalidOperationException("The actual source-sized list is missing.");
        list.Bounds.Width.Should().Be(combo.DropDownWidth);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Editable_toolbar_combo_should_highlight_the_compact_arrow_independently_of_the_editor(bool dark)
    {
        using FilterFixture fixture = new(dark: dark);
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tscboBranchFilter;
        Border frame = combo.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
        Border arrow = combo.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "DropDownOverlay");
        Border inset = combo.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "EditInset");
        fixture.Move(fixture.Window);
        ColorOf(frame.BorderBrush).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsNativeComboEditBorderBrush")));
        ColorOf(frame.Background).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsNativeComboEditBackgroundBrush")));
        inset.IsVisible.Should().BeTrue();
        ColorOf(inset.Background).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsWindowBackgroundBrush")));
        arrow.Bounds.Width.Should().Be(15);

        fixture.Move(Editor(combo));
        ColorOf(frame.BorderBrush).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsNativeComboEditHoverBorderBrush")));
        ColorOf(arrow.Background).A.Should().Be(0);

        fixture.Move(arrow);
        arrow.IsPointerOver.Should().BeTrue();
        Color hover = ColorOf(fixture.ResourceBrush("GitExtensionsNativeComboHoverBackgroundBrush"));
        fixture.AssertPixel(arrow, new Point(2, 2), hover);
        fixture.AssertPixel(inset, new Point(10, 3), ColorOf(fixture.ResourceBrush("GitExtensionsWindowBackgroundBrush")));

        fixture.Click(arrow);
        combo.IsDropDownOpen.Should().BeTrue();
        ColorOf(frame.BorderBrush).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsNativeComboEditFocusBorderBrush")));
        ColorOf(arrow.Background).Should().Be(ColorOf(fixture.ResourceBrush("GitExtensionsNativeButtonPressedBackgroundBrush")));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Filter_combo_frames_should_paint_one_device_pixel_without_a_second_rim(bool dark)
    {
        using FilterFixture fixture = new(dark: dark);
        ToolbarComboBox[] combos =
        [
            fixture.Toolbar.GetTestAccessor().tscboBranchFilter,
            fixture.Toolbar.GetTestAccessor().tstxtRevisionFilter,
        ];
        foreach (double scale in new[] { 1d, 1.25d, 1.5d, 1d })
        {
            fixture.Window.SetRenderScaling(scale);
            fixture.Window.MouseMove(new Point(5, 5));
            fixture.Settle();
            using WriteableBitmap frame = fixture.Window.CaptureRenderedFrame()!;
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(stream)!;
            foreach (ToolbarComboBox combo in combos)
            {
                Border face = combo.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
                face.BorderThickness.Should().Be(new Thickness(1 / scale));
                Point origin = face.TranslatePoint(default, fixture.Window)!.Value;
                int x = (int)Math.Round(origin.X * scale);
                int y = (int)Math.Round(origin.Y * scale);
                int center = x + (int)Math.Round(20 * scale);
                int middle = y + (int)Math.Round(5 * scale);
                SKColor outer = SKColor.Parse(dark ? "#9B9B9B" : "#8D8D8D");
                SKColor inner = SKColor.Parse(dark ? "#383838" : "#FFFFFF");
                pixels.GetPixel(center, y).Should().Be(outer);
                pixels.GetPixel(center, y + 1).Should().Be(inner);
                pixels.GetPixel(x, middle).Should().Be(outer);
                pixels.GetPixel(x + 1, middle).Should().Be(inner);
            }

            fixture.Move(Editor(combos[0]));
            combos[0].GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background")
                .BorderThickness.Should().Be(new Thickness(1 / scale));
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void InitToolStripStyles_should_keep_combo_hosts_on_the_live_Window_color_not_the_strip_background(bool dark)
    {
        using FilterFixture fixture = new(dark: dark);
        fixture.Toolbar.InitToolStripStyles(Colors.Magenta, Colors.Transparent);
        fixture.Settle();
        ToolbarComboBox[] hosts =
        [
            fixture.Toolbar.GetTestAccessor().tscboBranchFilter,
            fixture.Toolbar.GetTestAccessor().tstxtRevisionFilter,
        ];
        IBrush sourceWindow = fixture.ResourceBrush("GitExtensionsWindowBackgroundBrush");
        foreach (ToolbarComboBox host in hosts)
        {
            host.Background.Should().BeSameAs(sourceWindow);
            host.Foreground.Should().BeOfType<SolidColorBrush>().Which.Color.Should().Be(Colors.Magenta);
        }

        // A distinct resolved custom resource proves that this source-known color
        // remains live without treating the transparent toolbar as the input surface.
        SolidColorBrush customWindow = new(Color.Parse("#304050"));
        fixture.Window.Resources["GitExtensionsWindowBackgroundBrush"] = customWindow;
        fixture.Settle();
        hosts.Should().OnlyContain(host => ReferenceEquals(host.Background, customWindow));
        fixture.Menu("tsddbtnRevisionFilter").Owner.Background.Should().BeOfType<SolidColorBrush>()
            .Which.Color.Should().Be(Colors.Transparent);
    }

    [AvaloniaTest]
    public void Resized_combo_should_remeasure_after_actual_control_host_typography_changes()
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tstxtRevisionFilter;
        const string caption = "feature/actual-source-font-allocation-for-completion";
        combo.ItemsSource = new[] { caption };
        combo.ResizeDropDownWidth();
        fixture.Settle();
        combo.FontSize.Should().Be(8.5 * (96d / 72));
        double originalWidth = combo.DropDownWidth;
        combo.FontSize = 16;
        fixture.Settle();
        int measured = ExpectedListWidth(combo, caption);
        combo.DropDownWidth.Should().Be(Math.Min(Math.Max(measured, 200), 600));
        combo.DropDownWidth.Should().BeGreaterThan(originalWidth);
        combo.Bounds.Width.Should().Be(100);
    }

    [AvaloniaTest]
    public void Opened_combo_should_include_its_actual_vertical_scrollbar_in_the_source_width_calculation()
    {
        using FilterFixture fixture = new();
        ToolbarComboBox combo = fixture.Toolbar.GetTestAccessor().tstxtRevisionFilter;
        string[] captions = Enumerable.Range(0, 40).Select(index => $"feature/scrollable-source-completion-{index}").ToArray();
        combo.ItemsSource = captions;
        combo.MaxDropDownHeight = 80;
        combo.ResizeDropDownWidth();
        combo.IsDropDownOpen = true;
        fixture.Settle();
        Popup popup = combo.GetVisualDescendants().OfType<Popup>().Single(part => part.Name == "PART_Popup");
        Control list = popup.Child ?? throw new InvalidOperationException("The actual source-sized list is missing.");
        ScrollBar vertical = list.GetVisualDescendants().OfType<ScrollBar>()
            .Single(scrollBar => scrollBar.Orientation == Orientation.Vertical && scrollBar.IsVisible);
        vertical.Bounds.Width.Should().BeGreaterThan(0);
        int measured = captions.Max(caption => ExpectedListWidth(combo, caption));
        combo.DropDownWidth.Should().Be(Math.Min(Math.Max(measured + (int)vertical.Bounds.Width, 200), 600));
        combo.Bounds.Width.Should().Be(100);
        combo.IsDropDownOpen = false;
        combo.ItemsSource = new[] { captions[0] };
        combo.ResizeDropDownWidth();
        combo.IsDropDownOpen = true;
        fixture.Settle();
        list.GetVisualDescendants().OfType<ScrollBar>()
            .Where(scrollBar => scrollBar.Orientation == Orientation.Vertical)
            .Should().OnlyContain(scrollBar => !scrollBar.IsVisible);
        int singleMeasured = ExpectedListWidth(combo, captions[0]);
        combo.DropDownWidth.Should().Be(Math.Min(Math.Max(singleMeasured, 200), 600), "a prior long list must not retain its old scrollbar allocation");
    }

    [AvaloniaTest]
    public void Toolbar_menu_scope_should_rebind_release_removed_rows_and_preserve_local_values()
    {
        using FilterFixture fixture = new();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnBranchFilter");
        (TemplatedControl secondOwner, _) = fixture.Menu("tsddbtnRevisionFilter");
        MenuItem row = menu.Items.OfType<MenuItem>().First();
        row.FontWeight = FontWeight.Bold;
        menu.ShowAt(owner);
        fixture.Settle();
        secondOwner.FontSize = 16;
        secondOwner.FlowDirection = FlowDirection.RightToLeft;
        WinFormsToolStripMenuSizer.ConfigureToolbarDropDown(menu, secondOwner);
        menu.Hide();
        menu.ShowAt(secondOwner);
        fixture.Settle();
        row.FontSize.Should().Be(16);
        row.FontWeight.Should().Be(FontWeight.Bold);
        row.FlowDirection.Should().Be(FlowDirection.RightToLeft);
        menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
        menu.Items.Remove(row);
        fixture.Settle();
        row.Classes.Should().NotContain("gitextensions-filter-menu");
        row.IsSet(Control.WidthProperty).Should().BeFalse();
        row.FontWeight.Should().Be(FontWeight.Bold);
        WinFormsToolStripMenuSizer.ClearToolbarDropDown(menu);
        menu.FlyoutPresenterClasses.Should().NotContain("gitextensions-filter-menu");
        menu.Items.OfType<MenuItem>().Should().OnlyContain(item => !item.Classes.Contains("gitextensions-filter-menu"));
    }

    [AvaloniaTest]
    public void Open_toolbar_menu_should_remeasure_retained_caption_gesture_and_local_font_changes()
    {
        using FilterFixture fixture = new();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnBranchFilter");
        menu.ShowAt(owner);
        fixture.Settle();
        MenuItem row = menu.Items.OfType<MenuItem>().First();
        double originalWidth = row.Bounds.Width;
        row.Header = "_A substantially longer source caption for a retained filter command";
        row.FontSize = 16;
        row.InputGesture = new KeyGesture(Key.F12, KeyModifiers.Control | KeyModifiers.Shift);
        fixture.Settle();
        row.Bounds.Width.Should().BeGreaterThan(originalWidth);
        NativeToolStripDropDownLayout.Group sourceMetrics = new(owner, menu.Items.OfType<Control>().ToArray(), null, null);
        row.Bounds.Width.Should().Be(sourceMetrics.ItemWidth);
        row.Bounds.Height.Should().Be(sourceMetrics.ItemHeight);
        ContentPresenter caption = row.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(part => part.Name == "PART_HeaderPresenter" && ReferenceEquals(part.TemplatedParent, row));
        Grid.GetColumnSpan(caption).Should().Be(1);
        row.InputGesture = null;
        fixture.Settle();
        Grid.GetColumnSpan(caption).Should().Be(2);
        row.FontSize.Should().Be(16);
    }

    [AvaloniaTest]
    public void Retiring_a_toolbar_scope_during_a_value_callback_should_not_leak_the_returned_value()
    {
        using FilterFixture fixture = new();
        (TemplatedControl owner, MenuFlyout menu) = fixture.Menu("tsddbtnBranchFilter");
        MenuItem row = menu.Items.OfType<MenuItem>().First();
        owner.FontSize = 16;
        bool retired = false;
        row.PropertyChanged += (_, change) =>
        {
            if (!retired && change.Property == TemplatedControl.FontSizeProperty)
            {
                retired = true;
                WinFormsToolStripMenuSizer.ClearToolbarDropDown(menu);
            }
        };
        menu.ShowAt(owner);
        fixture.Settle();
        retired.Should().BeTrue();
        row.Classes.Should().NotContain("gitextensions-filter-menu");
        row.IsSet(Control.WidthProperty).Should().BeFalse();
        row.FontSize.Should().Be(11 * 96d / 72, "the disposed template-priority value must not survive its synchronous retirement callback");
    }

    private static TextBox Editor(ToolbarComboBox combo)
        => combo.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");

    private static Color ColorOf(IBrush? brush)
        => brush is ISolidColorBrush solid ? solid.Color
            : throw new InvalidOperationException("The actual source palette requires a resolved solid color.");

    private static PixelRect PhysicalBounds(Control control)
    {
        // Logical zero can be the right edge of an RTL visual. Compare actual screen
        // extents so this assertion proves native physical placement, not a mirror artifact.
        PixelPoint first = control.PointToScreen(default);
        PixelPoint opposite = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return new PixelRect(Math.Min(first.X, opposite.X), Math.Min(first.Y, opposite.Y),
            Math.Abs(opposite.X - first.X), Math.Abs(opposite.Y - first.Y));
    }

    private sealed class FilterFixture : IDisposable
    {
        public FilterFixture(bool rightToLeft = false, bool dark = false)
        {
            Toolbar = new() { Width = 1000, VerticalAlignment = VerticalAlignment.Top };
            IGitModule module = Substitute.For<IGitModule>();
            module.IsValidGitWorkingDir().Returns(true);
            RevisionGridFilter = Substitute.For<IRevisionGridFilter>();
            Toolbar.Bind(() => module, RevisionGridFilter);
            IReadOnlyList<IGitRef> refs =
            [
                new GitRef(module, ObjectId.Random(), "refs/heads/main"),
                new GitRef(module, ObjectId.Random(), "refs/heads/feature/filters"),
                new GitRef(module, ObjectId.Random(), "refs/heads/feature/other"),
            ];
            Toolbar.RefreshRevisionFunction(_ => refs);
            Canvas canvas = new();
            Canvas.SetLeft(Toolbar, 300);
            Canvas.SetTop(Toolbar, 12);
            canvas.Children.Add(Toolbar);
            Window = new()
            {
                Width = 1600,
                Height = 600,
                FontSize = 11 * 96d / 72,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
                FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Resources = { ["GitExtensionsUiFontSize"] = 11 * 96d / 72 },
                Content = canvas,
            };
            Window.Show();
            Settle();
        }

        public FilterToolBar Toolbar { get; }

        public IRevisionGridFilter RevisionGridFilter { get; }

        public Window Window { get; }

        public IBrush ResourceBrush(string key)
            => Window.TryFindResource(key, Window.ActualThemeVariant, out object? resource) && resource is IBrush brush
                ? brush : throw new InvalidOperationException($"The source color resource '{key}' is missing.");

        public (TemplatedControl Owner, MenuFlyout Menu) Menu(string name)
        {
            TemplatedControl owner = Toolbar.Strip.Items.OfType<TemplatedControl>().Single(item => item.Name == name);
            MenuFlyout? menu = owner switch
            {
                SplitButton split => split.Flyout as MenuFlyout,
                DropDownButton dropDown => dropDown.Flyout as MenuFlyout,
                _ => null,
            };
            return (owner, menu ?? throw new InvalidOperationException("The retained source toolbar item has no menu."));
        }

        public void Click(Control control, Point? localPoint = null)
        {
            TopLevel input = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The actual control has no owned input root.");
            Point local = localPoint ?? new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
            Point point = control.TranslatePoint(local, input) ?? throw new InvalidOperationException("The actual control has no input coordinate.");
            input.MouseMove(point);
            input.MouseDown(point, MouseButton.Left);
            input.MouseUp(point, MouseButton.Left);
            Settle();
        }

        public void Move(Control control)
        {
            TopLevel input = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException("The actual control has no owned input root.");
            Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), input)
                ?? throw new InvalidOperationException("The actual control has no input coordinate.");
            input.MouseMove(point);
            Settle();
        }

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        public void AssertPixel(Control control, Point point, Color expected)
            => Pixel(control, point).Should().Be(expected);

        public Color Pixel(Control control, Point point)
        {
            TopLevel root = TopLevel.GetTopLevel(control)
                ?? throw new InvalidOperationException("The retained toolbar owner has no actual frame root.");
            Point actual = control.TranslatePoint(point, root)
                ?? throw new InvalidOperationException("The retained owner has no actual frame coordinate.");
            using WriteableBitmap frame = root.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The actual pointer route must produce a rendered frame.");
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(stream)
                ?? throw new InvalidOperationException("The actual toolbar frame cannot be decoded.");
            SKColor pixel = pixels.GetPixel((int)actual.X, (int)actual.Y);
            return Color.FromArgb(pixel.Alpha, pixel.Red, pixel.Green, pixel.Blue);
        }

        public void Dispose()
        {
            Toolbar.GetTestAccessor().tscboBranchFilter.IsDropDownOpen = false;
            Toolbar.GetTestAccessor().tstxtRevisionFilter.IsDropDownOpen = false;
            foreach (TemplatedControl owner in Toolbar.Strip.Items.OfType<TemplatedControl>())
            {
                if (owner is SplitButton split)
                {
                    split.Flyout?.Hide();
                }
                else if (owner is DropDownButton dropDown)
                {
                    dropDown.Flyout?.Hide();
                }
            }

            Window.Close();
            Toolbar.Strip.Dispose();
        }
    }
}
