using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.Properties;
using GitUI.UserControls;
using GitUI.UserControls.Settings;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SmallControlParityTests
{
    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void ComboBox_should_stay_closed_when_the_popup_is_dismissed_during_open(bool editable)
    {
        ComboBox combo = new() { IsEditable = editable, ItemsSource = new[] { "One", "Two" } };
        Window window = new() { Content = combo, Width = 200, Height = 70 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Popup popup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            int opened = 0;
            popup.Opened += (_, _) =>
            {
                if (++opened == 1)
                {
                    popup.SetCurrentValue(Popup.IsOpenProperty, false);
                }
            };

            combo.Focus(NavigationMethod.Pointer);
            combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
            Dispatcher.UIThread.RunJobs();
            opened.Should().Be(1);
            popup.IsOpen.Should().BeFalse();
            combo.IsDropDownOpen.Should().BeFalse();
            combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
            Dispatcher.UIThread.RunJobs();
            opened.Should().Be(2);
            popup.IsOpen.Should().BeTrue();
            combo.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            popup.IsOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false, false)]
    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    public void ComboBox_should_align_a_wider_list_to_the_leading_edge_when_it_fits(bool editable, bool rightToLeft, bool nearEdge)
    {
        ComboBox combo = new()
        {
            Width = 100,
            Height = 23,
            IsEditable = editable,
            ItemsSource = new[] { "main", "topics/a-longer-branch-name-for-the-popup" },
            SelectedIndex = 0,
        };
        Window window = new()
        {
            Width = 900,
            Height = 250,
            FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Content = new Canvas { Children = { combo } },
        };
        Canvas.SetLeft(combo, nearEdge ? window.Width - combo.Width - 10 : (window.Width - combo.Width) / 2);
        Canvas.SetTop(combo, 20);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Popup popup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            // The overlay constrains the list to this window independently of the headless screen size.
            if (nearEdge)
            {
                popup.ShouldUseOverlayLayer = true;
            }

            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            PixelRect editor = BoundsOnScreen(combo);
            PixelRect list = BoundsOnScreen(popup.Child ?? throw new AssertionException("Missing list."));
            PixelRect surface = BoundsOnScreen(window);
            list.Width.Should().BeGreaterThan(editor.Width);
            list.Y.Should().Be(editor.Bottom);
            list.X.Should().BeGreaterThanOrEqualTo(surface.X);
            list.Right.Should().BeLessThanOrEqualTo(surface.Right);
            if (!nearEdge)
            {
                (rightToLeft ? list.Right : list.X).Should().Be(rightToLeft ? editor.Right : editor.X);
            }
        }
        finally
        {
            window.Close();
        }

        static PixelRect BoundsOnScreen(Control control)
        {
            PixelPoint first = control.PointToScreen(default);
            PixelPoint last = control.PointToScreen(new Avalonia.Point(control.Bounds.Width, control.Bounds.Height));
            return new PixelRect(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                Math.Abs(last.X - first.X), Math.Abs(last.Y - first.Y));
        }
    }

    [AvaloniaTest]
    [TestCase("main")]
    [TestCase("submenu")]
    [TestCase("working-directory")]
    public void MenuItem_should_stay_closed_when_the_popup_is_dismissed_during_open(string template)
    {
        MenuItem item = new() { Header = "Commands", Items = { new MenuItem { Header = "Refresh" } } };
        MenuItem root = template == "main" ? item : new MenuItem { Header = "Root", Items = { item } };
        if (template == "working-directory")
        {
            item.Classes.Add("gitextensions-working-directory-entry");
        }

        Window window = new() { Content = new Menu { Items = { root } }, Width = 300, Height = 120 };
        try
        {
            window.Show();
            if (root != item)
            {
                root.IsSubMenuOpen = true;
            }

            Dispatcher.UIThread.RunJobs();
            Popup popup = item.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            int opened = 0;
            popup.Opened += (_, _) =>
            {
                if (++opened == 1)
                {
                    popup.SetCurrentValue(Popup.IsOpenProperty, false);
                }
            };

            item.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            opened.Should().Be(1);
            popup.IsOpen.Should().BeFalse();
            item.IsSubMenuOpen.Should().BeFalse();
            item.IsSubMenuOpen = true;
            opened.Should().Be(2);
            popup.IsOpen.Should().BeTrue();
            item.IsSubMenuOpen = false;
            popup.IsOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Interactive_action_buttons_should_fit_enlarged_fonts_and_long_captions()
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        Window? window = null;
        try
        {
            AppSettings.Font = new GitExtensions.Shims.WinForms.Font("Arial", 18);
            InteractiveGitActionControl control = new();
            InteractiveGitActionControl.TestAccessor accessor = control.GetTestAccessor();
            accessor.SetGitAction(InteractiveGitActionControl.GitAction.Merge, conflicts: false);
            accessor.ContinueButton.Content = "Continue with the operation";
            window = new Window { Content = control, Width = 1000, SizeToContent = SizeToContent.Height };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (Button button in accessor.Controls.OfType<Button>())
            {
                button.Measure(Avalonia.Size.Infinity);
                button.Bounds.Height.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Height - button.Margin.Top - button.Margin.Bottom);
                button.Bounds.Width.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right);
            }
        }
        finally
        {
            window?.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    public void BranchSelector_should_preserve_named_fields_and_local_default()
    {
        BranchSelector control = new();
        SmallControlTestSupport.BranchSelectorAccessor accessor = control.GetTestAccessor();

        accessor.LocalBranch.IsChecked.Should().BeTrue();
        accessor.Remotebranch.IsChecked.Should().NotBeTrue();
        accessor.Branches.IsEditable.Should().BeTrue();
        control.IsRemoteBranchChecked.Should().BeFalse();
        control.SelectedBranchName.Should().BeEmpty();
        accessor.LocalBranch.MinWidth.Should().Be(93);
        accessor.Remotebranch.MinWidth.Should().Be(112);
        accessor.Remotebranch.Margin.Left.Should().Be(2);
        accessor.Remotebranch.Padding.Left.Should().Be(6);
    }

    [AvaloniaTest]
    public void BranchSelector_should_preserve_96_dpi_Designer_geometry_in_dips()
    {
        BranchSelector control = new();
        Window window = new() { Width = 325, Height = 54, Content = control };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            control.Bounds.Width.Should().BeApproximately(325, 1);
            control.Bounds.Height.Should().BeApproximately(54, 1);
            control.GetTestAccessor().Branches.MinWidth.Should().Be(214);
            RadioButton remote = control.GetTestAccessor().Remotebranch;
            Border indicator = remote.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Indicator");
            indicator.TranslatePoint(default, remote)!.Value.X.Should().BeApproximately(remote.Padding.Left, 0.01);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void BranchSelector_should_reload_the_selected_branch_source_in_both_directions()
    {
        IGitRef localBranch = Substitute.For<IGitRef>();
        localBranch.Name.Returns("main");
        IGitRef remoteBranch = Substitute.For<IGitRef>();
        remoteBranch.Name.Returns("origin/main");
        IGitModule module = Substitute.For<IGitModule>();
        module.GetRefs(RefsFilter.Heads).Returns([localBranch]);
        module.GetRefs(RefsFilter.Remotes).Returns([remoteBranch]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        BranchSelector control = new() { UICommandsSource = source };
        SmallControlTestSupport.BranchSelectorAccessor accessor = control.GetTestAccessor();

        control.Initialize(remote: false, containObjectIds: null);
        accessor.Branches.ItemsSource.Should().BeEquivalentTo(new[] { "main" });

        accessor.Remotebranch.IsChecked = true;
        accessor.Branches.ItemsSource.Should().BeEquivalentTo(new[] { "origin/main" });

        accessor.LocalBranch.IsChecked = true;
        accessor.Branches.ItemsSource.Should().BeEquivalentTo(new[] { "main" });
    }

    [AvaloniaTest]
    [TestCase(InteractiveGitActionControl.GitAction.Rebase, false)]
    [TestCase(InteractiveGitActionControl.GitAction.Rebase, true)]
    [TestCase(InteractiveGitActionControl.GitAction.Merge, false)]
    [TestCase(InteractiveGitActionControl.GitAction.Merge, true)]
    [TestCase(InteractiveGitActionControl.GitAction.Patch, false)]
    [TestCase(InteractiveGitActionControl.GitAction.Patch, true)]
    [TestCase(InteractiveGitActionControl.GitAction.Bisect, false)]
    [TestCase(InteractiveGitActionControl.GitAction.None, false)]
    [TestCase(InteractiveGitActionControl.GitAction.None, true)]
    public void InteractiveGitActionControl_should_match_original_state_matrix(
        InteractiveGitActionControl.GitAction action,
        bool conflicts)
    {
        InteractiveGitActionControl control = new();
        InteractiveGitActionControl.TestAccessor accessor = control.GetTestAccessor();

        accessor.SetGitAction(action, conflicts);

        accessor.Action.Should().Be(action);
        accessor.HasConflicts.Should().Be(conflicts);
        if (accessor.Visible)
        {
            GitUI.Compat.WinFormsControls.PictureBox icon = control.FindControl<GitUI.Compat.WinFormsControls.PictureBox>("IconBox")!;
            icon.Width.Should().Be(28);
            icon.Height.Should().Be(34);
            icon.Source.Should().BeSameAs(conflicts ? Images.SolveMerge : Images.Information);
            control.FindControl<TextBlock>("TextLabel")!.Text.Should().Be(ExpectedMessage(action, conflicts));
        }

        switch (action)
        {
            case InteractiveGitActionControl.GitAction.None:
                accessor.Visible.Should().Be(conflicts);
                accessor.Controls.Contains(accessor.ResolveButton).Should().Be(conflicts);
                accessor.Controls.Count.Should().Be(conflicts ? 1 : 0);
                break;
            case InteractiveGitActionControl.GitAction.Bisect:
                accessor.Visible.Should().BeTrue();
                accessor.Controls.Should().ContainSingle().Which.Should().BeSameAs(accessor.MoreButton);
                break;
            case InteractiveGitActionControl.GitAction.Rebase:
            case InteractiveGitActionControl.GitAction.Patch:
                accessor.Visible.Should().BeTrue();
                accessor.Controls.Contains(accessor.ResolveButton).Should().Be(conflicts);
                accessor.Controls.Contains(accessor.ContinueButton).Should().Be(!conflicts);
                accessor.Controls.Contains(accessor.AbortButton).Should().BeTrue();
                accessor.Controls.Contains(accessor.MoreButton).Should().BeTrue();
                break;
            case InteractiveGitActionControl.GitAction.Merge:
                accessor.Visible.Should().BeTrue();
                accessor.Controls.Contains(accessor.ResolveButton).Should().Be(conflicts);
                accessor.Controls.Contains(accessor.ContinueButton).Should().Be(!conflicts);
                accessor.Controls.Contains(accessor.AbortButton).Should().BeTrue();
                accessor.Controls.Contains(accessor.MoreButton).Should().BeFalse();
                break;
        }

        static string ExpectedMessage(InteractiveGitActionControl.GitAction action, bool conflicts)
        {
            if (action == InteractiveGitActionControl.GitAction.None)
            {
                return "There are unresolved merge conflicts.";
            }

            string actionName = action.ToString();
            return conflicts
                ? $"{actionName} is currently in progress with merge conflicts."
                : $"{actionName} is currently in progress.";
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Avatar_registration_should_use_the_desktop_shell()
    {
        const string Address = "https://www.gravatar.com";
        WinFormsShims.IOsShell previous = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Address, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        using AvatarControl avatar = new();
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            avatar.FindControl<MenuItem>("registerGravatarToolStripMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            shell.Received(1).TryLaunch(Address, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previous;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(null)]
    [TestCase("commands")]
    public void SettingsCheckBox_should_send_its_manual_anchor_to_the_desktop_shell(string? subfolder)
    {
        WinFormsShims.IOsShell previous = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        string url = GitUI.UserManual.UserManual.UrlFor(subfolder ?? "settings", "sorting");
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        SettingsCheckBox check = new()
        {
            Text = "Option",
            ToolTipText = "Help",
            ManualSectionSubfolder = subfolder,
            ManualSectionAnchorName = "sorting",
        };
        Window window = new() { Content = check, Width = 300, Height = 100 };
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.ClickControl(check.FindControl<Control>("pictureBox")!);
            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previous;
            window.Close();
        }
    }

    [AvaloniaTest]
    public void SettingsCheckBox_should_forward_text_checked_state_and_tooltip()
    {
        SettingsCheckBox control = new();
        SmallControlTestSupport.SettingsCheckBoxAccessor accessor = control.GetTestAccessor();
        int checkedChanges = 0;
        control.CheckedChanged += (_, _) => checkedChanges++;

        control.Text = "Enable feature";
        control.ToolTipText = "More information";
        control.Checked = true;

        control.Text.Should().Be("Enable feature");
        control.Checked.Should().BeTrue();
        checkedChanges.Should().Be(1);
        accessor.PictureBox.IsVisible.Should().BeTrue();
        accessor.PictureBox.Source.Should().BeSameAs(Images.Information);
        ToolTip.GetTip(accessor.CheckBox).Should().Be("More information");
        ToolTip.GetTip(accessor.PictureBox).Should().Be("More information");

        Window window = new() { Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            accessor.CheckBox.Bounds.Height.Should().Be(19);
            accessor.CheckBox.Bounds.Width.Should().Be(104);

            accessor.PictureBox.Bounds.Size.Should().Be(new Avalonia.Size(19, 18));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void WatermarkComboBox_should_leave_text_unchanged_while_exposing_watermark()
    {
        WatermarkComboBox control = new() { Watermark = "Find...", Text = "needle" };
        Window window = new() { Content = control };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            control.PlaceholderText.Should().Be("Find...");
            control.Text.Should().Be("needle");
            control.GetTestAccessor().BaseText.Should().Be("needle");
            control.IsWatermarkVisible.Should().BeFalse();
            control.GetVisualDescendants().OfType<TextBox>()
                .Should().ContainSingle(textBox => textBox.Name == "PART_EditableTextBox")
                .Which.Text.Should().Be("needle");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, "#6D6D6D")]
    [TestCase(true, "#969696")]
    public void WatermarkComboBox_should_hide_its_rendered_caption_during_keyboard_editing(bool dark, string color)
    {
        const string caption = "Find paths";
        WatermarkComboBox control = new() { Watermark = caption };
        Button other = new() { Content = "Other" };
        StackPanel panel = new() { Children = { control, other } };
        Window window = new()
        {
            Content = panel,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        window.Show();
        try
        {
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            TextBox editor = control.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            GetVisibleCaptions().Should().ContainSingle();

            editor.Focus();
            Dispatcher.UIThread.RunJobs();
            GetVisibleCaptions().Should().BeEmpty();

            other.Focus();
            Dispatcher.UIThread.RunJobs();
            TextBlock watermark = GetVisibleCaptions().Should().ContainSingle().Which;
            watermark.FontStyle.Should().Be(Avalonia.Media.FontStyle.Italic);
            ((Avalonia.Media.ISolidColorBrush)watermark.Foreground!).Color.Should().Be(Avalonia.Media.Color.Parse(color));
        }
        finally
        {
            window.Close();
        }

        IEnumerable<TextBlock> GetVisibleCaptions()
            => control.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.IsEffectivelyVisible && block.Text == caption);
    }

    [AvaloniaTest]
    public void WatermarkComboBox_should_keep_its_visible_caption_out_of_the_public_text()
    {
        const string caption = "Find paths";
        WatermarkComboBox control = new() { Watermark = caption };
        Button other = new() { Content = "Other" };
        StackPanel panel = new() { Children = { control, other } };
        Window window = new() { Content = panel };
        window.Show();
        try
        {
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            control.IsWatermarkVisible.Should().BeTrue();

            control.Text = caption;

            control.Text.Should().BeNullOrEmpty();
            control.IsWatermarkVisible.Should().BeTrue();

            TextBox editor = control.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            editor.Focus();
            editor.Text = caption;
            control.Text.Should().Be(caption);
            control.IsWatermarkVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void WatermarkComboBox_should_keep_editor_font_foreground_and_text_events_independent_of_the_caption()
    {
        WatermarkComboBox control = new()
        {
            Watermark = "Search paths",
            Foreground = Brushes.OrangeRed,
            FontWeight = FontWeight.Bold,
        };
        Button other = new() { Content = "Other" };
        StackPanel panel = new() { Children = { control, other } };
        Window window = new() { Content = panel, Width = 330, Height = 150 };
        try
        {
            window.Show();
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            TextBox editor = control.GetVisualDescendants().OfType<TextBox>().Single(textBox => textBox.Name == "PART_EditableTextBox");
            List<string?> textChanges = [];
            control.PropertyChanged += (_, args) =>
            {
                if (args.Property == ComboBox.TextProperty)
                {
                    textChanges.Add(control.Text);
                }
            };

            editor.Focus();
            control.FontFamily = new FontFamily("Courier New");
            control.FontSize = 18;
            control.Foreground = Brushes.Crimson;
            control.Watermark = "Find paths";
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            TextBlock placeholder = control.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.IsEffectivelyVisible && block.Text == "Find paths");
            placeholder.FontFamily.Name.Should().Be("Courier New");
            placeholder.FontSize.Should().Be(18);
            placeholder.FontStyle.Should().Be(FontStyle.Italic);
            placeholder.FontWeight.Should().Be(FontWeight.Normal);
            textChanges.Should().BeEmpty();

            editor.Focus();
            editor.Text = "new text";
            Dispatcher.UIThread.RunJobs();
            editor.FontFamily.Name.Should().Be("Courier New");
            editor.FontSize.Should().Be(18);
            editor.FontWeight.Should().Be(FontWeight.Bold);
            editor.Foreground.Should().BeAssignableTo<ISolidColorBrush>()
                .Which.Color.Should().Be(Colors.Crimson);
            control.IsWatermarkVisible.Should().BeFalse();
            control.Text.Should().Be("new text");

            editor.Text = string.Empty;
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            control.IsWatermarkVisible.Should().BeTrue();
            textChanges.Should().Equal("new text", string.Empty);

            control.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            control.TryFindResource("GitExtensionsDisabledForegroundBrush", control.ActualThemeVariant, out object? disabled).Should().BeTrue();
            editor.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color
                .Should().Be(disabled.Should().BeAssignableTo<ISolidColorBrush>().Which.Color);

            control.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            editor.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.Crimson);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void CaseSensitiveComboBox_should_select_only_an_exact_case_match()
    {
        CaseSensitiveComboBox control = new() { ItemsSource = new[] { "Main", "main" } };
        Window window = new() { Content = control };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            control.Text = "main";
            control.RaiseEvent(new FocusChangedEventArgs(InputElement.LostFocusEvent));

            control.SelectedIndex.Should().Be(1);
            control.Text.Should().Be("main");

            control.Text = "Main";
            control.RaiseEvent(new FocusChangedEventArgs(InputElement.LostFocusEvent));

            control.SelectedIndex.Should().Be(0);
            control.Text.Should().Be("Main");
            control.GetVisualDescendants().OfType<TextBox>()
                .Should().ContainSingle(textBox => textBox.Name == "PART_EditableTextBox");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void CaseSensitiveComboBox_should_select_the_completed_text_on_validation()
    {
        CaseSensitiveComboBox control = new() { ItemsSource = new[] { "Main", "main" } };
        Button other = new();
        StackPanel panel = new() { Children = { control, other } };
        Window window = new() { Content = panel };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox editor = control.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            editor.Focus();
            control.Text = "main";
            editor.SelectionStart = editor.SelectionEnd = 2;
            other.Focus();

            control.SelectedIndex.Should().Be(1);
            editor.SelectionStart.Should().Be(0);
            editor.SelectionEnd.Should().Be(4);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void WaitSpinner_should_reuse_the_brush_ramp_until_the_active_color_changes()
    {
        const string resource = "GitExtensionsKnownColorControlDarkDarkBrush";
        Color firstColor = Color.FromRgb(48, 72, 96);
        Color secondColor = Color.FromRgb(112, 136, 160);
        WaitSpinner control = new() { Width = 48, Height = 48, IsAnimating = false };
        Window window = new() { Content = control };
        try
        {
            DrawFrame().Should().HaveCount(11);
            control.Resources[resource] = new SolidColorBrush(firstColor);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ISolidColorBrush[] first = DrawFrame();
            control.SetProgressForCapture(7);
            ISolidColorBrush[] second = DrawFrame();
            first.Should().HaveCount(11);
            second.Should().HaveCount(11);
            first.Concat(second).Distinct(ReferenceEqualityComparer.Instance).Should().HaveCount(
                11, "successive frames use the same brush ramp for the current theme color");

            control.Resources[resource] = new SolidColorBrush(secondColor);
            ISolidColorBrush[] afterThemeChange = DrawFrame();
            afterThemeChange.Select(brush => brush.Color).Should().Equal(first.Select(brush =>
                Color.FromArgb(brush.Color.A, secondColor.R, secondColor.G, secondColor.B)));
            first.Should().OnlyContain(brush => brush.Color.R == firstColor.R
                && brush.Color.G == firstColor.G && brush.Color.B == firstColor.B);
            afterThemeChange.Concat(DrawFrame()).Distinct(ReferenceEqualityComparer.Instance).Should().HaveCount(11);
        }
        finally
        {
            window.Close();
        }

        ISolidColorBrush[] DrawFrame()
        {
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                control.Render(context);
            }

            return [.. drawing.Children.OfType<GeometryDrawing>().Select(item => (ISolidColorBrush)item.Brush!)];
        }
    }

    [AvaloniaTest]
    [TestCase(80, 60)]
    [TestCase(140, 84)]
    public void WaitSpinner_should_center_the_dots_with_the_source_vertical_offset(int width, int height)
    {
        WaitSpinner spinner = new() { IsAnimating = false };
        Avalonia.Size size = new(width, height);
        spinner.Measure(size);
        spinner.Arrange(new Avalonia.Rect(size));
        DrawingGroup drawing = new();
        using (DrawingContext context = drawing.Open())
        {
            spinner.Render(context);
        }

        Avalonia.Point[] centers = [.. drawing.Children.OfType<GeometryDrawing>()
            .Select(dot => dot.Geometry!.Bounds.Center)];
        centers.Should().HaveCount(11);
        centers.Average(point => point.X).Should().BeApproximately(width / 2d, 0.001);
        centers.Average(point => point.Y).Should().BeApproximately((height / 2d) - 1, 0.001);
    }

    [AvaloniaTest]
    public async Task WaitSpinner_should_expose_the_original_animation_boundary()
    {
        WaitSpinner control = new() { Width = 48, Height = 48 };
        Window window = new() { Content = control };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            control.IsAnimating.Should().BeTrue();

            int initialProgress = control.ProgressForTest;
            await WaitUntilAsync(() => control.ProgressForTest != initialProgress);

            control.SetProgressForCapture(7);
            control.IsAnimating = false;
            control.IsAnimating.Should().BeFalse();
            int stoppedProgress = control.ProgressForTest;
            await Task.Delay(80);
            Dispatcher.UIThread.RunJobs();
            control.ProgressForTest.Should().Be(stoppedProgress);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void EnterEventArgs_should_report_the_input_origin()
    {
        new EnterEventArgs(byMouse: true).ByMouse.Should().BeTrue();
        new EnterEventArgs(byMouse: false).ByMouse.Should().BeFalse();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail("Timed out waiting for the spinner animation timer.");
            }

            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
