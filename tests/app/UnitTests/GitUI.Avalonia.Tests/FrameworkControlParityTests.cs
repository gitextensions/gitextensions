using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Extensibility.Settings;
using GitExtensions.ParityCapture;
using GitUI.Compat;
using GitUI.SettingControlBindings;
using GitUI.UserControls;
using NSubstitute;
using AvaloniaEllipse = Avalonia.Controls.Shapes.Ellipse;
using AvaloniaPath = Avalonia.Controls.Shapes.Path;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[Category("P1_7")]
public sealed class FrameworkControlParityTests
{
    [AvaloniaTest]
    public void Native_dialog_surfaces_should_keep_their_own_palette_and_input_states([Values] bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox system = new() { ItemsSource = new[] { "Selected" }, SelectedIndex = 0, Classes = { "gitextensions-system-combo" } };
        ComboBox flat = new() { IsEditable = true, Classes = { "gitextensions-flat-combo" } };
        ComboBox picker = new() { IsEditable = true, Classes = { "gitextensions-branch-picker" } };
        HyperlinkButton link = new() { Content = "Documentation", Classes = { "gitextensions-native-link-label" } };
        ProgressBar progress = new() { Value = 65 };
        TabItem page = new() { Header = "Selected", Classes = { "gitextensions-dialog-tab" } };
        TabControl tabs = new() { Items = { page }, Classes = { "gitextensions-native-tabs" } };
        Window host = Show(theme, new StackPanel { Children = { system, flat, picker, link, progress, tabs } });
        try
        {
            GetColor(Chrome(system).Background).Should().Be(GetResourceColor("GitExtensionsNativeComboFaceBrush", theme));
            GetColor(system.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "ContentPresenter").Foreground)
                .Should().Be(GetResourceColor("GitExtensionsNativeComboTextBrush", theme));
            system.IsEditable = true;
            system.Height = 21;
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            GetColor(Chrome(system).BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboSystemEditBorderBrush", theme));
            TextBox inner = Find<TextBox>(system, "PART_EditableTextBox");
            inner.Margin.Should().Be(new Thickness(1, 1, 0, 1));
            Point origin = inner.TranslatePoint(default, system)!.Value;
            origin.Y.Should().BeGreaterThanOrEqualTo(1);
            (origin.Y + inner.Bounds.Height).Should().BeLessThanOrEqualTo(system.Bounds.Height - 1);
            GetColor(inner.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
            GetColor(progress.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeProgressForegroundBrush", theme));
            if (dark)
            {
                GetColor(progress.Foreground).Should().Be(GetResourceColor("GitExtensionsWindowTextBrush", theme));
                GetColor(page.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_LayoutRoot").Background)
                    .Should().Be(GetResourceColor("GitExtensionsNativeTabSelectedBackgroundBrush", theme));
            }

            link.GetVisualDescendants().OfType<TextBlock>().Single().TextDecorations.Should().ContainSingle()
                .Which.Location.Should().Be(TextDecorationLocation.Underline);
            ContentPresenter caption = Find<ContentPresenter>(link, "PART_ContentPresenter");
            caption.BorderThickness.Should().Be(new Thickness(0, 0, 0, 1));
            caption.CornerRadius.Should().Be(new CornerRadius(0));
            GetColor(caption.BorderBrush).Should().Be(GetColor(caption.Foreground));
            Chrome(flat).BorderThickness.Should().Be(new Thickness(0));
            Find<TextBox>(flat, "PART_EditableTextBox").Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            Chrome(flat).BorderThickness.Should().NotBe(new Thickness(0));
            Find<TextBox>(picker, "PART_EditableTextBox").Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            GetColor(Chrome(picker).BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboIdleBorderBrush", theme));
            Chrome(flat).BorderThickness.Should().Be(new Thickness(0));
        }
        finally
        {
            host.Close();
        }

        static Border Chrome(ComboBox control) => control.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Background");
    }

    [AvaloniaTest]
    public void Flat_combo_hover_should_keep_the_edit_and_button_separate([Values] bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        WatermarkComboBox combo = new() { Width = 200, Watermark = "Filter files", Classes = { "gitextensions-flat-combo" } };
        Button other = new() { Content = "Other" };
        Window host = Show(theme, new StackPanel { Children = { other, combo } });
        try
        {
            other.Focus().Should().BeTrue();
            Border frame = Find<Border>(combo, "Background");
            Border arrow = Find<Border>(combo, "DropDownOverlay");
            PathIcon glyph = Find<PathIcon>(combo, "DropDownGlyph");
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            arrow.IsVisible.Should().BeTrue();
            arrow.Bounds.Width.Should().Be(16);
            glyph.Bounds.Size.Should().Be(new Size(5, 3));
            Rect allocation = editor.Bounds;
            foreach (Control part in new Control[] { other, editor, arrow })
            {
                host.MouseMove(part.TranslatePoint(new Point(part.Bounds.Width / 2, part.Bounds.Height / 2), host)!.Value);
                Dispatcher.UIThread.RunJobs();
                part.IsPointerOver.Should().BeTrue();
                editor.Bounds.Should().Be(allocation);
                frame.BorderThickness.Should().Be(new Thickness(0));
                GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
                GetColor(arrow.Background).Should().Be(GetResourceColor("GitExtensionsControlBackgroundBrush", theme));
            }

            editor.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            GetColor(frame.BorderBrush).Should().Be(GetColor(frame.Background));
            combo.Classes.Add("file-filter-invalid");
            Dispatcher.UIThread.RunJobs();
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsInvalidFilterBackgroundBrush", theme));
            GetColor(editor.Background).Should().Be(GetColor(frame.Background));
            GetColor(frame.BorderBrush).Should().Be(GetColor(frame.Background));
            GetColor(arrow.Background).Should().Be(GetResourceColor("GitExtensionsControlBackgroundBrush", theme));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Tab_hover_should_repaint_only_the_unselected_header([Values] bool dark, [Values] bool workspace)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        string tabClass = workspace ? "gitextensions-workspace-tab" : "gitextensions-dialog-tab";
        string prefix = workspace ? "GitExtensionsBrowseTab" : "GitExtensionsNativeTab";
        TabItem selected = new() { Header = "First", Classes = { tabClass } };
        TabItem other = new() { Header = "Second", Classes = { tabClass } };
        TabControl tabs = new()
        {
            Classes = { workspace ? "gitextensions-workspace-tabs" : "gitextensions-native-tabs" },
            Items = { selected, other },
            SelectedIndex = 0,
        };
        Window host = Show(theme, tabs);
        try
        {
            Border active = Find<Border>(selected, "PART_LayoutRoot");
            Border inactive = Find<Border>(other, "PART_LayoutRoot");
            Color activeColor = GetResourceColor(prefix + "SelectedBackgroundBrush", theme);
            Color idleColor = GetResourceColor(prefix + "UnselectedBackgroundBrush", theme);
            Rect allocation = inactive.Bounds;
            Point first = Center(selected);
            host.MouseMove(first);
            host.MouseDown(first, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            GetColor(active.Background).Should().Be(activeColor);
            host.MouseUp(first, Avalonia.Input.MouseButton.Left);
            GetColor(inactive.Background).Should().Be(idleColor);

            host.MouseMove(Center(other));
            Dispatcher.UIThread.RunJobs();
            other.IsPointerOver.Should().BeTrue();
            GetColor(active.Background).Should().Be(activeColor);
            GetColor(inactive.Background).Should().Be(GetResourceColor("GitExtensionsNativeTabHoverBackgroundBrush", theme));
            GetColor(inactive.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeTabBorderBrush", theme));
            inactive.Bounds.Should().Be(allocation);
            tabs.SelectedIndex.Should().Be(0);

            host.Resources["GitExtensionsNativeTabHoverBackgroundBrush"] = Brushes.Magenta;
            Dispatcher.UIThread.RunJobs();
            GetColor(inactive.Background).Should().Be(Colors.Magenta);
            host.MouseMove(first);
            Dispatcher.UIThread.RunJobs();
            GetColor(inactive.Background).Should().Be(idleColor);
            other.IsEnabled = false;
            host.MouseMove(Center(other));
            Dispatcher.UIThread.RunJobs();
            GetColor(inactive.Background).Should().NotBe(Colors.Magenta);
        }
        finally
        {
            host.Close();
        }

        Point Center(TabItem tab) => tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), host)!.Value;
    }

    [AvaloniaTest]
    public void Native_multiline_edit_should_reserve_requested_scrollbars([Values] bool both)
    {
        TextBox edit = new()
        {
            AcceptsReturn = true,
            Classes = { both ? "gitextensions-scroll-both" : "gitextensions-scroll-vertical" },
            Height = 64,
            Width = 160,
        };
        Window host = Show(ThemeVariant.Light, edit);
        try
        {
            ScrollViewer viewer = edit.GetVisualDescendants().OfType<ScrollViewer>().Single();
            ScrollBar[] bars = [.. viewer.GetVisualDescendants().OfType<ScrollBar>()];
            foreach (string text in new[] { string.Empty, "Short", string.Join(Environment.NewLine, Enumerable.Repeat(new string('x', 80), 12)) })
            {
                edit.Text = text;
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                bars.Single(bar => bar.Orientation == Orientation.Vertical).IsEffectivelyVisible.Should().BeTrue();
                bars.Single(bar => bar.Orientation == Orientation.Horizontal).IsEffectivelyVisible.Should().Be(both);
                viewer.Viewport.Width.Should().BeLessThan(edit.Bounds.Width - 16);
            }

            viewer.ScrollToEnd();
            host.UpdateLayout();
            viewer.Offset.Y.Should().BePositive();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("Hide help", 58)]
    [TestCase("Show options", 0)]
    [TestCase("Gource project", 0)]
    public void Native_link_should_exclude_the_extra_label_width_from_its_rule(string text, int fixedWidth)
    {
        HyperlinkButton link = new()
        {
            Classes = { "gitextensions-native-link-label" },
            Content = text,
            Padding = new Thickness(0),
        };
        if (fixedWidth == 0)
        {
            WinFormsAutoSizeContentControl.Attach(link, 7, 15);
        }
        else
        {
            link.Width = fixedWidth;
        }

        Window host = Show(ThemeVariant.Light, new StackPanel { Orientation = Orientation.Horizontal, Children = { link } });
        try
        {
            ContentPresenter caption = Find<ContentPresenter>(link, "PART_ContentPresenter");
            TextBlock label = caption.GetVisualDescendants().OfType<TextBlock>().Single();
            caption.Bounds.Width.Should().BeApproximately(label.TextLayout.Width, 1);
            caption.Bounds.Width.Should().BeLessThan(link.Bounds.Width);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Stretched_link_should_underline_only_its_caption([Values(HorizontalAlignment.Left, HorizontalAlignment.Center)] HorizontalAlignment alignment)
    {
        HyperlinkButton link = new()
        {
            Classes = { "gitextensions-native-link-label" },
            Content = "Git Extensions",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = alignment,
            Padding = new Thickness(0),
        };
        Window host = Show(ThemeVariant.Light, link);
        try
        {
            ContentPresenter caption = Find<ContentPresenter>(link, "PART_ContentPresenter");
            TextBlock text = caption.GetVisualDescendants().OfType<TextBlock>().Single();
            caption.Bounds.Width.Should().BeApproximately(text.DesiredSize.Width, 1);
            caption.Bounds.Width.Should().BeLessThan(link.Bounds.Width);
            double offset = alignment == HorizontalAlignment.Left ? 0 : (link.Bounds.Width - caption.Bounds.Width) / 2;
            caption.TranslatePoint(default, link)!.Value.X.Should().BeApproximately(offset, 1);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Native_dialog_should_prefer_the_first_command_link_unless_a_default_is_explicit([Values] bool explicitDefault)
    {
        TaskDialogCommandLinkButton command = new("Open");
        TaskDialogPage page = new()
        {
            Buttons = { TaskDialogButton.Cancel, command },
            DefaultButton = explicitDefault ? TaskDialogButton.Cancel : null,
        };
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            Button selected = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault);
            selected.Classes.Contains("gitextensions-command-link").Should().Be(!explicitDefault);
            selected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        TaskDialogButton result = TaskDialog.ShowDialog(null, page);
        observer.Failure.Should().BeNull();
        observer.Count.Should().Be(1);
        result.Should().BeSameAs(explicitDefault ? TaskDialogButton.Cancel : command);
    }

    [AvaloniaTest]
    public void Native_dialog_should_skip_the_menu_and_not_replay_a_detached_file_focus_request()
    {
        using JoinableTaskContextTestScope context = new();
        MenuItem title = new() { Header = "_Start" };
        Menu menu = new() { TabIndex = 0, Items = { title } };
        TextBox editor = new() { TabIndex = 1 };
        using GitUI.FileStatusList files = new();
        files.Focus();
        using ShellTestWindow host = new()
        {
            Content = new StackPanel { Children = { menu, editor, files } },
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        editor.IsFocused.Should().BeTrue();
        title.IsSelected.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Exception_details_grid_should_follow_both_live_column_widths()
    {
        BugReporter.ExceptionDetails details = new() { Width = 580, Height = 370 };
        Window host = Show(ThemeVariant.Light, details);
        try
        {
            ListBox list = details.GetTestAccessor().ExceptionDetailsListView;
            Check(101, 350);
            details.PropertyColumnWidth = 148;
            Check(148, 350);
            details.InformationColumnWidth = 240;
            Check(148, 240);

            void Check(double property, double information)
            {
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Canvas grid = (Canvas)AdornerLayer.GetAdorner(list)!;
                grid.Children.Where(line => line.Bounds.Width == 1).Select(Canvas.GetLeft)
                    .Should().Equal(property - 1, property + information - 1);
                grid.Children.Should().Contain(line => line.Bounds.Height == 1 && line.Bounds.Width > 450);
            }
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void List_grid_lines_should_follow_columns_and_the_empty_viewport(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("60,*,50"), Height = 22 };
        ListGridLines.AddColumnDividers(row);
        ListBox list = new() { Height = 132, Width = 240 };
        ListGridLines.SetColumns(list, [70, 80]);
        Window host = Show(theme, new StackPanel { Children = { row, list } });
        try
        {
            row.Children.OfType<Border>().Select(Grid.GetColumn).Should().Equal(0, 1);
            foreach (Border divider in row.Children.OfType<Border>())
            {
                GetColor(divider.Background).Should().Be(GetResourceColor("GitExtensionsDataGridViewGridLineBrush", theme));
                divider.IsHitTestVisible.Should().BeFalse();
                divider.Bounds.Height.Should().Be(row.Bounds.Height);
            }

            Canvas columns = (Canvas)AdornerLayer.GetAdorner(list)!;
            columns.Children.Select(Canvas.GetLeft).Should().Equal(69, 149);
            columns.Children.Should().OnlyContain(line => line.Bounds.Height > 100 && !line.IsHitTestVisible);
            Color column = GetColor(((Border)columns.Children[0]).Background);
            column.Should().Be(GetResourceColor("GitExtensionsListColumnDividerBrush", theme));
            column.Should().Be(Color.Parse(dark ? "#495663" : "#E5F0FF"));
            ListGridLines.SetColumns(list, [100], gridLines: true);
            Dispatcher.UIThread.RunJobs();
            Canvas grid = (Canvas)AdornerLayer.GetAdorner(list)!;
            grid.Children.Should().Contain(line => line.Bounds.Height == 1 && line.Bounds.Width > 200);
            grid.Children.Should().Contain(line => Canvas.GetLeft(line) == 99 && line.Bounds.Height > 100);
            Color gridColor = GetColor(((Border)grid.Children[0]).Background);
            gridColor.Should().Be(GetResourceColor("GitExtensionsListGridLineBrush", theme));
            gridColor.Should().Be(dark ? Color.Parse("#D7D7D7") : GetResourceColor("GitExtensionsControlBackgroundBrush", theme));
            list.Height = 66;
            host.UpdateLayout();
            grid.Children.Should().OnlyContain(line => line.Bounds.Bottom <= 66);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_disabled_caption_should_use_the_same_theme_role_as_the_disabled_checkbox(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBlock caption = new() { Classes = { "gitextensions-dialog-label", "gitextensions-native-disabled-caption" }, Text = "Specific Key Id" };
        StackPanel parent = new() { Children = { caption } };
        Window host = Show(theme, parent);
        try
        {
            Color enabled = GetColor(caption.Foreground);
            parent.IsEnabled = false;
            GetColor(caption.Foreground).Should().Be(GetResourceColor("GitExtensionsKnownColorControlDarkBrush", theme));
            parent.IsEnabled = true;
            GetColor(caption.Foreground).Should().Be(enabled);
            caption.IsEnabled = false;
            GetColor(caption.Foreground).Should().Be(GetResourceColor("GitExtensionsKnownColorControlDarkBrush", theme));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void CheckBox_and_RadioButton_should_use_compact_WinForms_glyphs_and_state_colors()
    {
        foreach (ThemeVariant themeVariant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            CheckBox checkBox = new()
            {
                Content = "Check",
                IsThreeState = true,
            };
            RadioButton radioButton = new()
            {
                Content = "Radio",
            };
            Window window = Show(themeVariant, new StackPanel { Children = { checkBox, radioButton } });
            try
            {
                Border checkIndicator = Find<Border>(checkBox, "PART_Indicator");
                AvaloniaPath checkGlyph = Find<AvaloniaPath>(checkBox, "PART_CheckGlyph");
                Border indeterminateGlyph = Find<Border>(checkBox, "PART_IndeterminateGlyph");
                ContentPresenter checkContent = checkBox.GetVisualDescendants().OfType<ContentPresenter>().Single();
                Border radioIndicator = Find<Border>(radioButton, "PART_Indicator");
                AvaloniaEllipse radioGlyph = Find<AvaloniaEllipse>(radioButton, "PART_CheckedGlyph");

                checkBox.Bounds.Height.Should().Be(19);
                radioButton.Bounds.Height.Should().Be(19);
                checkIndicator.Bounds.Size.Should().Be(new Size(13, 13));
                radioIndicator.Bounds.Size.Should().Be(new Size(13, 13));
                checkContent.Margin.Should().Be(new Thickness(1.5, 0, -1.5, 0));
                checkContent.Padding.Should().Be(new Thickness(1.5, 0, 1.5, 0));
                checkIndicator.CornerRadius.Should().Be(new CornerRadius(3));
                radioIndicator.CornerRadius.Should().Be(new CornerRadius(7));
                checkGlyph.IsVisible.Should().BeFalse();
                indeterminateGlyph.IsVisible.Should().BeFalse();
                radioGlyph.IsVisible.Should().BeFalse();
                Color nativeBorder = Color.Parse(themeVariant == ThemeVariant.Light ? "#626262" : "#AAAAAA");
                GetColor(checkIndicator.BorderBrush).Should().Be(nativeBorder);
                GetColor(radioIndicator.BorderBrush).Should().Be(nativeBorder);

                using (AvaloniaControlStateDriver.Apply(radioButton, new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed }))
                {
                    radioButton.IsChecked.Should().BeFalse();
                    radioGlyph.IsVisible.Should().BeTrue();
                    GetColor(radioGlyph.Fill).Should().Be(GetResourceColor("GitExtensionsNativeRadioPressedCenterBrush", themeVariant));
                    GetColor(radioGlyph.Fill).Should().Be(themeVariant == ThemeVariant.Light ? Colors.White : Colors.Black);
                }

                radioGlyph.IsVisible.Should().BeFalse();

                checkBox.IsChecked = true;
                radioButton.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                checkGlyph.IsVisible.Should().BeTrue();
                radioGlyph.IsVisible.Should().BeTrue();
                Color nativeSelected = Color.Parse(themeVariant == ThemeVariant.Light ? "#005FB8" : "#60CDFF");
                GetColor(checkIndicator.Background).Should().Be(nativeSelected);
                GetColor(radioIndicator.Background).Should().Be(nativeSelected);

                foreach (ToggleButton toggle in new ToggleButton[] { checkBox, radioButton })
                {
                    Border indicator = Find<Border>(toggle, "PART_Indicator");
                    TemplatedControl.GetIsTemplateFocusTarget(indicator).Should().BeFalse();
                    TemplatedControl.GetIsTemplateFocusTarget(toggle.GetVisualDescendants().OfType<ContentPresenter>().Single()).Should().BeTrue();
                    using (AvaloniaControlStateDriver.Apply(toggle, new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover }))
                    {
                        GetColor(toggle.Background).Should().Be(GetResourceColor("GitExtensionsNativeToggleSelectedHoverBrush", themeVariant));
                        GetColor(indicator.Background).Should().Be(Color.Parse(themeVariant == ThemeVariant.Light ? "#196EBF" : "#5BBDE9"));
                        GetColor(indicator.BorderBrush).Should().Be(GetColor(indicator.Background));
                    }

                    using (AvaloniaControlStateDriver.Apply(toggle, new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed }))
                    {
                        GetColor(toggle.Background).Should().Be(GetResourceColor("GitExtensionsNativeToggleSelectedPressedBrush", themeVariant));
                        GetColor(indicator.Background).Should().Be(Color.Parse(themeVariant == ThemeVariant.Light ? "#327EC5" : "#55ACD4"));
                        GetColor(indicator.BorderBrush).Should().Be(GetColor(indicator.Background));
                    }
                }

                checkBox.IsChecked = null;
                Dispatcher.UIThread.RunJobs();
                checkGlyph.IsVisible.Should().BeFalse();
                indeterminateGlyph.IsVisible.Should().BeTrue();
                GetColor(checkIndicator.Background).Should().Be(nativeSelected);

                checkBox.IsEnabled = false;
                radioButton.IsEnabled = false;
                Dispatcher.UIThread.RunJobs();
                GetColor(checkBox.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeToggleDisabledTextBrush", themeVariant));
                GetColor(checkBox.Foreground).Should().Be(Color.Parse(themeVariant == ThemeVariant.Light ? "#555555" : "#111111"));
                GetColor(radioButton.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeToggleDisabledTextBrush", themeVariant));
                GetColor(checkIndicator.Background).Should().Be(GetResourceColor("GitExtensionsNativeToggleDisabledFillBrush", themeVariant));
                GetColor(radioGlyph.Fill).Should().Be(GetResourceColor("GitExtensionsNativeRadioInactiveCenterBrush", themeVariant));
                checkBox.IsChecked = true;
                GetColor(checkIndicator.Background).Should().Be(Color.Parse(themeVariant == ThemeVariant.Light ? "#C3C3C3" : "#4A4A4A"));
                GetColor(checkIndicator.BorderBrush).Should().Be(GetColor(checkIndicator.Background));
                GetColor(checkGlyph.Stroke).Should().Be(GetResourceColor("GitExtensionsNativeToggleDisabledGlyphBrush", themeVariant));

                checkBox.IsChecked = false;
                GetColor(checkIndicator.Background).Should().Be(GetResourceColor("GitExtensionsControlBackgroundBrush", themeVariant));
                GetColor(checkIndicator.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeToggleDisabledBorderBrush", themeVariant));
                radioButton.IsChecked = false;
                Dispatcher.UIThread.RunJobs();
                radioGlyph.IsVisible.Should().BeFalse();
                GetColor(radioIndicator.Background).Should().Be(GetResourceColor("GitExtensionsNativeRadioUncheckedDisabledBrush", themeVariant));
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void CheckBox_and_RadioButton_should_refresh_unchecked_colors_on_theme_change()
    {
        CheckBox checkBox = new() { Content = "Check" };
        RadioButton radioButton = new() { Content = "Radio" };
        Window window = Show(ThemeVariant.Light, new StackPanel { Children = { checkBox, radioButton } });
        try
        {
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
            {
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                bool dark = theme == ThemeVariant.Dark;
                Color fill = Color.Parse(dark ? "#242424" : "#F3F3F3");
                Color border = Color.Parse(dark ? "#AAAAAA" : "#626262");
                foreach (ToggleButton toggle in new ToggleButton[] { checkBox, radioButton })
                {
                    Border indicator = Find<Border>(toggle, "PART_Indicator");
                    GetColor(indicator.Background).Should().Be(fill);
                    GetColor(indicator.BorderBrush).Should().Be(border);

                    using (AvaloniaControlStateDriver.Apply(toggle, new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover }))
                    {
                        GetColor(indicator.Background).Should().Be(Color.Parse(dark ? "#313131" : "#EAEAEA"));
                        GetColor(indicator.BorderBrush).Should().Be(border);
                    }

                    using (AvaloniaControlStateDriver.Apply(toggle, new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed }))
                    {
                        GetColor(indicator.Background).Should().Be(Color.Parse(dark ? "#373737" : "#E2E2E2"));
                        GetColor(indicator.BorderBrush).Should().Be(Color.Parse(dark ? "#4A4A4A" : "#C3C3C3"));
                    }

                    toggle.IsChecked.Should().BeFalse();
                    GetColor(indicator.Background).Should().Be(fill);
                    GetColor(indicator.BorderBrush).Should().Be(border);
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Toggle_focus_cues_should_follow_the_window_after_keyboard_navigation()
    {
        CheckBox checkBox = new() { Content = "Check" };
        RadioButton radioButton = new() { Content = "Radio" };
        Button other = new() { Content = "Other" };
        Window window = Show(ThemeVariant.Light, new StackPanel { Children = { other, checkBox, radioButton } });
        try
        {
            foreach (ToggleButton toggle in new ToggleButton[] { checkBox, radioButton })
            {
                ContentPresenter caption = Find<ContentPresenter>(toggle, "PART_ToggleCaption");
                caption.Padding.Left.Should().BeGreaterThan(1, "the focus cue has room to surround the caption");
                caption.Padding.Right.Should().Be(caption.Padding.Left);
                (caption.Margin.Left + caption.Padding.Left).Should().Be(3, "the caption keeps its original text origin");
                (caption.Margin.Left + caption.Margin.Right + caption.Padding.Left + caption.Padding.Right)
                    .Should().Be(3, "the focus cue does not enlarge the original caption width");
                toggle.Focus(Avalonia.Input.NavigationMethod.Pointer).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                AdornerLayer.GetAdorner(caption).Should().BeOfType<WinFormsFocusAdorner>()
                    .Which.IsVisible.Should().BeFalse("a fresh pointer focus leaves the native focus cue hidden");
            }

            other.Focus(Avalonia.Input.NavigationMethod.Tab).Should().BeTrue();
            WinFormsKeyboardCues.GetVisible(window).Should().BeTrue();

            foreach (ToggleButton toggle in new ToggleButton[] { checkBox, radioButton })
            {
                ContentPresenter caption = Find<ContentPresenter>(toggle, "PART_ToggleCaption");
                toggle.Focus(Avalonia.Input.NavigationMethod.Pointer).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                WinFormsFocusAdorner adorner = AdornerLayer.GetAdorner(caption).Should().BeOfType<WinFormsFocusAdorner>().Subject;
                adorner.IsVisible.Should().BeTrue("the window keeps its focus cues after keyboard navigation");
                AdornerLayer.GetIsClipEnabled(adorner).Should().BeFalse("the label's focus cue extends beyond the layout width");
                other.Focus(Avalonia.Input.NavigationMethod.Pointer).Should().BeTrue();
                AdornerLayer.GetAdorner(caption).Should().BeNull();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Newly_displayed_toggle_views_should_keep_their_own_focus_cues()
    {
        CheckBox first = new() { Content = "First" };
        RadioButton second = new() { Content = "Second" };
        UserControl firstView = new() { Content = first };
        ContentControl host = new() { Content = firstView };
        Window window = Show(ThemeVariant.Light, host);
        try
        {
            first.Focus(Avalonia.Input.NavigationMethod.Tab).Should().BeTrue();
            WinFormsKeyboardCues.GetVisible(firstView).Should().BeTrue();
            WinFormsKeyboardCues.GetVisible(window).Should().BeTrue();

            UserControl secondView = new() { Content = second };
            host.Content = secondView;
            Dispatcher.UIThread.RunJobs();
            second.Focus(Avalonia.Input.NavigationMethod.Pointer).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();

            ContentPresenter caption = Find<ContentPresenter>(second, "PART_ToggleCaption");
            WinFormsKeyboardCues.GetVisible(secondView).Should().BeFalse();
            AdornerLayer.GetAdorner(caption).Should().BeOfType<WinFormsFocusAdorner>().Which.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Process_output_should_use_the_native_edit_frame(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        AvaloniaEdit.TextEditor output = new() { Classes = { "gitextensions-plain-console-output" } };
        Window host = Show(theme, new Panel { Classes = { "gitextensions-process-output" }, Children = { output } });
        try
        {
            GetColor(output.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeEditBorderBrush", theme));
            output.BorderThickness.Should().Be(new Thickness(1));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Patch_headers_should_share_grid_lines(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        GitUI.PatchGrid grid = new();
        Window host = Show(theme, grid);
        try
        {
            Border[] headers = [.. grid.FindControl<Grid>("columnsGrid")!.Children.OfType<Border>()];
            headers.Should().HaveCount(7);
            Color line = GetResourceColor("GitExtensionsDataGridViewGridLineBrush", theme);
            foreach (Border header in headers)
            {
                GetColor(header.BorderBrush).Should().Be(line);
                header.BorderThickness.Should().Be(header == headers[0] ? new Thickness(1) : new Thickness(0, 1, 1, 1));
            }
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Native_list_selection_should_keep_the_outline_and_label_bounds_when_focus_changes(
        [Values] bool dark, [Values(1, 1.25, 1.5)] double scale, [Values] bool oneClick)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBlock label = new() { Text = "origin" };
        NativeListView list = new() { Classes = { "gitextensions-native-list-items" }, Items = { label, "local" } };
        list.Classes.Set("gitextensions-one-click", oneClick);
        Button outside = new() { Content = "Outside" };
        Window host = Show(theme, new StackPanel { Children = { list, outside } });
        try
        {
            host.SetRenderScaling(scale);
            outside.Focus().Should().BeTrue();
            host.UpdateLayout();
            ListBoxItem item = (ListBoxItem)list.ContainerFromIndex(0)!;
            ContentPresenter surface = Find<ContentPresenter>(item, "PART_ContentPresenter");
            Rect bounds = label.Bounds;
            Point point = item.TranslatePoint(new Point(10, 5), host)!.Value;
            host.MouseMove(point);
            Dispatcher.UIThread.RunJobs();
            item.IsPointerOver.Should().BeTrue();
            item.IsSelected.Should().BeFalse();
            if (oneClick)
            {
                GetColor(surface.Background).Should().Be(Color.Parse(dark ? "#2D3B47" : "#E5F3FF"));
                GetColor(surface.BorderBrush).Should().Be(GetColor(surface.Background));
            }
            else
            {
                GetColor(surface.BorderBrush).A.Should().Be(0);
            }

            host.MouseDown(point, Avalonia.Input.MouseButton.Left);
            try
            {
                CheckSelection(active: true);
            }
            finally
            {
                host.MouseUp(point, Avalonia.Input.MouseButton.Left);
            }

            CheckSelection(active: true);
            host.MouseMove(outside.TranslatePoint(new Point(8, 5), host)!.Value);
            CheckSelection(active: true);
            outside.Focus().Should().BeTrue();
            host.MouseMove(point);
            CheckSelection(active: false);
            host.MouseMove(outside.TranslatePoint(new Point(8, 5), host)!.Value);
            CheckSelection(active: false);
            list.SelectedIndex = -1;
            host.UpdateLayout();
            GetColor(surface.BorderBrush).A.Should().Be(0);
            label.Bounds.Should().Be(bounds);

            void CheckSelection(bool active)
            {
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                list.IsKeyboardFocusWithin.Should().Be(active);
                item.IsSelected.Should().BeTrue();
                bool hot = oneClick && item.IsPointerOver;
                GetColor(surface.Background).Should().Be(GetResourceColor(
                    active || hot ? "GitExtensionsNativeListSelectionBackgroundBrush" : "GitExtensionsNativeListInactiveSelectionBackgroundBrush", theme));
                GetColor(surface.BorderBrush).Should().Be(Color.Parse(hot ? "#000000" : active ? "#0078D4" : dark ? "#1D1D1D" : "#949494"));
                surface.BorderThickness.Should().Be(new Thickness(1 / scale));
                label.Bounds.Should().Be(bounds);
            }
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Grid_hover_should_preserve_the_row_background_behind_cells([Values] bool dark, [Values] bool revisions)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ListBox rows = new() { Classes = { revisions ? "revision-grid" : "gitextensions-data-grid-rows" }, Items = { "main", "origin" } };
        Window host = Show(theme, rows);
        try
        {
            rows.SelectedIndex = 0;
            ListBoxItem first = (ListBoxItem)rows.ContainerFromIndex(0)!;
            ListBoxItem second = (ListBoxItem)rows.ContainerFromIndex(1)!;
            first.Focus().Should().BeTrue();
            host.MouseMove(first.TranslatePoint(new Point(10, 5), host)!.Value);
            Dispatcher.UIThread.RunJobs();
            ContentPresenter selected = Find<ContentPresenter>(first, "PART_ContentPresenter");
            ContentPresenter cell = Find<ContentPresenter>(second, "PART_ContentPresenter");
            IBrush? normal = cell.Background;
            GetColor(selected.Background).Should().Be(GetResourceColor("GitExtensionsDataGridViewSelectionBackgroundBrush", theme));

            host.MouseMove(second.TranslatePoint(new Point(10, 5), host)!.Value);
            Dispatcher.UIThread.RunJobs();
            second.IsPointerOver.Should().BeTrue();
            cell.Background.Should().BeSameAs(normal);
            second.Background = Brushes.Magenta;
            Dispatcher.UIThread.RunJobs();
            cell.Background.Should().BeSameAs(Brushes.Magenta);
            rows.SelectedIndex.Should().Be(0);
            GetColor(selected.Background).Should().Be(GetResourceColor("GitExtensionsDataGridViewSelectionBackgroundBrush", theme));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Framed_grid_headers_should_use_one_device_pixel_and_keep_the_current_column_brush(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        GitUI.Compat.WinFormsControls.DataGridViewTextBoxColumn first = new() { Classes = { "gitextensions-list-header-cell", "gitextensions-leading-column" } };
        Border second = new() { Classes = { "gitextensions-list-header-cell" } };
        Border ordinary = new() { Classes = { "gitextensions-list-header-cell" } };
        ListBox rows = new() { Classes = { "gitextensions-data-grid-rows" }, Items = { "main" } };
        Grid header = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { first, second } };
        Grid.SetColumn(second, 1);
        NativeDataGridViewFrame frame = new() { Child = new StackPanel { Children = { header, rows } } };
        GitUI.Compat.WinFormsControls.DataGridView.TrackCurrentColumn(rows, first);
        Window window = Show(theme, new StackPanel { Children = { frame, ordinary } });
        try
        {
            Color line = GetResourceColor("GitExtensionsDataGridViewGridLineBrush", theme);
            Color face = GetResourceColor("GitExtensionsDataGridViewHeaderBackgroundBrush", theme);
            GetColor(first.BorderBrush).Should().Be(line);
            GetColor(second.BorderBrush).Should().Be(line);
            GetColor(first.Background).Should().Be(face);
            GetColor(second.Background).Should().Be(face);
            GetColor(ordinary.Background).Should().Be(GetResourceColor("GitExtensionsNativeListHeaderBackgroundBrush", theme));
            GetColor(ordinary.BorderBrush).Should().Be(GetResourceColor("GitExtensionsSectionBorderBrush", theme));
            foreach (double scale in new[] { 1.0, 1.25, 1.5 })
            {
                window.SetRenderScaling(scale);
                window.UpdateLayout();
                double pixel = 1 / scale;
                first.BorderThickness.Should().Be(new Thickness(pixel));
                second.BorderThickness.Should().Be(new Thickness(0, pixel, pixel, pixel));
            }

            rows.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            GetColor(first.Background).Should().Be(GetResourceColor("GitExtensionsDataGridViewCurrentHeaderBrush", theme));
            GetColor(second.Background).Should().Be(face);
            window.Resources["GitExtensionsDataGridViewCurrentHeaderBrush"] = Brushes.Magenta;
            window.Resources["GitExtensionsDataGridViewHeaderBackgroundBrush"] = Brushes.Lime;
            window.Resources["GitExtensionsDataGridViewGridLineBrush"] = Brushes.Blue;
            Dispatcher.UIThread.RunJobs();
            GetColor(first.Background).Should().Be(Colors.Magenta);
            GetColor(second.Background).Should().Be(Colors.Lime);
            GetColor(first.BorderBrush).Should().Be(Colors.Blue);
            GetColor(second.BorderBrush).Should().Be(Colors.Blue);
            rows.SelectedIndex = -1;
            Dispatcher.UIThread.RunJobs();
            GetColor(first.Background).Should().Be(Colors.Lime);
            GetColor(ordinary.Background).Should().Be(GetResourceColor("GitExtensionsNativeListHeaderBackgroundBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Grid_current_header_and_row_divider_should_track_selection(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Border first = new() { Classes = { "gitextensions-list-header-cell" } };
        GitUI.Compat.WinFormsControls.DataGridViewTextBoxColumn column = new() { Classes = { "gitextensions-list-header-cell" } };
        Border second = new() { Classes = { "gitextensions-list-header-cell" } };
        ListBox rows = new() { Classes = { "gitextensions-data-grid-rows" }, Items = { "main", "origin" } };
        GitUI.Compat.WinFormsControls.DataGridView.TrackCurrentColumn(rows, first);
        Window host = Show(theme, new StackPanel { Children = { first, column, second, rows } });
        try
        {
            Color normal = GetResourceColor("GitExtensionsNativeListHeaderBackgroundBrush", theme);
            Color current = GetResourceColor("GitExtensionsDataGridViewCurrentHeaderBrush", theme);
            GetColor(first.Background).Should().Be(normal);
            rows.SelectedIndex = 0;
            GitUI.Compat.WinFormsControls.DataGridView.TrackCurrentColumn(rows, column);
            Dispatcher.UIThread.RunJobs();
            GetColor(first.Background).Should().Be(current);
            GetColor(column.Background).Should().Be(current);
            GetColor(second.Background).Should().Be(normal);
            ListBoxItem row = (ListBoxItem)rows.ContainerFromIndex(0)!;
            ContentPresenter cell = Find<ContentPresenter>(row, "PART_ContentPresenter");
            GetColor(cell.Background).Should().Be(GetResourceColor("GitExtensionsDataGridViewSelectionBackgroundBrush", theme));
            GetColor(cell.BorderBrush).Should().Be(GetResourceColor("GitExtensionsDataGridViewGridLineBrush", theme));
            cell.BorderThickness.Should().Be(new Thickness(0, 0, 0, 1));
            rows.SelectedIndex = 1;
            GetColor(first.Background).Should().Be(current);
            rows.SelectedIndex = -1;
            GetColor(first.Background).Should().Be(normal);
            GetColor(column.Background).Should().Be(normal);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Framed_edits_should_keep_their_fill_and_leave_embedded_frames_to_the_owner(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBox text = new() { IsReadOnly = true, Text = "Branch" };
        ComboBox combo = new() { IsEditable = true };
        TextBox borderless = new() { BorderThickness = default };
        Window host = Show(theme, new StackPanel { Children = { text, combo, borderless } });
        try
        {
            Border chrome = Find<Border>(text, "PART_BorderElement");
            text.Focus().Should().BeTrue();
            GetColor(chrome.Background).Should().Be(GetResourceColor("GitExtensionsReadOnlyTextInputBackgroundBrush", theme));
            GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeEditFocusBorderBrush", theme));
            GetColor(chrome.Child.Should().BeOfType<Border>().Which.Background).Should().Be(Color.Parse("#0078D4"));
            text.IsReadOnly = false;
            GetColor(chrome.Background).Should().Be(GetResourceColor("GitExtensionsTextInputBackgroundBrush", theme));

            TextBox embedded = Find<TextBox>(combo, "PART_EditableTextBox");
            embedded.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            Find<Border>(embedded, "PART_BorderElement").Child.Should().BeNull();
            GetColor(Find<Border>(combo, "Background").BorderBrush).Should().Be(
                Color.Parse(dark ? "#FFFFFF" : "#0078D4"));
            chrome.Child.Should().BeOfType<NativeSingleLineEditChrome>();
            GetColor(Find<Border>(text, "NativeFrame").BorderBrush).Should().Be(Color.Parse("#ECECEC"));
            GetColor(Find<Border>(text, "NativeUnderline").Background).Should().Be(Color.Parse("#838383"));
            borderless.Focus().Should().BeTrue();
            Find<Border>(borderless, "PART_BorderElement").Child.Should().BeNull();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_edit_should_show_selection_and_the_focused_border_in_source_system_colors(bool isPassword)
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Control edit = isPassword ? new PasswordInput() : new TextBox { Classes = { "gitextensions-native-edit" } };
            TextBox input = edit is PasswordInput password ? password.Password : (TextBox)edit;
            input.Text = "Selected text";
            Button other = new() { Content = "Other" };
            Window host = Show(theme, new StackPanel { Children = { edit, other } });
            try
            {
                input.Focus().Should().BeTrue();
                input.SelectAll();
                input.SelectedText.Should().Be("Selected text");
                GetColor(input.SelectionBrush).Should().Be(Color.Parse("#0078D7"));
                GetColor(input.SelectionForegroundBrush).Should().Be(Colors.White);

                Border chrome = Find<Border>(input, "PART_BorderElement");
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeEditFocusBorderBrush", theme));
                chrome.BorderThickness.Should().Be(new Thickness(1, 1, 1, 0));
                Border underline = chrome.Child.Should().BeOfType<Border>().Which;
                underline.IsHitTestVisible.Should().BeFalse();
                underline.Height.Should().Be(2);
                GetColor(underline.Background).Should().Be(Color.Parse("#0078D4"));

                other.Focus().Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                chrome.Child.Should().BeNull();
                input.SelectedText.Should().Be("Selected text");
            }
            finally
            {
                host.Close();
            }
        }
    }

    [AvaloniaTest]
    public async Task Native_edit_should_handle_selection_and_clipboard_actions_from_its_context_menu()
    {
        TextBox input = new() { Text = "Selected text" };
        Window host = Show(ThemeVariant.Light, input);
        IClipboard clipboard = host.Clipboard!;
        string? previousClipboardText = await clipboard.TryGetTextAsync();
        try
        {
            MenuFlyout menu = input.ContextFlyout.Should().BeOfType<NativeTextBoxContextFlyout>().Which;
            input.Focus();
            ClickMenuItem("Select all");
            input.SelectedText.Should().Be("Selected text");

            ClickMenuItem("Copy");
            (await clipboard.TryGetTextAsync()).Should().Be("Selected text");
            input.Text.Should().Be("Selected text");

            ClickMenuItem("Cut");
            input.Text.Should().BeEmpty();
            (await clipboard.TryGetTextAsync()).Should().Be("Selected text");

            ClickMenuItem("Paste");
            input.Text.Should().Be("Selected text");

            input.SelectAll();
            ClickMenuItem("Delete");
            input.Text.Should().BeEmpty();

            input.Text = "Read-only text";
            input.IsReadOnly = true;
            input.SelectAll();
            menu.ShowAt(input);
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Delete")).IsEnabled.Should().BeFalse();
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Copy")).IsEnabled.Should().BeTrue();

            void ClickMenuItem(string caption)
            {
                menu.ShowAt(input);
                MenuItem item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, caption));
                item.IsEnabled.Should().BeTrue();
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Hide();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            if (previousClipboardText is null)
            {
                await clipboard.ClearAsync();
            }
            else
            {
                await clipboard.SetTextAsync(previousClipboardText);
            }

            host.Close();
        }
    }

    [AvaloniaTest]
    public void Editable_lists_should_paint_the_list_surface_until_the_editor_takes_focus()
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            ComboBox combo = new() { IsEditable = true, Classes = { "gitextensions-native-editable-list" } };
            Button other = new();
            Window host = Show(theme, new StackPanel { Children = { other, combo } });
            try
            {
                Border chrome = Find<Border>(combo, "Background");
                Border inset = Find<Border>(combo, "EditInset");
                other.Focus().Should().BeTrue();
                inset.IsVisible.Should().BeTrue();
                GetColor(inset.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
                GetColor(chrome.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBackgroundBrush", theme));
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBorderBrush", theme));
                Find<TextBox>(combo, "PART_EditableTextBox").Focus().Should().BeTrue();
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboEditFocusBorderBrush", theme));
                other.Focus().Should().BeTrue();
                GetColor(inset.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBorderBrush", theme));
            }
            finally
            {
                host.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Editable_combo_should_keep_the_frame_and_arrow_states_separate([Values] bool dark, [Values] bool system)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox combo = new()
        {
            Classes = { system ? "gitextensions-system-combo" : "gitextensions-native-editable-list" },
            Width = 200,
            Height = system ? 21 : 23,
            IsEditable = true,
            ItemsSource = new[] { "main", "work" },
            SelectedIndex = 0,
        };
        Button other = new() { Content = "Other" };
        Window host = Show(theme, new StackPanel { Children = { other, combo } });
        try
        {
            other.Focus().Should().BeTrue();
            Border frame = Find<Border>(combo, "Background");
            Border arrow = Find<Border>(combo, "DropDownOverlay");
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            Color idle = Color.Parse(system || !dark ? "#8D8D8D" : "#9B9B9B");
            Color border = Color.Parse(system || !dark ? "#8D8D8D" : "#C8C8C8");
            Color hover = Color.Parse(system || !dark ? "#E5F1FB" : "#454545");
            Color focus = Color.Parse(system || !dark ? "#0078D4" : "#FFFFFF");
            Color open = Color.Parse(system || !dark ? "#CCE4F7" : "#666666");
            Color face = Color.Parse(system || !dark ? "#FFFFFF" : "#383838");
            Point text = combo.TranslatePoint(new Point(20, 10), host)!.Value;
            Point button = combo.TranslatePoint(new Point(combo.Bounds.Width - 8, 10), host)!.Value;

            GetColor(frame.BorderBrush).Should().Be(idle);
            GetColor(frame.Background).Should().Be(face);
            host.MouseMove(text);
            Dispatcher.UIThread.RunJobs();
            editor.IsPointerOver.Should().BeTrue();
            GetColor(frame.BorderBrush).Should().Be(border);
            GetColor(frame.Background).Should().Be(face);
            GetColor(arrow.Background).A.Should().Be(0);
            if (system)
            {
                GetColor(Find<Border>(editor, "PART_BorderElement").Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
                GetColor(Find<PathIcon>(combo, "DropDownGlyph").Foreground).Should().Be(GetResourceColor("GitExtensionsNativeComboTextBrush", theme));
            }

            host.MouseMove(button);
            Dispatcher.UIThread.RunJobs();
            arrow.IsPointerOver.Should().BeTrue();
            GetColor(arrow.Background).Should().Be(hover);
            GetColor(frame.BorderBrush).Should().Be(border);
            GetColor(frame.Background).Should().Be(face);
            other.IsFocused.Should().BeTrue();
            combo.IsDropDownOpen.Should().BeFalse();
            combo.SelectedIndex.Should().Be(0);

            host.MouseMove(default);
            Dispatcher.UIThread.RunJobs();
            GetColor(arrow.Background).A.Should().Be(0);
            GetColor(frame.BorderBrush).Should().Be(idle);
            editor.Focus().Should().BeTrue();
            GetColor(frame.BorderBrush).Should().Be(focus);
            host.MouseMove(button);
            Dispatcher.UIThread.RunJobs();
            GetColor(frame.BorderBrush).Should().Be(focus);
            GetColor(arrow.Background).Should().Be(hover);
            host.MouseMove(default);
            other.Focus().Should().BeTrue();
            combo.IsEnabled = false;
            host.MouseMove(button);
            Dispatcher.UIThread.RunJobs();
            arrow.IsVisible.Should().BeFalse();
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsControlBackgroundBrush", theme));
            GetColor(Find<PathIcon>(combo, "DropDownGlyph").Foreground).Should().Be(GetResourceColor("GitExtensionsDisabledForegroundBrush", theme));

            host.MouseMove(default);
            combo.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            host.MouseMove(button);
            host.MouseDown(button, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
            GetColor(frame.BorderBrush).Should().Be(focus);
            GetColor(arrow.Background).Should().Be(open);
            host.MouseUp(button, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
            GetColor(arrow.Background).Should().Be(open);
            combo.IsDropDownOpen = false;
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Native_progress_should_use_the_visual_style_or_dark_highlight()
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            ProgressBar progress = new() { IsIndeterminate = true };
            Window host = Show(theme, progress);
            try
            {
                Color expected = theme == ThemeVariant.Dark
                    ? GetResourceColor("GitExtensionsHighlightBackgroundBrush", theme)
                    : Color.Parse("#0F7B0F");
                GetColor(progress.Foreground).Should().Be(expected);
                GetColor(progress.Background).Should().Be(theme == ThemeVariant.Dark
                    ? GetResourceColor("GitExtensionsPanelBackgroundBrush", theme)
                    : Color.Parse("#E6E6E6"));
                progress.GetVisualDescendants().OfType<Border>().Should().Contain(
                    part => part.Background is ISolidColorBrush && GetColor(part.Background) == expected);

                progress.IsIndeterminate = false;
                progress.Value = 65;
                host.UpdateLayout();
                GetColor(progress.Foreground).Should().Be(theme == ThemeVariant.Dark
                    ? GetResourceColor("GitExtensionsWindowTextBrush", theme)
                    : Color.Parse("#0F7B0F"));
                progress.IsIndeterminate = true;
                GetColor(progress.Foreground).Should().Be(expected);
            }
            finally
            {
                host.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase("gitextensions-native-dialog-action")]
    [TestCase("gitextensions-dialog-action")]
    public void Native_dialog_button_should_use_the_native_default_and_disabled_colors(string actionClass)
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Button button = new() { Content = "Confirm", Classes = { actionClass } };
            TextBox input = new() { Text = "Pending value" };
            Window host = Show(theme, new StackPanel { Children = { input, button } });
            try
            {
                input.Focus().Should().BeTrue();
                Border chrome = Find<Border>(button, "PART_NativeButtonChrome");
                Border inner = Find<Border>(button, "PART_NativeButtonInnerBorder");
                inner.BorderBrush.Should().BeNull();
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeButtonBorderBrush", theme));
                GetColor(chrome.Background).Should().Be(GetResourceColor("GitExtensionsNativeButtonBackgroundBrush", theme));

                button.IsDefault = true;
                Dispatcher.UIThread.RunJobs();
                input.IsFocused.Should().BeTrue();
                GetColor(chrome.BorderBrush).Should().Be(Color.Parse(theme == ThemeVariant.Dark ? "#9B9B9B" : "#0078D4"));
                GetColor(inner.BorderBrush).Should().Be(theme == ThemeVariant.Dark ? Color.Parse("#A0A0A0") : Colors.Transparent);

                button.IsEnabled = false;
                Dispatcher.UIThread.RunJobs();
                GetColor(chrome.BorderBrush).Should().Be(Color.Parse(theme == ThemeVariant.Dark ? "#373737" : "#E9E9E9"));
                GetColor(inner.BorderBrush).Should().Be(theme == ThemeVariant.Dark ? Color.Parse("#A0A0A0") : Colors.Transparent);
                GetColor(button.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeButtonDisabledForegroundBrush", theme));
                GetColor(button.Foreground).Should().Be(Color.Parse(theme == ThemeVariant.Dark ? "#CCCCCC" : "#6D6D6D"));

                button.IsDefault = false;
                Dispatcher.UIThread.RunJobs();
                inner.BorderBrush.Should().BeNull();
                GetColor(chrome.BorderBrush).Should().Be(Color.Parse(theme == ThemeVariant.Dark ? "#373737" : "#E9E9E9"));
                GetColor(button.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeSecondaryButtonDisabledForegroundBrush", theme));
                GetColor(button.Foreground).Should().Be(Color.Parse(theme == ThemeVariant.Dark ? "#CCCCCC" : "#A0A0A0"));
            }
            finally
            {
                host.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Button_should_resolve_normal_hover_pressed_default_focus_and_disabled_states()
    {
        Button button = new()
        {
            Name = "btnState",
            Content = "Action",
            Width = 100,
            Height = 30,
            IsDefault = true,
        };
        Window window = Show(ThemeVariant.Light, button);
        try
        {
            GetColor(button.Background).Should().Be(GetResourceColor("GitExtensionsControlBackgroundBrush", ThemeVariant.Light));
            button.BorderThickness.Should().Be(new Thickness(2));
            button.FocusAdorner.Should().NotBeNull();

            using (AvaloniaControlStateDriver.Apply(
                       window,
                       new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover, TargetField = "btnState" }))
            {
                GetColor(button.Background).Should().Be(GetResourceColor("GitExtensionsControlPointerOverBackgroundBrush", ThemeVariant.Light));
            }

            using (AvaloniaControlStateDriver.Apply(
                       window,
                       new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed, TargetField = "btnState" }))
            {
                GetColor(button.Background).Should().Be(GetResourceColor("GitExtensionsControlPressedBackgroundBrush", ThemeVariant.Light));
            }

            button.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            GetColor(button.Foreground).Should().Be(GetResourceColor("GitExtensionsDisabledForegroundBrush", ThemeVariant.Light));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Toolbar_buttons_should_resolve_native_ToolStrip_hover_colors_in_both_themes()
    {
        foreach (ThemeVariant themeVariant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Button button = new()
            {
                Name = "btnToolbar",
                Classes = { "gitextensions-toolbar-button" },
                Content = "Commit",
            };
            SplitButton splitButton = new()
            {
                Name = "btnBranch",
                Classes = { "gitextensions-toolbar-button" },
                Content = "main",
            };
            Window window = Show(themeVariant, new StackPanel { Children = { button, splitButton } });
            try
            {
                using (AvaloniaControlStateDriver.Apply(
                           window,
                           new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover, TargetField = "btnToolbar" }))
                {
                    GetColor(button.Background).Should().Be(Colors.Transparent);
                    GetColor(button.BorderBrush).Should().Be(Colors.Transparent);
                    button.BorderThickness.Should().Be(new Thickness(1));
                    ContentPresenter presenter = Find<ContentPresenter>(button, "PART_ContentPresenter");
                    GetColor(presenter.Background).Should().Be(Colors.Transparent);
                    NativeToolStripButtonChrome chrome = Find<NativeToolStripButtonChrome>(button, "PART_NativeToolStripButtonChrome");
                    chrome.IsSelected.Should().BeTrue();
                    GetColor(chrome.SelectedBrush).Should().Be(GetResourceColor("GitExtensionsNativeToolStripButtonSelectedBrush", themeVariant));
                    GetColor(chrome.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeToolStripButtonBorderBrush", themeVariant));
                }

                using (AvaloniaControlStateDriver.Apply(
                           window,
                           new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover, TargetField = "btnBranch" }))
                {
                    GetColor(splitButton.BorderBrush).Should().Be(GetResourceColor("GitExtensionsHighlightBackgroundBrush", themeVariant));
                    splitButton.BorderThickness.Should().Be(new Thickness(1));
                }
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Pressed_state_cleanup_should_release_outside_without_invoking_the_button()
    {
        int clickCount = 0;
        Button button = new()
        {
            Name = "btnClose",
            Content = "Close",
        };
        Window window = Show(ThemeVariant.Light, button);
        try
        {
            button.Click += (_, _) => clickCount++;
            using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(
                window,
                new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed, TargetField = "btnClose" });

            clickCount.Should().Be(0);
            window.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_dialog_button_should_not_scale_its_source_bounds_when_pressed()
    {
        Button button = new()
        {
            Name = "btnNative",
            Classes = { "gitextensions-native-dialog-action" },
            Content = "Action",
            Width = 100,
            Height = 30,
        };
        Window window = Show(ThemeVariant.Light, button);
        try
        {
            Border chrome = Find<Border>(button, "PART_NativeButtonChrome");
            ContentPresenter presenter = chrome.GetVisualDescendants().OfType<ContentPresenter>().Single();
            button.HorizontalContentAlignment.Should().Be(HorizontalAlignment.Center);
            button.VerticalContentAlignment.Should().Be(VerticalAlignment.Center);
            presenter.HorizontalAlignment.Should().Be(HorizontalAlignment.Center);
            presenter.VerticalAlignment.Should().Be(VerticalAlignment.Center);
            Point normalOrigin = button.TranslatePoint(default, window)!.Value;
            using (AvaloniaControlStateDriver.Apply(
                       window,
                       new CaptureStatePlan { Id = "hover", Kind = CaptureStateKind.Hover, TargetField = "btnNative" }))
            {
                GetColor(chrome.Background).Should().Be(
                    GetResourceColor("GitExtensionsNativeButtonPointerOverBackgroundBrush", ThemeVariant.Light));
                GetColor(chrome.BorderBrush).Should().Be(
                    GetResourceColor("GitExtensionsNativeButtonPointerOverBorderBrush", ThemeVariant.Light));
            }

            button.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            GetColor(chrome.BorderBrush).Should().Be(
                GetResourceColor("GitExtensionsNativeButtonFocusBorderBrush", ThemeVariant.Light));

            using (AvaloniaControlStateDriver.Apply(
                       window,
                       new CaptureStatePlan { Id = "pressed", Kind = CaptureStateKind.Pressed, TargetField = "btnNative" }))
            {
                Dispatcher.UIThread.RunJobs();
                button.TranslatePoint(default, window).Should().Be(normalOrigin);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_dark_dialog_button_should_keep_the_neutral_border_when_focused()
    {
        Button button = new() { Classes = { "gitextensions-native-dialog-action" }, Content = "Action" };
        Window window = Show(ThemeVariant.Dark, button);
        try
        {
            Border chrome = Find<Border>(button, "PART_NativeButtonChrome");
            Color neutral = GetColor(chrome.BorderBrush);
            button.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            GetColor(chrome.BorderBrush).Should().Be(neutral);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Native_dialog_button_should_fit_an_apply_patch_caption_at_Windows_scaling(double renderScaling)
    {
        Button button = new()
        {
            Classes = { "gitextensions-native-dialog-action" },
            Content = "Apply patch",
            Width = 125,
            Height = 25,
        };
        Window window = Show(ThemeVariant.Light, button);
        try
        {
            window.SetRenderScaling(renderScaling);
            window.UpdateLayout();
            Border chrome = Find<Border>(button, "PART_NativeButtonChrome");
            AccessText caption = chrome.GetVisualDescendants().OfType<AccessText>().Single();
            caption.Measure(Size.Infinity);
            double contentHeight = chrome.Bounds.Height - chrome.Padding.Top - chrome.Padding.Bottom
                - chrome.BorderThickness.Top - chrome.BorderThickness.Bottom;
            contentHeight.Should().BeGreaterThanOrEqualTo(caption.DesiredSize.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_combo_box_should_open_on_pointer_press_without_intercepting_the_edit(bool editable)
    {
        ComboBox combo = new() { Width = 180, Height = 23, IsEditable = editable, ItemsSource = new[] { "first", "second" }, SelectedIndex = 0 };
        ThemeVariant theme = editable ? ThemeVariant.Dark : ThemeVariant.Light;
        Window window = Show(theme, combo);
        try
        {
            Point body = combo.TranslatePoint(new Point(8, 10), window)!.Value;
            if (editable)
            {
                window.MouseDown(body, Avalonia.Input.MouseButton.Left);
                window.MouseUp(body, Avalonia.Input.MouseButton.Left);
                combo.IsDropDownOpen.Should().BeFalse();
                Find<TextBox>(combo, "PART_EditableTextBox").IsFocused.Should().BeTrue();
                GetColor(Find<Border>(combo, "Background").Background).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBackgroundBrush", theme));
                GetColor(Find<Border>(combo, "EditInset").Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
            }

            Point trigger = editable ? combo.TranslatePoint(new Point(combo.Bounds.Width - 7, 10), window)!.Value : body;
            window.MouseDown(trigger, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
            window.MouseUp(trigger, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_combo_box_should_keep_the_disabled_edit_distinct_from_the_arrow(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox combo = new()
        {
            Classes = { "gitextensions-native-disabled-combo" },
            Width = 220,
            Height = 23,
            IsEditable = true,
            Text = "main",
            IsEnabled = false,
        };
        Window window = Show(theme, combo);
        try
        {
            Border frame = Find<Border>(combo, "Background");
            Border field = Find<Border>(combo, "EditInset");
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            window.MouseMove(combo.TranslatePoint(new Point(combo.Bounds.Width - 8, 10), window)!.Value);
            Dispatcher.UIThread.RunJobs();

            GetColor(frame.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledBorderBrush", theme));
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledFaceBrush", theme));
            field.IsVisible.Should().BeTrue();
            GetColor(field.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledEditBrush", theme));
            GetColor(editor.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledTextBrush", theme));
            field.Bounds.Right.Should().BeLessThanOrEqualTo(frame.Bounds.Right - 18);

            window.MouseMove(default);
            combo.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBackgroundBrush", theme));
            GetColor(field.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
            editor.Text.Should().Be("main");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_combo_box_should_select_on_entry_then_allow_caret_placement_and_drag()
    {
        const string value = "origin/long-branch";
        ComboBox combo = new() { Width = 220, IsEditable = true, ItemsSource = new[] { value }, SelectedIndex = 0 };
        Button other = new() { Content = "Other" };
        Window host = Show(ThemeVariant.Light, new StackPanel { Children = { combo, other } });
        try
        {
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            Point start = combo.TranslatePoint(new Point(13, 11), host)!.Value;
            Point end = start + new Vector(36, 0);
            other.Focus().Should().BeTrue();
            host.MouseDown(start, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().Be(value);
            host.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
            host.MouseUp(end, Avalonia.Input.MouseButton.Left);
            editor.IsFocused.Should().BeTrue();
            editor.SelectedText.Should().Be(value);
            combo.IsDropDownOpen.Should().BeFalse();

            host.MouseDown(end, Avalonia.Input.MouseButton.Left);
            host.MouseUp(end, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().BeNullOrEmpty();
            editor.CaretIndex.Should().BeInRange(1, value.Length - 1);
            host.MouseDown(start, Avalonia.Input.MouseButton.Left);
            host.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
            host.MouseUp(end, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().NotBeNullOrEmpty().And.NotBe(value);

            other.Focus().Should().BeTrue();
            host.MouseDown(start, Avalonia.Input.MouseButton.Left);
            host.MouseUp(start, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().Be(value);
            combo.Text.Should().Be(value);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Editable_combo_should_resolve_the_first_edit_click_on_release([Values] bool system, [Values] bool beyond)
    {
        const string value = "main";
        ComboBox combo = new() { Width = 220, IsEditable = true, ItemsSource = new[] { value, "work" }, SelectedIndex = 0 };
        if (system)
        {
            combo.Classes.Add("gitextensions-system-combo");
        }

        Button other = new() { Content = "Other" };
        Window host = Show(ThemeVariant.Light, new StackPanel { Children = { other, combo } });
        try
        {
            other.Focus().Should().BeTrue();
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            Point edit = editor.TranslatePoint(new Point(beyond ? 166 : 12, editor.Bounds.Height / 2), host)!.Value;
            host.MouseDown(edit, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().Be(value);
            host.MouseUp(edit, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            editor.IsFocused.Should().BeTrue();
            combo.IsDropDownOpen.Should().BeFalse();
            if (system)
            {
                editor.SelectedText.Should().BeNullOrEmpty();
                if (beyond)
                {
                    editor.CaretIndex.Should().Be(value.Length);
                }
                else
                {
                    editor.CaretIndex.Should().BeInRange(1, value.Length - 1);
                }
            }
            else
            {
                editor.SelectedText.Should().Be(value);
            }

            Point arrow = combo.TranslatePoint(new Point(combo.Bounds.Width - 8, combo.Bounds.Height / 2), host)!.Value;
            host.MouseDown(arrow, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
            if (system)
            {
                editor.SelectedText.Should().Be(value);
            }

            host.MouseUp(arrow, Avalonia.Input.MouseButton.Left);
            combo.IsDropDownOpen.Should().BeTrue();
            combo.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            editor.SelectedText.Should().Be(value);
            combo.Text.Should().Be(value);
            combo.SelectedIndex.Should().Be(0);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Editable_system_combo_should_ignore_lost_capture_and_disabled_clicks()
    {
        const string value = "main";
        ComboBox combo = new() { Width = 220, IsEditable = true, Text = value, Classes = { "gitextensions-system-combo" } };
        Button other = new() { Content = "Other" };
        Window host = Show(ThemeVariant.Dark, new StackPanel { Children = { other, combo } });
        try
        {
            Avalonia.Input.IPointer? pointer = null;
            host.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
            other.Focus().Should().BeTrue();
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            Point point = editor.TranslatePoint(new Point(12, editor.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, Avalonia.Input.MouseButton.Left);
            Avalonia.Input.IPointer captured = pointer ?? throw new AssertionException("The first press did not reach the window.");
            captured.Captured.Should().BeSameAs(combo);
            captured.Capture(other);
            host.MouseUp(point, Avalonia.Input.MouseButton.Left);
            editor.SelectedText.Should().Be(value);
            other.Focus().Should().BeTrue();
            combo.IsEnabled = false;
            host.MouseDown(point, Avalonia.Input.MouseButton.Left);
            host.MouseUp(point, Avalonia.Input.MouseButton.Left);
            editor.IsFocused.Should().BeFalse();
            combo.IsDropDownOpen.Should().BeFalse();
            combo.Text.Should().Be(value);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Native_combo_box_should_keep_the_edit_selection_when_populating_the_open_list()
    {
        const string value = "(default: remote HEAD)";
        ComboBox combo = new() { Width = 220, IsEditable = true, ItemsSource = new[] { value }, SelectedIndex = 0 };
        Window host = Show(ThemeVariant.Light, combo);
        try
        {
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            editor.SelectedText.Should().Be(value);

            combo.ItemsSource = new[] { value, "main", "release" };
            combo.Text = value;
            Dispatcher.UIThread.RunJobs();
            combo.IsDropDownOpen.Should().BeTrue();
            editor.SelectedText.Should().Be(value);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Combo_box_rows_should_fit_the_full_line_for_selected_and_unselected_items()
    {
        ComboBox combo = new() { Width = 220, FontSize = 22, ItemsSource = new[] { "repository", "packaging" }, SelectedIndex = 0 };
        Window window = Show(ThemeVariant.Light, combo);
        try
        {
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            for (int index = 0; index < 2; index++)
            {
                ComboBoxItem item = (ComboBoxItem)combo.ContainerFromIndex(index)!;
                TextBlock caption = item.GetVisualDescendants().OfType<TextBlock>().Single();
                caption.TextLayout.Height.Should().BeGreaterThan(15);
                caption.Bounds.Height.Should().BeGreaterThanOrEqualTo(caption.TextLayout.Height);
                item.Bounds.Height.Should().BeGreaterThanOrEqualTo(caption.Bounds.Height);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Native_combo_box_should_use_desktop_arrow_and_popup_selection_chrome(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox comboBox = new()
        {
            Width = 200,
            Height = 23,
            ItemsSource = new[] { "first", "second" },
            SelectedIndex = 0,
        };
        Window window = Show(theme, comboBox);
        try
        {
            Border overlay = Find<Border>(comboBox, "DropDownOverlay");
            PathIcon glyph = Find<PathIcon>(comboBox, "DropDownGlyph");
            overlay.Width.Should().Be(17);
            glyph.Width.Should().Be(7);
            glyph.Height.Should().Be(4);

            comboBox.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            ComboBoxItem selected = comboBox.ContainerFromIndex(0) as ComboBoxItem
                ?? throw new AssertionException("The selected ComboBox row was not materialized.");
            ContentPresenter selectedPresenter = selected.GetVisualDescendants().OfType<ContentPresenter>().Single();
            Popup popup = Find<Popup>(comboBox, "PART_Popup");
            Border popupBorder = popup.Child as Border
                ?? throw new AssertionException("The ComboBox popup border was not materialized.");
            popupBorder.Name.Should().Be("PopupBorder");
            GetColor(popupBorder.Background).Should().Be(
                GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
            GetColor(popupBorder.BorderBrush).Should().Be(
                GetResourceColor("GitExtensionsNativeListBoxSelectionBackgroundBrush", theme));
            GetColor(popupBorder.BorderBrush).Should().Be(Color.Parse("#0078D7"));
            GetColor(selected.Background).Should().Be(
                GetResourceColor("GitExtensionsNativeListBoxSelectionBackgroundBrush", theme));
            GetColor(selected.Foreground).Should().Be(
                GetResourceColor("GitExtensionsNativeListBoxSelectionForegroundBrush", theme));
            GetColor(selectedPresenter.Background).Should().Be(
                GetResourceColor("GitExtensionsNativeListBoxSelectionBackgroundBrush", theme));
            GetColor(selectedPresenter.Foreground).Should().Be(
                GetResourceColor("GitExtensionsNativeListBoxSelectionForegroundBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_combo_box_should_paint_the_list_button_or_edit_and_arrow([Values] bool dark, [Values] bool editable)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox combo = new() { Width = 200, IsEditable = editable, ItemsSource = new[] { "first", "second" }, SelectedIndex = 0 };
        Button other = new() { Content = "Other" };
        Window host = Show(theme, new StackPanel { Children = { combo, other } });
        try
        {
            other.Focus().Should().BeTrue();
            Border frame = Find<Border>(combo, "Background");
            Border arrow = Find<Border>(combo, "DropDownOverlay");
            Color outer = Color.Parse(editable ? dark ? "#383838" : "#FFFFFF" : dark ? "#333333" : "#FDFDFD");
            Color hover = Color.Parse(dark ? "#454545" : "#E5F1FB");
            Color open = Color.Parse(dark ? "#666666" : "#CCE4F7");
            GetColor(frame.Background).Should().Be(outer);
            GetColor(frame.BorderBrush).Should().Be(Color.Parse(dark ? "#9B9B9B" : editable ? "#8D8D8D" : "#D2D2D2"));

            Move(20);
            GetColor(frame.Background).Should().Be(editable ? outer : hover);
            GetColor(frame.BorderBrush).Should().Be(editable ? Color.Parse(dark ? "#C8C8C8" : "#8D8D8D") : Color.Parse(dark ? "#9B9B9B" : "#0078D4"));
            if (editable)
            {
                GetColor(arrow.Background).A.Should().Be(0);
                Find<TextBox>(combo, "PART_EditableTextBox").Focus().Should().BeTrue();
                Move(combo.Bounds.Width - 6);
                arrow.IsPointerOver.Should().BeTrue();
                GetColor(arrow.Background).Should().Be(hover);
                GetColor(frame.BorderBrush).Should().Be(Color.Parse(dark ? "#FFFFFF" : "#0078D4"));
            }

            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            GetColor(frame.Background).Should().Be(editable ? outer : open);
            GetColor(editable ? arrow.Background : frame.Background).Should().Be(open);
            GetColor(frame.BorderBrush).Should().Be(editable ? Color.Parse(dark ? "#FFFFFF" : "#0078D4") : Color.Parse(dark ? "#9B9B9B" : "#005FB7"));
            combo.IsDropDownOpen = false;
        }
        finally
        {
            host.Close();
        }

        void Move(double x)
        {
            host.MouseMove(combo.TranslatePoint(new Point(x, combo.Bounds.Height / 2), host)!.Value);
            Dispatcher.UIThread.RunJobs();
            combo.IsPointerOver.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    public void Native_combo_box_should_move_the_popup_highlight_without_committing_the_hovered_row([Values] bool dark, [Values] bool editable)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ComboBox combo = new()
        {
            Width = 200,
            IsEditable = editable,
            ItemsSource = new[] { "first", "second", "third" },
            SelectedIndex = 0,
        };
        Window window = Show(theme, combo);
        try
        {
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            CheckHighlight(0);
            foreach (int index in new[] { 1, 2, 0, 2 })
            {
                ComboBoxItem row = (ComboBoxItem)combo.ContainerFromIndex(index)!;
                TopLevel root = TopLevel.GetTopLevel(row)!;
                root.MouseMove(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), root)!.Value);
                Dispatcher.UIThread.RunJobs();
                row.IsPointerOver.Should().BeTrue();
                CheckHighlight(index);
            }

            combo.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(new Point(8, 8));
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            CheckHighlight(0);
        }
        finally
        {
            window.Close();
        }

        void CheckHighlight(int highlighted)
        {
            combo.SelectedIndex.Should().Be(0);
            for (int index = 0; index < combo.ItemCount; index++)
            {
                ComboBoxItem row = (ComboBoxItem)combo.ContainerFromIndex(index)!;
                ContentPresenter presenter = Find<ContentPresenter>(row, "PART_ContentPresenter");
                Color fill = GetResourceColor(index == highlighted ? "GitExtensionsNativeListBoxSelectionBackgroundBrush" : "GitExtensionsWindowBackgroundBrush", theme);
                Color text = GetResourceColor(index == highlighted ? "GitExtensionsNativeListBoxSelectionForegroundBrush" : "GitExtensionsWindowTextBrush", theme);
                GetColor(row.Background).Should().Be(fill, "row {0} is selected={1} and hovered={2} when highlighting {3}", index, row.IsSelected, row.IsPointerOver, highlighted);
                GetColor(row.Foreground).Should().Be(text);
                GetColor(presenter.Background).Should().Be(fill);
                GetColor(presenter.Foreground).Should().Be(text);
            }
        }
    }

    [AvaloniaTest]
    public void Native_data_grid_should_use_its_source_empty_background()
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            ListBox grid = new() { Classes = { "gitextensions-data-grid-rows" } };
            Window window = Show(theme, grid);
            try
            {
                Border border = Find<Border>(grid, "border");
                GetColor(border.Background).Should().Be(GetResourceColor("GitExtensionsKnownColorControlDarkBrush", theme));
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Focus_underline_should_clear_for_spinners_and_read_only_multiline_viewers(bool dark)
    {
        NumericUpDown spinner = new() { Value = 42 };
        TextBox text = new() { AcceptsReturn = true, Text = "Two lines\nwith text" };
        Window window = Show(dark ? ThemeVariant.Dark : ThemeVariant.Light, new StackPanel { Children = { spinner, text } });
        try
        {
            TextBox edit = Find<TextBox>(spinner, "PART_TextBox");
            edit.Focus();
            edit.IsFocused.Should().BeTrue();
            Find<Border>(edit, "PART_BorderElement").Child.Should().BeNull();

            text.Focus();
            text.IsFocused.Should().BeTrue();
            Border frame = Find<Border>(text, "PART_BorderElement");
            CheckEditableFrame();
            text.IsReadOnly = true;
            frame.Child.Should().BeNull();
            text.IsReadOnly = false;
            CheckEditableFrame();

            void CheckEditableFrame()
            {
                frame.Child.Should().BeOfType<NativeSingleLineEditChrome>();
                Border underline = Find<Border>(text, "NativeUnderline");
                underline.Height.Should().Be(2);
                GetColor(underline.Background).Should().Be(GetResourceColor("GitExtensionsNativeSearchFocusedUnderlineBrush", text.ActualThemeVariant));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, 1.0)]
    [TestCase(false, 1.25)]
    [TestCase(true, 1.5)]
    public void Native_numeric_arrows_should_keep_equal_device_rows_and_the_source_state_colors(bool dark, double scale)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        NumericUpDown number = new() { Minimum = 0, Maximum = 2, Value = 0, Width = 120 };
        Window window = Show(theme, new StackPanel { Children = { number } });
        try
        {
            window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            NativeNumericSpinnerFrame frame = number.GetVisualDescendants().OfType<NativeNumericSpinnerFrame>().Single();
            int height = WinFormsGraphicsTextMeasurer.GetFontHeight(number, scale) + 7;
            (frame.Bounds.Height * scale).Should().BeApproximately(height, 0.01);
            frame.BorderThickness.Should().Be(new Thickness(1 / scale));
            GetColor(frame.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeSpinnerEditBorderBrush", theme));
            RepeatButton up = Find<RepeatButton>(number, "PART_IncreaseButton");
            RepeatButton down = Find<RepeatButton>(number, "PART_DecreaseButton");
            TextBox edit = Find<TextBox>(number, "PART_TextBox");
            (edit.Bounds.Height * scale).Should().BeApproximately(height - 4, 0.01);
            (edit.Bounds.Width * scale).Should().BeApproximately((104 * scale) - 4, 0.01);
            up.Bounds.Size.Should().Be(down.Bounds.Size);
            up.Bounds.Width.Should().BeApproximately(16, 0.01);
            (up.Bounds.Height * scale).Should().BeApproximately((height - 2) / 2, 0.01);
            down.IsEnabled.Should().BeFalse();
            Verify(down, "");

            Point lower = Center(down);
            window.MouseMove(lower);
            Dispatcher.UIThread.RunJobs();
            Verify(down, "Hover");
            number.Value.Should().Be(0);
            Point upper = Center(up);
            window.MouseMove(upper);
            Dispatcher.UIThread.RunJobs();
            Verify(up, "Hover");
            Verify(down, "");
            window.MouseDown(upper, Avalonia.Input.MouseButton.Left);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Verify(up, "Pressed");
                number.Value.Should().Be(1);
            }
            finally
            {
                window.MouseUp(upper, Avalonia.Input.MouseButton.Left);
            }

            number.Value = number.Maximum;
            window.MouseMove(lower);
            Dispatcher.UIThread.RunJobs();
            up.IsEnabled.Should().BeFalse();
            Verify(up, "");
            number.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Verify(up, "Disabled");
            Verify(down, "Disabled");

            Point Center(Control button)
                => button.TranslatePoint(button.Bounds.Center - button.Bounds.Position, window)!.Value;

            void Verify(RepeatButton button, string state)
            {
                Border chrome = Find<Border>(button, "PART_SpinnerChrome");
                GetColor(chrome.Background).Should().Be(GetResourceColor($"GitExtensionsNativeSpinner{state}BackgroundBrush", theme));
                GetColor(chrome.BorderBrush).Should().Be(GetResourceColor($"GitExtensionsNativeSpinner{state}BorderBrush", theme));
                GetColor(((PathIcon)button.Content!).Foreground).Should().Be(GetResourceColor($"GitExtensionsNativeSpinner{state}ArrowBrush", theme));
                Border separator = Find<Border>(button, "PART_SpinnerSeparator");
                separator.Height.Should().Be(!dark && button == up ? 1 / scale : 0);
                if (separator.Height > 0 && state is "" or "Hover")
                {
                    GetColor(separator.Background).Should().Be(GetResourceColor($"GitExtensionsNativeSpinner{state}SeparatorBrush", theme));
                }
                else if (state is "Pressed" or "Disabled")
                {
                    separator.Background.Should().BeNull();
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_numeric_focus_should_keep_a_caret_and_allow_explicit_selection()
    {
        NumericUpDown number = new() { Value = 80, Width = 120 };
        Button other = new() { Content = "Next" };
        Window window = Show(ThemeVariant.Light, new StackPanel { Children = { number, other } });
        try
        {
            TextBox edit = Find<TextBox>(number, "PART_TextBox");
            other.Focus();
            edit.CaretIndex = 2;
            edit.Focus(Avalonia.Input.NavigationMethod.Tab).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            edit.SelectionStart.Should().Be(2);
            edit.SelectionEnd.Should().Be(2);

            other.Focus();
            RepeatButton up = Find<RepeatButton>(number, "PART_IncreaseButton");
            Point point = up.TranslatePoint(up.Bounds.Center - up.Bounds.Position, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            number.Value.Should().Be(81);
            edit.SelectionStart.Should().Be(0);
            edit.SelectionEnd.Should().Be(0);

            // Go to Line explicitly selects the value after moving focus to the control.
            other.Focus();
            number.Focus();
            edit.SelectAll();
            Dispatcher.UIThread.RunJobs();
            edit.SelectedText.Should().Be("81");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Native_numeric_edit_should_ignore_invalid_keys_and_accept_culture_specific_numbers()
    {
        NumericUpDown spinner = new() { Value = 123, NumberFormat = CultureInfo.GetCultureInfo("de-DE").NumberFormat };
        Window window = Show(ThemeVariant.Light, spinner);
        try
        {
            TextBox edit = Find<TextBox>(spinner, "PART_TextBox");
            edit.Focus();
            edit.SelectAll();
            window.KeyTextInput("x");
            edit.Text.Should().Be("123");
            edit.SelectedText.Should().Be("123");

            window.KeyTextInput("-12,5");
            edit.Text.Should().Be("-12,5");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Compact_lists_should_have_native_edges_and_reversed_checks_should_keep_caption_spacing()
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            ListBox list = new() { Classes = { "gitextensions-compact-list", "gitextensions-settings-list-frame" } };
            CheckBox check = new() { FlowDirection = Avalonia.Media.FlowDirection.RightToLeft, Content = "Enable regex" };
            Window window = Show(theme, new StackPanel { Children = { list, check } });
            try
            {
                GetColor(Find<Border>(list, "border").BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeEditBorderBrush", theme));
                Find<ContentPresenter>(check, "PART_ToggleCaption").Margin.Left.Should().Be(4.5);
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Native_list_should_keep_focus_on_the_selected_row_without_a_container_frame()
    {
        ListBox list = new()
        {
            Classes = { "gitextensions-native-list-items" },
            ItemsSource = new[] { "selected" },
            SelectedIndex = 0,
        };
        Window window = Show(ThemeVariant.Light, list);
        try
        {
            ListBoxItem item = list.ContainerFromIndex(0) as ListBoxItem
                ?? throw new AssertionException("The selected native-list row was not materialized.");
            list.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            ContentPresenter presenter = item.GetVisualDescendants().OfType<ContentPresenter>().Single();

            list.FocusAdorner.Should().BeNull();
            item.FocusAdorner.Should().BeNull();
            presenter.BorderThickness.Should().Be(new Thickness(1));
            GetColor(presenter.BorderBrush).Should().Be(
                GetResourceColor("GitExtensionsHighlightBackgroundBrush", ThemeVariant.Light));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void ToolStripTextBox_should_keep_its_specified_width_when_the_menu_scale_changes()
    {
        NativeToolStripTextBox editor = new() { Width = 230 };
        Window window = new() { Content = editor, Width = 315, Height = 30 };
        try
        {
            window.Show();
            foreach (double scale in new[] { 1.25, 1.5, 1.0 })
            {
                window.SetRenderScaling(scale);
                window.UpdateLayout();
                (editor.Bounds.Width * scale).Should().BeApproximately(230, 0.01);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Tooltip_should_keep_its_native_horizontal_insets_when_the_popup_scale_changes()
    {
        NativeToolTipFrame frame = new();
        Window window = new() { Content = frame, Width = 200, Height = 48 };
        try
        {
            window.Show();
            foreach (double scale in new[] { 1.25, 1.5, 1.0 })
            {
                window.SetRenderScaling(scale);
                window.UpdateLayout();
                frame.BorderThickness.Should().Be(new Thickness(1 / scale));
                (frame.Padding.Left * scale).Should().BeApproximately(5, 0.001);
                (frame.Padding.Right * scale).Should().BeApproximately(5, 0.001);
                frame.Padding.Top.Should().Be(1);
                frame.Padding.Bottom.Should().Be(1);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Scrollbars_splitters_and_tooltips_should_use_desktop_chrome_metrics(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        ScrollBar vertical = new() { Orientation = Avalonia.Layout.Orientation.Vertical };
        ScrollBar horizontal = new() { Orientation = Avalonia.Layout.Orientation.Horizontal };
        GridSplitter splitter = new();
        Button target = new() { Content = "Hover" };
        Button toolbar = new() { Classes = { "gitextensions-toolbar-button" } };
        IconSplitButton split = new() { Classes = { "gitextensions-toolbar-button", "gitextensions-icon-only" } };
        ToolTip toolTip = new() { Content = "Line one\nLine two" };
        Window window = Show(
            theme,
            new StackPanel { Children = { vertical, horizontal, splitter, target, toolbar, split } });
        try
        {
            vertical.Width.Should().Be(17);
            horizontal.Height.Should().Be(17);
            vertical.AllowAutoHide.Should().BeFalse();
            horizontal.AllowAutoHide.Should().BeFalse();
            GetColor(splitter.Background).Should().Be(Colors.Transparent);
            target.GetValue(ToolTip.ShowDelayProperty).Should().Be(500);
            target.GetValue(ToolTip.BetweenShowDelayProperty).Should().Be(100);
            target.GetValue(ToolTip.PlacementProperty).Should().Be(PlacementMode.Pointer);
            ToolTip.GetShowDelay(toolbar).Should().Be(NativeMouseHover.Delay);
            ToolTip.GetShowDelay(split).Should().Be(NativeMouseHover.Delay);
            ToolTip.SetShowDelay(split, 60);
            split.Classes.Remove("gitextensions-toolbar-button");
            split.Classes.Add("gitextensions-toolbar-button");
            ToolTip.GetShowDelay(split).Should().Be(60);
            ToolTip.SetTip(target, toolTip);
            ToolTip.SetIsOpen(target, true);
            Dispatcher.UIThread.RunJobs();
            toolTip.IsAttachedToVisualTree().Should().BeTrue();
            toolTip.MaxWidth.Should().Be(500);
            NativeToolTipFrame frame = toolTip.GetVisualDescendants().OfType<NativeToolTipFrame>().Single();
            frame.Padding.Should().Be(new Thickness(5, 1));
            frame.BorderThickness.Should().Be(new Thickness(1));
            frame.Background.Should().BeSameAs(toolTip.Background);
            frame.BorderBrush.Should().BeSameAs(toolTip.BorderBrush);
            toolTip.CornerRadius.Should().Be(new CornerRadius(4));
            GetColor(toolTip.Background).Should().Be(GetResourceColor("GitExtensionsNativeToolTipBackgroundBrush", theme)).And.Be(Color.Parse("#F9F9F9"));
            GetColor(toolTip.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeToolTipForegroundBrush", theme)).And.Be(Color.Parse("#575757"));
            GetColor(toolTip.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeToolTipBorderBrush", theme)).And.Be(Color.Parse("#E5E5E5"));
            GetResourceColor("GitExtensionsKnownColorInfoBrush", theme).Should().Be(Color.Parse(dark ? "#50503C" : "#FFFFE1"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Grid_checks_should_keep_native_colors_inside_the_themed_frame(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        CheckBox check = new() { Classes = { "gitextensions-grid-check" } };
        NativeDataGridViewFrame frame = new() { Child = check };
        Window window = Show(theme, new Border { Padding = new Thickness(2.3, 4.7, 0, 0), Child = frame });
        try
        {
            frame.BorderThickness.Should().Be(new Thickness(1));
            GetColor(frame.BorderBrush).Should().Be(GetResourceColor("GitExtensionsDataGridViewFrameBrush", theme));
            GetColor(frame.BorderBrush).Should().Be(dark ? Colors.White : Colors.Black);
            foreach (double scale in new[] { 1.25, 1.5, 1.0 })
            {
                window.SetRenderScaling(scale);
                window.UpdateLayout();
                frame.BorderThickness.Should().Be(new Thickness(1 / scale));
                double width = frame.Bounds.Width * scale;
                double height = frame.Bounds.Height * scale;
                width.Should().BeApproximately(Math.Round(width), 0.001);
                height.Should().BeApproximately(Math.Round(height), 0.001);
                GetColor(frame.BorderBrush).Should().Be(dark ? Colors.White : Colors.Black);
            }

            Find<Border>(check, "PART_Indicator").CornerRadius.Should().Be(new CornerRadius(0));
            GetColor(check.Background).Should().Be(Colors.White);
            check.IsChecked = true;
            GetColor(check.Background).Should().Be(GetResourceColor("GitExtensionsGridCheckSelectedBrush", theme));
            check.IsChecked = null;
            GetColor(check.Background).Should().Be(GetResourceColor("GitExtensionsGridCheckSelectedBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("Valid", "Soft")]
    [TestCase("Invalid", "Hard")]
    [TestCase("Warning", "Mixed")]
    public void Checklist_status_should_follow_the_original_palette_across_theme_changes(string status, string palette)
    {
        Button button = new() { Classes = { "checklist-status", "gitextensions-setting-" + status.ToLowerInvariant() } };
        Window window = Show(ThemeVariant.Light, button);
        try
        {
            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light })
            {
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                GetColor(button.Background).Should().Be(GetResourceColor($"GitExtensionsReset{palette}BackgroundBrush", theme));
                GetColor(button.Foreground).Should().Be(GetResourceColor($"GitExtensionsReset{palette}ForegroundBrush", theme));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Settings_input_templates_should_use_native_disabled_colors(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBox text = new() { Text = "ssh.exe", IsEnabled = false };
        Button browse = new() { Content = "Browse", IsEnabled = false };
        ContentControl page = new()
        {
            Classes = { "gitextensions-settings-scope" },
            Content = new StackPanel { Children = { text, browse } },
        };
        Window window = Show(theme, page);
        try
        {
            Border textBorder = Find<Border>(text, "PART_BorderElement");
            ContentPresenter buttonFace = Find<ContentPresenter>(browse, "PART_ContentPresenter");
            GetColor(textBorder.Background).Should().Be(GetResourceColor("GitExtensionsNativeDisabledEditBackgroundBrush", theme));
            GetColor(textBorder.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeDisabledEditBorderBrush", theme));
            GetColor(buttonFace.Background).Should().Be(GetResourceColor("GitExtensionsNativeButtonDisabledBackgroundBrush", theme));
            GetColor(buttonFace.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeButtonDisabledBorderBrush", theme));
            GetColor(buttonFace.Foreground).Should().Be(GetResourceColor("GitExtensionsNativeButtonDisabledForegroundBrush", theme));

            text.IsEnabled = true;
            browse.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            GetColor(textBorder.Background).Should().Be(GetResourceColor("GitExtensionsTextInputBackgroundBrush", theme));
            GetColor(buttonFace.Background).Should().NotBe(GetResourceColor("GitExtensionsNativeButtonDisabledBackgroundBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, "#F0F0F0")]
    [TestCase(true, "#2E2E2E")]
    public void Disabled_native_edits_should_keep_the_edit_frame_and_restore_the_live_colors(bool dark, string fill)
    {
        TextBox edit = new() { Classes = { "gitextensions-native-disabled-edit" }, Text = "main" };
        Window host = Show(dark ? ThemeVariant.Dark : ThemeVariant.Light, edit);
        try
        {
            Border border = Find<Border>(edit, "PART_BorderElement");
            Color background = GetColor(border.Background);
            Color edge = GetColor(border.BorderBrush);
            edit.IsEnabled = false;
            GetColor(border.Background).Should().Be(Color.Parse(fill));
            GetColor(border.BorderBrush).Should().Be(Color.Parse("#ECECEC"));
            edit.IsEnabled = true;
            GetColor(border.Background).Should().Be(background);
            GetColor(border.BorderBrush).Should().Be(edge);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Plain_edit_templates_should_keep_their_client_fill_and_native_rim_when_hovered(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBox number = new();
        _ = SettingControlBindingsProvider.CreateControlBinding(new NumberSetting<int>("Count", 20), number);
        number.Text = "20";
        TextBox multiline = new() { Text = "Prompt", AcceptsReturn = true, Height = 65, Classes = { "plugin-setting-text" } };
        TextBox readOnly = new() { Text = "Read only", IsReadOnly = true };
        TextBox controlFill = new() { Text = "Path", Background = new SolidColorBrush(GetResourceColor("GitExtensionsControlBackgroundBrush", theme)) };
        Button other = new() { Content = "Other" };
        ContentControl page = new()
        {
            Classes = { "gitextensions-settings-scope" },
            Content = new StackPanel { Children = { number, multiline, readOnly, controlFill, other } },
        };
        Window window = Show(theme, page);
        try
        {
            other.Focus().Should().BeTrue();
            foreach ((TextBox edit, string fillKey) in new[]
            {
                (number, "GitExtensionsWindowBackgroundBrush"),
                (multiline, "GitExtensionsTextInputBackgroundBrush"),
                (readOnly, "GitExtensionsReadOnlyTextInputBackgroundBrush"),
                (controlFill, "GitExtensionsControlBackgroundBrush"),
            })
            {
                Border border = Find<Border>(edit, "PART_BorderElement");
                Color fill = GetResourceColor(fillKey, theme);
                GetColor(border.Background).Should().Be(fill, edit.Text);
                Point point = edit.TranslatePoint(new Rect(edit.Bounds.Size).Center, window)!.Value;
                window.MouseMove(point);
                Dispatcher.UIThread.RunJobs();
                edit.IsPointerOver.Should().BeTrue();
                GetColor(border.Background).Should().Be(fill);
                if (!edit.IsReadOnly)
                {
                    border.Child.Should().BeOfType<NativeSingleLineEditChrome>();
                    GetColor(Find<Border>(edit, "NativeFrame").BorderBrush).Should().Be(Color.Parse("#ECECEC"));
                    GetColor(Find<Border>(edit, "NativeInnerRim").BorderBrush).Should().Be(Color.Parse("#FAFAFA"));
                }

                window.MouseMove(other.TranslatePoint(new Rect(other.Bounds.Size).Center, window)!.Value);
                Dispatcher.UIThread.RunJobs();
                GetColor(border.Background).Should().Be(fill);
            }

            number.Text = "invalid";
            window.MouseMove(number.TranslatePoint(new Rect(number.Bounds.Size).Center, window)!.Value);
            Dispatcher.UIThread.RunJobs();
            GetColor(Find<Border>(number, "PART_BorderElement").Background).Should().Be(GetResourceColor("GitExtensionsInvalidSettingBackgroundBrush", theme));
            number.Text = "20";
            number.IsEnabled = false;
            multiline.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            GetColor(Find<Border>(number, "PART_BorderElement").Background).Should().Be(GetResourceColor("GitExtensionsNativeDisabledNumberEditBackgroundBrush", theme));
            foreach (TextBox disabled in new[] { number, multiline })
            {
                GetColor(disabled.Foreground).Should().Be(Color.Parse("#6D6D6D"));
                GetColor(Find<TextPresenter>(disabled, "PART_TextPresenter").Foreground).Should().Be(Color.Parse("#6D6D6D"));
            }

            GetColor(Find<Border>(number, "NativeFrame").BorderBrush).Should().Be(Color.Parse("#ECECEC"));
            GetColor(Find<Border>(number, "NativeInnerRim").BorderBrush).Should().Be(Color.Parse("#FEFEFE"));
            GetColor(Find<Border>(number, "NativeUnderline").Background).Should().Be(Color.Parse("#838383"));
            GetColor(Find<Border>(multiline, "NativeFrame").BorderBrush).Should().Be(Color.Parse("#ECECEC"));
            GetColor(Find<Border>(multiline, "NativeInnerRim").BorderBrush).Should().Be(Color.Parse("#FBFBFB"));
            GetColor(Find<Border>(multiline, "NativeUnderline").Background).Should().Be(Color.Parse("#EDEDED"));
            number.IsEnabled = true;
            multiline.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            GetColor(Find<Border>(number, "PART_BorderElement").Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Read_only_settings_scope_should_keep_disabled_edit_and_combo_surfaces_distinct(bool dark)
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        TextBox text = new() { Text = "User" };
        TextBox number = new();
        _ = SettingControlBindingsProvider.CreateControlBinding(new NumberSetting<int>("Count", 20), number);
        number.Text = "20";
        ComboBox combo = new() { IsEditable = true, Width = 241, Text = "editor" };
        ContentControl page = new()
        {
            Classes = { "gitextensions-settings-scope" },
            Content = new StackPanel { Children = { text, number, combo } },
            IsEnabled = false,
        };
        Window window = Show(theme, page);
        try
        {
            Border textBorder = Find<Border>(text, "PART_BorderElement");
            Border numberBorder = Find<Border>(number, "PART_BorderElement");
            Border frame = Find<Border>(combo, "Background");
            Border field = Find<Border>(combo, "EditInset");
            TextBox editor = Find<TextBox>(combo, "PART_EditableTextBox");
            Border editorBorder = Find<Border>(editor, "PART_BorderElement");
            GetColor(textBorder.Background).Should().Be(GetResourceColor("GitExtensionsNativeDisabledEditBackgroundBrush", theme));
            GetColor(numberBorder.Background).Should().Be(GetResourceColor("GitExtensionsNativeDisabledNumberEditBackgroundBrush", theme));
            GetColor(numberBorder.BorderBrush).Should().Be(GetColor(textBorder.BorderBrush));
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledFaceBrush", theme));
            GetColor(frame.BorderBrush).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledBorderBrush", theme));
            field.IsVisible.Should().BeTrue();
            GetColor(field.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboDisabledEditBrush", theme));
            GetColor(editorBorder.Background).A.Should().Be(0, "the editor must leave the disabled inset visible");

            page.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            GetColor(textBorder.Background).Should().Be(GetResourceColor("GitExtensionsTextInputBackgroundBrush", theme));
            GetColor(frame.Background).Should().Be(GetResourceColor("GitExtensionsNativeComboEditBackgroundBrush", theme));
            GetColor(field.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));
            editor.Text.Should().Be("editor");
            GetColor(numberBorder.Background).Should().Be(GetResourceColor("GitExtensionsWindowBackgroundBrush", theme));

            number.Text = "invalid";
            Dispatcher.UIThread.RunJobs();
            GetColor(numberBorder.Background).Should().Be(GetResourceColor("GitExtensionsInvalidSettingBackgroundBrush", theme));
            page.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            GetColor(numberBorder.Background).Should().Be(GetColor(textBorder.Background));

            number.Text = "";
            Dispatcher.UIThread.RunJobs();
            GetColor(numberBorder.Background).Should().Be(GetResourceColor("GitExtensionsNativeDisabledNumberEditBackgroundBrush", theme));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Capture_reader_should_emit_framework_neutral_resolved_color_roles()
    {
        Window window = Show(ThemeVariant.Light, new TextBlock { Text = "capture" });
        try
        {
            CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
                .ReadPrimary(window, new PixelSize(300, 200));
            IReadOnlyDictionary<string, string> roles = surface.Root.Colors.Additional
                .Where(pair => pair.Key.StartsWith("semantic.", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

            roles.Should().HaveCount(20);
            roles.Keys.Should().Contain(
                "semantic.app.panel.background",
                "semantic.app.revision.alternating.background",
                "semantic.app.revision.authored.background",
                "semantic.app.selection.background",
                "semantic.system.control.background",
                "semantic.system.highlight.background",
                "semantic.system.inactiveSelection.background",
                "semantic.system.tooltip.background",
                "semantic.app.reset.hard.background");
            roles.Values.Should().OnlyContain(color => System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-F]{8}$"));
            CaptureNode text = surface.Root.Children.Should().ContainSingle().Which;
            surface.Root.Colors.Background.Should().Be("#FFF0F0F0");
            text.Colors.Background.Should().Be(surface.Root.Colors.Background);
            text.Colors.Foreground.Should().Be("#FF000000");
            text.Colors.DisabledForeground.Should().Be("#FF6D6D6D");
            text.Colors.DisabledBackground.Should().Be(surface.Root.Colors.Background);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8_6h")]
    public void Capture_reader_should_keep_absolute_screen_bounds_and_emit_owner_relative_popup_bounds()
    {
        ContextMenu popup = new();
        Window window = Show(ThemeVariant.Light, new TextBlock { Text = "owner" });
        try
        {
            CaptureSurface surface = new AvaloniaControlTreeReader(
                window,
                renderScale: 1.25,
                primaryScreenOrigin: new PixelPoint(100, 50))
                .ReadSurface(popup, "popup:0", new PixelRect(140, 80, 100, 50));

            surface.ScreenBoundsPx.X.Should().Be(140);
            surface.ScreenBoundsPx.Y.Should().Be(80);
            surface.Root.BoundsPx.X.Should().Be(40);
            surface.Root.BoundsPx.Y.Should().Be(30);
            surface.Root.BoundsDip.X.Should().Be(32);
            surface.Root.BoundsDip.Y.Should().Be(24);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void TaskDialog_model_should_preserve_command_descriptions_and_expanders()
    {
        TaskDialogCommandLinkButton command = new("Report", "Open the issue form");
        TaskDialogCommandLinkButton persistentCommand = new("Open folder", allowCloseDialog: false);
        TaskDialogPage page = new()
        {
            Buttons = { command },
            Expander = new TaskDialogExpander
            {
                CollapsedButtonText = "See details",
                ExpandedButtonText = "Hide details",
                Position = TaskDialogExpanderPosition.AfterFootnote,
                Text = "details",
            },
        };

        command.DescriptionText.Should().Be("Open the issue form");
        persistentCommand.AllowCloseDialog.Should().BeFalse();
        page.Expander.Should().NotBeNull();
        page.Expander!.ExpandedButtonText.Should().Be("Hide details");
        page.Expander.Text.Should().Be("details");
    }

    [AvaloniaTest]
    public void Bug_report_button_should_open_the_fork_issue_form_through_the_real_dialog()
    {
        System.Reflection.FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField(
            "_osShell", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        System.Reflection.FieldInfo messageField = typeof(WinFormsShims.ShimHost).GetField(
            "_messageBoxHost", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousMessages = messageField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = NSubstitute.Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(NSubstitute.Arg.Any<WinFormsShims.IWin32Window?>(), NSubstitute.Arg.Any<string>(),
            NSubstitute.Arg.Any<string>(), NSubstitute.Arg.Any<WinFormsShims.MessageBoxButtons>(),
            NSubstitute.Arg.Any<WinFormsShims.MessageBoxIcon>(), NSubstitute.Arg.Any<WinFormsShims.MessageBoxDefaultButton>())
            .Returns(WinFormsShims.DialogResult.Yes);
        WinFormsShims.IOsShell shell = NSubstitute.Substitute.For<WinFormsShims.IOsShell>();
        string? launchedUrl = null;
        shell.TryLaunch(NSubstitute.Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri)
            .Returns(call =>
            {
                launchedUrl = call.ArgAt<string>(0);
                return true;
            });
        using GitUI.HelperDialogs.FormBuildServerCredentials owner = new("Test owner");
        Exception? observationFailure = null;
        int reports = 0;
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
        {
            if (dialog is not BugReporter.BugReportForm)
            {
                return;
            }

            reports++;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    dialog.Owner.Should().BeSameAs(owner);
                    dialog.FindControl<TextBox>("descriptionTextBox")!.Text = "Open the repository, then refresh.";
                    Button report = dialog.FindControl<Button>("sendAndQuitButton")!;
                    using Avalonia.Media.Imaging.WriteableBitmap? frame = dialog.CaptureRenderedFrame();
                    frame.Should().NotBeNull();
                    if (Environment.GetEnvironmentVariable("GITEXT_REPORT_EVIDENCE") is { Length: > 0 } evidence)
                    {
                        Directory.CreateDirectory(evidence);
                        frame!.Save(Path.Combine(evidence, "report-dialog.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }

                    Point point = report.TranslatePoint(new Point(report.Bounds.Width / 2, report.Bounds.Height / 2), dialog)!.Value;
                    dialog.MouseMove(point);
                    dialog.MouseDown(point, Avalonia.Input.MouseButton.Left);
                    dialog.MouseUp(point, Avalonia.Input.MouseButton.Left);
                }
                catch (Exception exception)
                {
                    observationFailure = exception;
                    dialog.Close();
                }
            });
        });
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            owner.Show();
            WinFormsShims.DialogResult result = new AvaloniaBugReportLauncher().Show(
                owner, new InvalidOperationException("failure details"), "Command: git", "OS: test",
                canIgnore: true, showIgnore: true, focusDetails: false);

            observationFailure.Should().BeNull();
            reports.Should().Be(1);
            result.Should().Be(WinFormsShims.DialogResult.Abort);
            shell.Received(1).TryLaunch(NSubstitute.Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri);
            launchedUrl.Should().NotBeNull();
            new Uri(launchedUrl!).GetLeftPart(UriPartial.Path).Should().Be("https://github.com/begota98/gitextensions/issues/new");
            Uri.UnescapeDataString(launchedUrl!).Should().Contain("failure details").And.Contain("Command: git").And.Contain("OS: test");
        }
        finally
        {
            subscription.Dispose();
            owner.Close();
            shellField.SetValue(null, previousShell);
            messageField.SetValue(null, previousMessages);
        }
    }

    [Test]
    public void Bug_report_boundary_should_build_the_native_GitHub_issue_payload()
    {
        InvalidOperationException exception = new("failure details");

        string url = new BugReporter.GitHubUrlBuilder(new BugReporter.ErrorReportUrlBuilder()).Build(
            "https://github.com/begota98/gitextensions/issues/new", new BugReporter.Serialization.SerializableException(exception),
            "Command: git", "OS: test", additionalInfo: null)!;

        url.Should().StartWith("https://github.com/begota98/gitextensions/issues/new?");
        url.Should().Contain("template=bug_report.yml");
        url.Should().Contain(Uri.EscapeDataString("[NBug] failure details"));
        url.Should().Contain(Uri.EscapeDataString("Command: git"));
        url.Should().Contain(Uri.EscapeDataString("OS: test"));
    }

    [Test]
    public void Message_box_should_preserve_button_order_default_and_close_results()
    {
        AvaloniaMessageBoxHost.TestAccessor.GetChoices(WinFormsShims.MessageBoxButtons.AbortRetryIgnore)
            .Should().Equal(
                WinFormsShims.DialogResult.Abort,
                WinFormsShims.DialogResult.Retry,
                WinFormsShims.DialogResult.Ignore);
        AvaloniaMessageBoxHost.TestAccessor.GetChoices(WinFormsShims.MessageBoxButtons.YesNoCancel)
            .Should().Equal(
                WinFormsShims.DialogResult.Yes,
                WinFormsShims.DialogResult.No,
                WinFormsShims.DialogResult.Cancel);
        AvaloniaMessageBoxHost.TestAccessor.GetDefaultIndex(WinFormsShims.MessageBoxDefaultButton.Button3, buttonCount: 3)
            .Should().Be(2);
        AvaloniaMessageBoxHost.TestAccessor.GetCancelResult(WinFormsShims.MessageBoxButtons.YesNo)
            .Should().Be(WinFormsShims.DialogResult.No);
        AvaloniaMessageBoxHost.TestAccessor.GetCancelResult(WinFormsShims.MessageBoxButtons.OKCancel)
            .Should().Be(WinFormsShims.DialogResult.Cancel);
    }

    private static T Find<T>(Control root, string name)
        where T : Control
        => root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static Color GetColor(IBrush? brush)
        => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;

    private static Color GetResourceColor(string key, ThemeVariant themeVariant)
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");
        application.TryGetResource(key, themeVariant, out object? resource).Should().BeTrue();
        return resource.Should().BeOfType<SolidColorBrush>().Which.Color;
    }

    private static Window Show(ThemeVariant themeVariant, Control content)
    {
        Window window = new()
        {
            Width = 400,
            Height = 300,
            RequestedThemeVariant = themeVariant,
            Content = content,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
