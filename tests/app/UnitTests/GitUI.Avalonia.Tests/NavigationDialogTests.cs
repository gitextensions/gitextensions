using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.ParityCapture;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using DrawingColor = System.Drawing.Color;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class NavigationDialogTests
{
    [AvaloniaTest]
    public void CommitPickerSmallControl_should_restore_invalid_input_and_skip_validation_on_close()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        ObjectId original = ObjectId.Parse("1111111111111111111111111111111111111111");
        module.RevParse("topic").Returns(original);
        GitUI.UserControls.CommitPickerSmallControl picker = new() { UICommandsSource = source };
        Window host = new() { Width = 400, Height = 90, Content = picker };
        int changed = 0;
        picker.SelectedObjectIdChanged += (_, _) => changed++;
        try
        {
            host.Show();
            TextBox edit = picker.FindControl<TextBox>("textBoxCommitHash")!;
            Button pick = picker.FindControl<Button>("buttonPickCommit")!;
            edit.Focus();
            edit.Text = "  topic  ";
            pick.Focus();
            picker.SelectedObjectId.Should().Be(original);
            changed.Should().Be(1);
            edit.Focus();
            edit.Text = "invalid";
            pick.Focus();
            _messageBoxes.Messages.Should().ContainSingle().Which.Should().Contain("not valid");
            picker.SelectedObjectId.Should().Be(original);
            edit.Text.Should().Be(original.ToShortString());
            changed.Should().Be(1);
            edit.Focus();
            edit.Text = "discarded";
            host.Close();
            module.DidNotReceive().RevParse("discarded");
            _messageBoxes.Messages.Should().ContainSingle();
        }
        finally
        {
            if (host.IsVisible)
            {
                host.Close();
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void CommitPickerSmallControl_should_auto_size_empty_and_populated_commit_count_labels()
    {
        GitUI.UserControls.CommitPickerSmallControl picker = new();
        Window window = new() { Width = 321, Height = 26, Content = picker };
        try
        {
            window.Show();
            window.UpdateLayout();
            TextBlock count = picker.FindControl<TextBlock>("lbCommits")!;
            TextBox hash = picker.FindControl<TextBox>("textBoxCommitHash")!;
            count.Bounds.Width.Should().Be(1);
            double emptyHashWidth = hash.Bounds.Width;
            count.Text = "(+12-3)";
            window.UpdateLayout();
            count.Bounds.Width.Should().BeGreaterThan(1);
            hash.Bounds.Width.Should().BeLessThan(emptyHashWidth);
            count.Text = string.Empty;
            window.UpdateLayout();
            count.Bounds.Width.Should().Be(1);
            hash.Bounds.Width.Should().Be(emptyHashWidth);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void SearchControl_should_paint_one_owned_border_without_a_nested_platform_focus_border()
    {
        SearchControl<string> control = new(_ => [], _ => { })
        {
            SearchBoxBorderStyle = WinFormsShims.BorderStyle.FixedSingle,
        };
        Window window = new() { Width = 300, Height = 23, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextBox input = control.FindControl<TextBox>("txtSearchBox")!;
            input.Bounds.Height.Should().Be(23);
            input.BorderThickness.Should().Be(default(Thickness));
            control.Margin.Should().Be(default(Thickness));
            ((Avalonia.Media.ISolidColorBrush)control.Background!).Color.Should().Be(Avalonia.Media.Colors.Transparent);
            control.SearchBoxBorderStyle = WinFormsShims.BorderStyle.None;
            ((Border)input.Parent!).BorderThickness.Should().Be(default(Thickness));
            control.SearchBoxBorderStyle = WinFormsShims.BorderStyle.FixedSingle;
            ((Border)input.Parent!).BorderThickness.Should().Be(new Thickness(1));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void SearchControl_should_preserve_native_default_and_border_mode_transitions()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        Window window = new() { Width = 300, Height = 23, Content = search };
        try
        {
            window.Show();
            window.UpdateLayout();
            TextBox input = search.FindControl<TextBox>("txtSearchBox")!;
            search.SearchBoxBorderStyle.Should().Be(WinFormsShims.BorderStyle.Fixed3D);
            search.SearchBoxBorderFocusedColor.Should().Be(System.Drawing.SystemColors.HotTrack);
            foreach (WinFormsShims.BorderStyle style in new[]
            {
                WinFormsShims.BorderStyle.None,
                WinFormsShims.BorderStyle.FixedSingle,
                WinFormsShims.BorderStyle.Fixed3D,
            })
            {
                search.SearchBoxBorderStyle = style;
                window.UpdateLayout();
                search.SearchBoxBorderStyle.Should().Be(style);
                input.BorderThickness.Should().Be(style == WinFormsShims.BorderStyle.Fixed3D ? new Thickness(2) : default);
                input.Bounds.Height.Should().Be(23);
                CaptureNode node = Descendants(new AvaloniaControlTreeReader(search, 1)
                    .ReadPrimary(search, PixelSize.FromSize(search.Bounds.Size, 1)).Root)
                    .Single(node => node.FieldName == "txtSearchBox");
                node.BorderStyle.Should().Be(style.ToString());
                node.ClientSizeDip.Width.Should().Be(node.BoundsDip.Width - (style == WinFormsShims.BorderStyle.Fixed3D ? 4 : 0));
                node.ClientSizeDip.Height.Should().Be(style == WinFormsShims.BorderStyle.Fixed3D ? 19 : 23);
            }
        }
        finally
        {
            window.Close();
        }

        return;

        static IEnumerable<GitExtensions.ParityCapture.CaptureNode> Descendants(GitExtensions.ParityCapture.CaptureNode node)
        {
            yield return node;
            foreach (GitExtensions.ParityCapture.CaptureNode child in node.Children)
            {
                foreach (GitExtensions.ParityCapture.CaptureNode descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private RecordingOsShell _shell = null!;
    private RecordingMessageBoxHost _messageBoxes = null!;
    private StubClipboard _clipboard = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _clipboard = new StubClipboard();
        WinFormsShims.ShimHost.Clipboard = _clipboard;
        _shell = new RecordingOsShell();
        WinFormsShims.ShimHost.OsShell = _shell;
        _messageBoxes = new RecordingMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
    }

    [AvaloniaTest]
    public void Navigation_views_should_construct_through_their_designer_boundaries()
    {
        FormGoToCommit goToCommit = new();
        FormCheckoutRevision checkoutRevision = new();
        SearchControl searchControl = new();
        SearchWindow searchWindow = new();
        SearchWindow<string> genericSearchWindow = new(_ => []);

        goToCommit.FindControl<TextBox>("textboxCommitExpression").Should().NotBeNull();
        goToCommit.FindControl<ComboBox>("comboBoxTags").Should().NotBeNull();
        goToCommit.FindControl<ComboBox>("comboBoxTags")!.Classes.Should().Contain("gitextensions-native-editable-list");
        goToCommit.FindControl<ComboBox>("comboBoxBranches")!.Classes.Should().Contain("gitextensions-native-editable-list");
        checkoutRevision.FindControl<GitUI.UserControls.CommitPickerSmallControl>("commitPickerSmallControl1").Should().NotBeNull();
        checkoutRevision.FindControl<CheckBox>("Force").Should().NotBeNull();
        searchControl.FindControl<TextBox>("txtSearchBox").Should().NotBeNull();
        searchControl.FindControl<ListBox>("listBoxSearchResult").Should().NotBeNull();
        searchWindow.FindControl<Label>("lblEnterFileName")!.Content.Should().Be("Enter File Name");
        genericSearchWindow.GetLogicalDescendants().OfType<SearchControl<string>>().Should().ContainSingle();
    }

    [AvaloniaTest]
    public void Navigation_dialogs_should_render_their_complete_minimum_layouts()
    {
        (IGitUICommands commands, _) = CreateCommands();
        Window[] forms =
        [
            new FormGoToCommit(commands) { Width = 620, Height = 340 },
            new FormCheckoutRevision(commands) { Width = 460, Height = 125 },
        ];

        foreach (Window form in forms)
        {
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                form.CaptureRenderedFrame().Should().NotBeNull();
                form.GetVisualDescendants().OfType<Button>().Should().Contain(button => button.Bounds.Width > 0);
            }
            finally
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void FormGoToCommit_should_match_the_reference_client_geometry_and_translation_text()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormGoToCommit form = new(commands);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            AssertBounds(form.FindControl<TextBox>("textboxCommitExpression")!, 155, 13, 360, 23);
            AssertBounds(form.FindControl<Button>("goButton")!, 521, 10, 75, 28);
            AssertBounds(form.FindControl<GroupBox>("groupBox1")!, 45, 43, 470, 141);
            AssertBounds(form.FindControl<TextBlock>("label1")!, 12, 17, 112, 15);
            TextBlock help = form.FindControl<TextBlock>("label2")!;
            HyperlinkButton link = form.FindControl<HyperlinkButton>("linkGitRevParse")!;
            AssertBounds(help, 64, 65, 413, Math.Max(75, help.TextLayout.Height));
            link.Bounds.Top.Should().BeApproximately(help.Bounds.Bottom + 15, 1);
            link.Bounds.Width.Should().BeGreaterThanOrEqualTo(126);
            link.Bounds.Height.Should().BeGreaterThanOrEqualTo(15);
            AssertBounds(form.FindControl<TextBlock>("label3")!, 12, 219, 59, 15);
            AssertBounds(form.FindControl<ComboBox>("comboBoxTags")!, 155, 216, 287, 23);
            AssertBounds(form.FindControl<TextBlock>("label4")!, 12, 261, 79, 15);
            AssertBounds(form.FindControl<ComboBox>("comboBoxBranches")!, 155, 258, 287, 23);
            help.Text.Should().Be(
                "Commit expression examples:\r\n- complete commit hash: e. g.: 8eab51fcb9c4538eb74c4dcd4c31ffd693ad25c9\r\n- partial commit hash (if unique): e. g.: 8eab51fcb9c453\r\n- tag name\r\n- branch name");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormDonate_should_open_the_original_uri_only_on_a_completed_badge_click()
    {
        using FormDonate form = new();
        AssertDonationClick(form, "pbxDonate");
    }

    [AvaloniaTest]
    public void FormAbout_should_open_the_original_links_and_require_a_completed_donation_click()
    {
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);
        using FormAbout form = new();
        AssertDonationClick(form, "pictureDonate");
        form.ClickControl(form.FindControl<HyperlinkButton>("_NO_TRANSLATE_labelProductName")!);
        _shell.Target.Should().Be("https://github.com/gitextensions/gitextensions");
        form.ClickControl(form.FindControl<HyperlinkButton>("linkLabelIcons")!);
        _shell.Target.Should().Be("http://p.yusukekamiyamane.com/");
    }

    private void AssertDonationClick(GitExtensionsForm form, string name)
    {
        form.Show();
        Dispatcher.UIThread.RunJobs();
        Border badge = form.FindControl<Border>(name)!;
        Point center = badge.TranslatePoint(new Rect(badge.Bounds.Size).Center, form)!.Value;
        form.MouseDown(center, MouseButton.Left);
        _shell.Target.Should().BeNull();
        form.MouseMove(new Point(2, 2), RawInputModifiers.LeftMouseButton);
        form.MouseUp(new Point(2, 2), MouseButton.Left);
        _shell.Target.Should().BeNull();

        Point edge = badge.TranslatePoint(new Point(2, 2), form)!.Value;
        form.MouseDown(edge, MouseButton.Left);
        _shell.Target.Should().BeNull();
        form.MouseUp(edge, MouseButton.Left);
        _shell.Target.Should().Be(FormDonate.DonationUrl);
        _shell.Kind.Should().Be(WinFormsShims.OsShellLaunchKind.OpenUri);
    }

    [AvaloniaTest]
    public void FormGoToCommit_should_trim_expressions_and_discard_a_canceled_draft()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        const string missing = "missing-revision";
        const string valid = "HEAD~1";
        ObjectId target = ObjectId.Parse("3333333333333333333333333333333333333333");
        module.RevParse(missing).Returns(default(ObjectId));
        module.RevParse(valid).Returns(target);
        using (FormGoToCommit canceled = new(commands))
        {
            canceled.Show();
            Dispatcher.UIThread.RunJobs();
            TextBox edit = canceled.FindControl<TextBox>("textboxCommitExpression")!;
            edit.Focus();
            canceled.KeyTextInput($"  {missing}  ");
            Dispatcher.UIThread.RunJobs();
            canceled.ValidateAndGetSelectedObjectId().IsZero.Should().BeTrue();
            module.Received().RevParse(missing);
            canceled.PressKey(Key.Escape, PhysicalKey.Escape);
            canceled.IsVisible.Should().BeFalse();
            canceled.DialogResult.Should().NotBe(WinFormsShims.DialogResult.OK);
        }

        using FormGoToCommit reopened = new(commands);
        reopened.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox input = reopened.FindControl<TextBox>("textboxCommitExpression")!;
        input.Text.Should().BeNullOrEmpty();
        input.Focus();
        reopened.KeyTextInput($"  {valid}  ");
        Dispatcher.UIThread.RunJobs();
        reopened.PressKey(Key.Enter, PhysicalKey.Enter);
        reopened.IsVisible.Should().BeFalse();
        reopened.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        reopened.ValidateAndGetSelectedObjectId().Should().Be(target);
    }

    [AvaloniaTest]
    public void FormChangeLog_should_scroll_the_packaged_text_and_reject_typed_edits()
    {
        using FormChangeLog form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox log = form.FindControl<TextBox>("ChangeLog")!;
        log.Focus();
        ScrollViewer viewer = log.GetVisualDescendants().OfType<ScrollViewer>().Single();
        form.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        form.UpdateLayout();
        viewer.Offset.Y.Should().BeGreaterThan(0);
        form.KeyTextInput("discard");
        log.Text.Should().Be(GitUI.Properties.Resources.ChangeLog);
        form.PressKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
        form.UpdateLayout();
        viewer.Offset.Y.Should().Be(0);
    }

    [AvaloniaTest]
    public void FormGoToCommit_rev_parse_link_should_be_keyboard_focusable_and_open_the_original_uri()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormGoToCommit form = new(commands);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            HyperlinkButton link = form.FindControl<HyperlinkButton>("linkGitRevParse")!;
            link.Focus();

            link.IsKeyboardFocusWithin.Should().BeTrue();
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            _shell.Target.Should().Be("https://git-scm.com/docs/git-rev-parse#_specifying_revisions");
            _shell.Kind.Should().Be(WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormGoToCommit_should_load_and_resolve_the_original_tag_and_branch_identities()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        const string tagObjectId = "1111111111111111111111111111111111111111";
        const string branchObjectId = "2222222222222222222222222222222222222222";
        IGitRef tag = CreateRef("v1.0", tagObjectId);
        IGitRef branch = CreateRef("feature", branchObjectId);
        module.GetRefs(RefsFilter.Tags).Returns([tag]);
        module.GetRefs(RefsFilter.Heads).Returns([branch]);
        ObjectId tagId = ObjectId.Parse(tagObjectId);
        ObjectId branchId = ObjectId.Parse(branchObjectId);
        module.RevParse(tagObjectId).Returns(tagId);
        module.RevParse(branchObjectId).Returns(branchId);
        FormGoToCommit form = new(commands);
        form.Show();
        try
        {
            ComboBox tags = form.FindControl<ComboBox>("comboBoxTags")!;
            ComboBox branches = form.FindControl<ComboBox>("comboBoxBranches")!;
            await WaitUntilAsync(() => tags.ItemCount == 1 && branches.ItemCount == 1);

            tags.Focus();
            tags.Text = tag.LocalName;
            Dispatcher.UIThread.RunJobs();
            form.ValidateAndGetSelectedObjectId().Should().Be(tagId);

            branches.Focus();
            branches.Text = branch.LocalName;
            Dispatcher.UIThread.RunJobs();
            form.ValidateAndGetSelectedObjectId().Should().Be(branchId);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormGoToCommit_should_restore_a_valid_clipboard_revision_and_select_it()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        const string revision = "3333333333333333333333333333333333333333";
        _clipboard.Text = revision;
        module.RevParse(revision).Returns(ObjectId.Parse(revision));
        FormGoToCommit form = new(commands);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox expression = form.FindControl<TextBox>("textboxCommitExpression")!;

            expression.Text.Should().Be(revision);
            expression.SelectionStart.Should().Be(0);
            expression.SelectionEnd.Should().Be(revision.Length);
            form.ValidateAndGetSelectedObjectId().Should().Be(ObjectId.Parse(revision));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormGoToCommit_should_preserve_the_original_right_anchored_resize_behavior()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormGoToCommit form = new(commands);
        form.Show();
        try
        {
            form.Width = 704;
            Dispatcher.UIThread.RunJobs();

            AssertBounds(form.FindControl<TextBox>("textboxCommitExpression")!, 155, 13, 460, 23);
            AssertBounds(form.FindControl<Button>("goButton")!, 621, 10, 75, 28);
            AssertBounds(form.FindControl<GroupBox>("groupBox1")!, 45, 43, 570, 141);
            AssertBounds(form.FindControl<ComboBox>("comboBoxTags")!, 155, 216, 387, 23);
            AssertBounds(form.FindControl<ComboBox>("comboBoxBranches")!, 155, 258, 387, 23);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCheckoutRevision_should_match_the_reference_client_geometry_and_text()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormCheckoutRevision form = new(commands);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            AssertBounds(form.FindControl<Grid>("tableLayoutPanel1")!, 12, 12, 457, 66);
            AssertBounds(form.FindControl<Button>("OkCheckout")!, 384, 98, 84, 25);
            GitUI.UserControls.CommitPickerSmallControl commitPicker = form.FindControl<GitUI.UserControls.CommitPickerSmallControl>("commitPickerSmallControl1")!;
            AssertBounds(commitPicker, 145, 15, 321, 26);
            AssertBounds(commitPicker.FindControl<TextBox>("textBoxCommitHash")!, 145, 17, 284, 23);
            AssertBounds(commitPicker.FindControl<Button>("buttonPickCommit")!, 432, 15, 25, 24);
            AssertBounds(form.FindControl<CheckBox>("Force")!, 145, 47, 166, 19);
            form.FindControl<Label>("label2")!.Content.Should().Be("Checkout this _revision");
            form.FindControl<CheckBox>("Force")!.Content.Should().Be("_Force (reset local changes)");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_limit_candidates_select_the_first_and_report_its_size()
    {
        Avalonia.Size reportedSize = default;
        SearchControl<string> search = new(_ => [], size => reportedSize = size);
        IEnumerable<string> candidates = Enumerable.Range(1, 25).Select(index => $"src/File{index:00}.cs");

        Invoke(search, "SearchForCandidates", candidates);

        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
        results.ItemCount.Should().Be(20);
        results.SelectedIndex.Should().Be(0);
        results.IsVisible.Should().BeTrue();
        reportedSize.Width.Should().BeGreaterThanOrEqualTo(300);
    }

    [AvaloniaTest]
    public void SearchWindow_should_round_the_list_to_complete_rows_at_high_DPI()
    {
        using SearchWindow<string> window = new(_ => []);
        window.Show();
        window.SetRenderScaling(1.5);
        Dispatcher.UIThread.RunJobs();
        SearchControl<string> search = window.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
        Invoke(search, "SearchForCandidates", (object)new[] { "src/App.cs" });
        Dispatcher.UIThread.RunJobs();

        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
        Control item = results.ContainerFromIndex(0)!;
        results.Bounds.Height.Should().BeInRange(item.Bounds.Height - 1, item.Bounds.Height + 3);
        window.Bounds.Height.Should().BeLessThan(75);
    }

    [AvaloniaTest]
    public void SearchWindow_should_match_the_reference_one_result_geometry()
    {
        SearchWindow<string> window = new(_ => []);
        window.Show();
        try
        {
            SearchControl<string> search = window.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
            Invoke(search, "SearchForCandidates", (object)new[] { "src/App.cs" });
            Dispatcher.UIThread.RunJobs();

            window.Bounds.Width.Should().BeApproximately(303, 1);
            window.Bounds.Height.Should().BeApproximately(82, 1);
            AssertBounds(window.FindControl<Label>("lblEnterFileName")!, 0, 0, 300, 24);
            AssertBounds(search.FindControl<ListBox>("listBoxSearchResult")!, 0, 47, 300, 32);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task SearchWindow_should_return_only_the_confirmed_keyboard_selection([Values] bool confirm)
    {
        using JoinableTaskContextTestScope context = new();
        using SearchWindow<string> window = new(query => [$"{query}/One.cs", $"{query}/Two.cs"]);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        SearchControl<string> search = window.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
        search.FindControl<TextBox>("txtSearchBox")!.IsFocused.Should().BeTrue();
        window.KeyTextInput("src");
        Dispatcher.UIThread.RunJobs();
        await search.PendingSearch.WaitAsync(TimeSpan.FromSeconds(8));
        window.SelectedItem.Should().Be("src/One.cs");
        window.PressKey(Key.Down, PhysicalKey.ArrowDown);
        window.SelectedItem.Should().Be("src/Two.cs");
        window.PressKey(confirm ? Key.Enter : Key.Escape, confirm ? PhysicalKey.Enter : PhysicalKey.Escape);
        window.IsVisible.Should().BeFalse();
        window.SelectedItem.Should().Be(confirm ? "src/Two.cs" : null);
    }

    [AvaloniaTest]
    public async Task SearchWindow_should_discard_an_in_flight_search_when_closed()
    {
        using JoinableTaskContextTestScope context = new();
        using ManualResetEventSlim releaseSearch = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        TaskCompletionSource searchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? pendingSearch = null;
        SearchWindow<string> window = new(query =>
        {
            searchStarted.TrySetResult();
            releaseSearch.Wait(timeout.Token);
            return [$"{query}/App.cs"];
        });
        try
        {
            window.Show();
            SearchControl<string> search = window.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
            ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;
            search.Text = "source";
            Dispatcher.UIThread.RunJobs();
            pendingSearch = search.PendingSearch;
            await searchStarted.Task.WaitAsync(timeout.Token);

            window.Close();
            releaseSearch.Set();
            await pendingSearch.WaitAsync(timeout.Token);
            results.ItemCount.Should().Be(0);
            results.IsVisible.Should().BeFalse();

            search.Text = "after close";
            Dispatcher.UIThread.RunJobs();
            search.PendingSearch.Should().BeSameAs(pendingSearch);
        }
        finally
        {
            releaseSearch.Set();
            if (pendingSearch is not null)
            {
                await pendingSearch.WaitAsync(timeout.Token);
            }

            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_convert_the_reference_popup_width_from_physical_pixels()
    {
        Avalonia.Size reportedSize = default;
        SearchControl<string> search = new(_ => [], size => reportedSize = size);
        Window host = new() { Width = 325, Height = 91, Content = search };
        host.Show();
        try
        {
            host.SetRenderScaling(1.25);
            Dispatcher.UIThread.RunJobs();
            Invoke(search, "SearchForCandidates", (object)new[] { "src/App.cs" });
            Dispatcher.UIThread.RunJobs();

            reportedSize.Width.Should().BeApproximately(240, 0.01);
            TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;
            Avalonia.Media.Typeface typeface = new(
                searchBox.FontFamily,
                searchBox.FontStyle,
                searchBox.FontWeight,
                searchBox.FontStretch);
            Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(typeface, out Avalonia.Media.GlyphTypeface? glyphTypeface).Should().BeTrue();
            Avalonia.Media.FontMetrics metrics = glyphTypeface!.Metrics;
            double lineHeight = metrics.LineSpacing * searchBox.FontSize / metrics.DesignEmHeight;
            double itemHeight = Math.Max(15 * 1.25, Math.Floor(lineHeight * 1.25)) / 1.25;
            reportedSize.Height.Should().BeApproximately((itemHeight * 2) + (2 / 1.25) + Math.Max(22, searchBox.Bounds.Height), 0.01);
            search.FindControl<ListBox>("listBoxSearchResult")!.Classes.Should().Contain("search-results");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_commit_the_selected_item_and_raise_the_original_event()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        Invoke(search, "SearchForCandidates", (object)new[] { "src/App.cs", "src/Program.cs" });
        bool entered = false;
        search.OnTextEntered += () => entered = true;

        Invoke(search, "ItemSelectedFromList");

        search.Text.Should().Be("src/App.cs");
        entered.Should().BeTrue();
        search.FindControl<ListBox>("listBoxSearchResult")!.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void SearchControl_should_raise_TextChanged_for_user_and_selected_item_text()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        int changeCount = 0;
        search.TextChanged += (_, _) => changeCount++;
        Window host = new() { Content = search };
        host.Show();

        try
        {
            search.Text = "src";
            Dispatcher.UIThread.RunJobs();
            TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;
            searchBox.IsKeyboardFocusWithin.Should().BeTrue();
            Invoke(search, "SearchForCandidates", (object)new[] { "src/App.cs" });
            Invoke(search, "ItemSelectedFromList");
            Dispatcher.UIThread.RunJobs();

            changeCount.Should().Be(2);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_preserve_wraparound_enter_and_escape_keyboard_routes()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        Invoke(search, "SearchForCandidates", (object)new[] { "first", "second", "third" });
        TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;
        ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;

        RaiseKey(searchBox, InputElement.KeyDownEvent, Key.Up);
        results.SelectedIndex.Should().Be(2);
        RaiseKey(searchBox, InputElement.KeyDownEvent, Key.Down);
        results.SelectedIndex.Should().Be(0);

        bool entered = false;
        search.OnTextEntered += () => entered = true;
        RaiseKey(searchBox, InputElement.KeyUpEvent, Key.Enter);
        entered.Should().BeTrue();
        search.Text.Should().Be("first");
        results.IsVisible.Should().BeFalse();

        Invoke(search, "SearchForCandidates", (object)new[] { "first", "second" });
        bool cancelled = false;
        search.OnCancelled += () => cancelled = true;
        RaiseKey(searchBox, InputElement.KeyUpEvent, Key.Escape);
        cancelled.Should().BeTrue();
        results.SelectedItem.Should().BeNull();
        results.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void SearchControl_should_close_results_only_after_focus_leaves_the_search_composite()
    {
        SearchControl<string> search = new(_ => [], _ => { });
        Button outside = new() { Content = "Outside" };
        StackPanel layout = new();
        layout.Children.Add(search);
        layout.Children.Add(outside);
        Window host = new() { Content = layout };
        host.Show();
        try
        {
            Invoke(search, "SearchForCandidates", (object)new[] { "first", "second" });
            TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;
            ListBox results = search.FindControl<ListBox>("listBoxSearchResult")!;

            searchBox.Focus();
            results.Focus();
            Dispatcher.UIThread.RunJobs();
            results.IsVisible.Should().BeTrue();

            outside.Focus();
            Dispatcher.UIThread.RunJobs();
            results.IsVisible.Should().BeFalse();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_use_the_original_branch_search_outline_in_light_and_dark_themes()
    {
        ThemeId originalTheme = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalVisualStyle = AppSettings.UseSystemVisualStyle;
        try
        {
            AppSettings.ThemeVariations = ThemeVariations.None;
            AssertBranchSearchColor(ThemeId.DefaultLight, DrawingColor.LightGray);
            AssertBranchSearchColor(ThemeId.DefaultDark, DrawingColor.FromArgb(59, 59, 59));
        }
        finally
        {
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.ThemeId = originalTheme;
            AppSettings.UseSystemVisualStyle.Value = originalVisualStyle;
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        static void AssertBranchSearchColor(ThemeId theme, DrawingColor expected)
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            using GitUI.LeftPanel.RepoObjectsTree tree = new();
            SearchControl<string> search = tree.GetLogicalDescendants().OfType<SearchControl<string>>().Single();
            using InitializedTestForm host = new() { Content = tree };
            host.Show();
            search.TryFindResource("GitExtensionsTransparentBrush", search.ActualThemeVariant, out object? transparent).Should().BeTrue();
            search.Background.Should().BeSameAs(transparent);
            search.SearchBoxBorderDefaultColor.ToArgb().Should().Be(expected.ToArgb(), "the native branch search uses the theme's invariant color adaptation");
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_resolve_system_colors_before_attachment_and_track_the_host_resource()
    {
        using SearchControl<string> search = new(_ => [], _ => { })
        {
            SearchBoxBorderDefaultColor = System.Drawing.SystemColors.Control,
            SearchBoxBorderFocusedColor = System.Drawing.SystemColors.Control,
            SearchBoxBorderHoveredColor = System.Drawing.SystemColors.Control,
            SearchBoxBorderStyle = WinFormsShims.BorderStyle.FixedSingle,
        };
        Border border = (Border)search.FindControl<TextBox>("txtSearchBox")!.Parent!;
        border.BorderBrush.Should().BeOfType<Avalonia.Media.SolidColorBrush>().Which.Color.Should().Be(
            AvaloniaThemeResources.ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(GitUI.Theming.ThemeModule.Settings, System.Drawing.KnownColor.Control)));

        const string Key = AvaloniaThemeResources.KnownColorPrefix + "ControlBrush";
        Window host = new() { Content = search };
        host.Resources[Key] = Avalonia.Media.Brushes.Red;
        try
        {
            host.Show();
            border.BorderBrush.Should().BeSameAs(Avalonia.Media.Brushes.Red);
            host.Resources[Key] = Avalonia.Media.Brushes.Blue;
            border.BorderBrush.Should().BeSameAs(Avalonia.Media.Brushes.Blue);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void SearchControl_should_apply_the_original_default_and_focused_border_colors(double scale)
    {
        using SearchControl<string> search = new(_ => [], _ => { })
        {
            Height = 23,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            SearchBoxBorderDefaultColor = DrawingColor.Red,
            SearchBoxBorderHoveredColor = DrawingColor.Green,
            SearchBoxBorderFocusedColor = DrawingColor.Blue,
            SearchBoxBorderStyle = WinFormsShims.BorderStyle.FixedSingle,
        };
        Button outside = new() { Content = "Outside" };
        StackPanel layout = new();
        layout.Children.Add(new Border { Height = 26, Child = search });
        layout.Children.Add(outside);
        Window host = new() { Content = layout, Width = 300, Height = 90 };
        host.Show();
        try
        {
            host.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;
            Border border = (Border)searchBox.Parent!;
            border.BorderThickness.Should().Be(new Thickness(1 / scale));
            searchBox.Bounds.Size.Should().Be(border.Bounds.Size);
            searchBox.TranslatePoint(default, border).Should().Be(default(Point));
            (searchBox.Bounds.Height * scale).Should().BeApproximately(
                WinFormsGraphicsTextMeasurer.GetFontHeight(searchBox, scale) + 7, 0.01);

            host.MouseMove(new Point(5, 32));
            searchBox.Focus();
            Dispatcher.UIThread.RunJobs();
            border.BorderBrush.Should().BeOfType<Avalonia.Media.SolidColorBrush>()
                .Which.Color.Should().Be(Avalonia.Media.Colors.Blue);
            AssertPaintedOutline(host, border, SkiaSharp.SKColors.Blue);

            outside.Focus();
            Dispatcher.UIThread.RunJobs();
            border.BorderBrush.Should().BeOfType<Avalonia.Media.SolidColorBrush>()
                .Which.Color.Should().Be(Avalonia.Media.Colors.Red);
            AssertPaintedOutline(host, border, SkiaSharp.SKColors.Red);
            host.MouseMove(new Point(35, 13));
            Dispatcher.UIThread.RunJobs();
            searchBox.IsPointerOver.Should().BeTrue();
            AssertPaintedOutline(host, border, SkiaSharp.SKColors.Green);

            layout.ClipToBounds = true;
            foreach (double inset in new[] { 1.5 / scale, 10.5 / scale })
            {
                layout.Margin = new Thickness(inset, 0, inset, 0);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AssertPaintedOutline(host, border, SkiaSharp.SKColors.Green);
            }
        }
        finally
        {
            host.Close();
        }

        static void AssertPaintedOutline(Window window, Border outline, SkiaSharp.SKColor expected)
        {
            using Avalonia.Media.Imaging.WriteableBitmap frame = window.CaptureRenderedFrame()
                ?? throw new AssertionException("The search field did not render.");
            Point origin = outline.TranslatePoint(default, window)!.Value;
            double left = origin.X * window.RenderScaling;
            double top = origin.Y * window.RenderScaling;
            double right = left + (outline.Bounds.Width * window.RenderScaling);
            double bottom = top + (outline.Bounds.Height * window.RenderScaling);
            foreach (double edge in new[] { left, top, right, bottom })
            {
                edge.Should().BeApproximately(Math.Round(edge), 0.25 + 1e-6);
            }

            Point sample = outline.TranslatePoint(new Point(0, (int)(outline.Bounds.Height / 2)), window)!.Value;
            using MemoryStream encoded = new();
            frame.Save(encoded, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            encoded.Position = 0;
            using SkiaSharp.SKBitmap pixels = SkiaSharp.SKBitmap.Decode(encoded);
            PixelPoint side = new((int)Math.Round(left), (int)Math.Round(sample.Y * window.RenderScaling));
            pixels.GetPixel(side.X, side.Y).Should().Be(expected);
            pixels.GetPixel(side.X + 1, side.Y).Should().NotBe(expected);
            pixels.GetPixel((int)Math.Round(right) - 1, side.Y).Should().Be(expected);
            int center = side.X + (int)(outline.Bounds.Width * window.RenderScaling / 2);
            int panelHeight = (int)Math.Ceiling(26 * window.RenderScaling);
            Enumerable.Range(0, panelHeight).Count(y => pixels.GetPixel(center, y) == expected).Should().Be(2,
                "the centered field must paint one solid pixel on each horizontal edge at {0}–{1}; observed {2}",
                top, bottom, string.Join(", ", Enumerable.Range(0, panelHeight).Select(y => $"{y}={pixels.GetPixel(center, y)}")));
        }
    }

    [AvaloniaTest]
    public void FormCheckoutRevision_should_reject_an_empty_revision_with_the_original_error()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormCheckoutRevision form = new(commands);
        form.Show();
        try
        {
            Button checkout = form.FindControl<Button>("OkCheckout")!;
            checkout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            _messageBoxes.Messages.Should().ContainSingle()
                .Which.Should().Be("Select 1 revision to checkout.");
            _messageBoxes.Captions.Should().ContainSingle()
                .Which.Should().Be("Checkout");
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormCheckoutRevision_should_keep_the_dialog_open_and_retry_a_rejected_checkout()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("checkout-revision-locked-index");
        GitModule module = repository.Module;
        string trackedFile = Path.Combine(module.WorkingDir, "tracked.txt");
        File.WriteAllText(trackedFile, "first revision");
        module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m first").Should().BeTrue();
        ObjectId selected = module.GetCurrentCheckout();
        File.WriteAllText(trackedFile, "current revision");
        module.GitExecutable.RunCommand("commit --quiet -am current").Should().BeTrue();
        ObjectId current = module.GetCurrentCheckout();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormCheckoutRevision>()).Returns(true);
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        using FormCheckoutRevision form = new(commands);
        FormProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess checkoutProgress)
            {
                process = checkoutProgress;
            }
        });
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (process is { IsVisible: true })
            {
                if (process.GetOkButton().IsEnabled)
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= timeout)
                {
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));

        string indexLock = module.ResolveGitInternalPath("index.lock");
        try
        {
            form.Show();
            form.FindControl<GitUI.UserControls.CommitPickerSmallControl>("commitPickerSmallControl1")!
                .SetSelectedCommitHash(selected.ToString());
            Button checkout = form.FindControl<Button>("OkCheckout")!;
            File.WriteAllText(indexLock, string.Empty);

            checkout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            process.Should().NotBeNull();
            process!.ErrorOccurred().Should().BeTrue();
            process.GetOutputString().Should().Contain("index.lock");
            module.GetCurrentCheckout().Should().Be(current);
            File.ReadAllText(trackedFile).Should().Be("current revision");
            scripts.Received(1).RunEventScripts(ScriptEvent.BeforeCheckout, form);
            scripts.DidNotReceive().RunEventScripts(ScriptEvent.AfterCheckout, form);
            commands.DidNotReceive().UpdateSubmodules(form);
            form.IsVisible.Should().BeTrue();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);

            File.Delete(indexLock);
            process = null;
            checkout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            process.Should().NotBeNull();
            process!.ErrorOccurred().Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(selected);
            File.ReadAllText(trackedFile).Should().Be("first revision");
            scripts.Received(2).RunEventScripts(ScriptEvent.BeforeCheckout, form);
            scripts.Received(1).RunEventScripts(ScriptEvent.AfterCheckout, form);
            commands.Received(1).UpdateSubmodules(form);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            File.Delete(indexLock);
            process?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("force-change")]
    [TestCase("replace-repository")]
    [TestCase("repeat")]
    public void FormCheckoutRevision_should_keep_one_request_with_the_original_revision_and_force_choice(string change)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("checkout-revision-modal");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m first").Should().BeTrue();
        ObjectId selected = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty -m current").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        runner.Control.Returns(new Border());
        runner.WhenForAnyArgs(value => value.StartCommand(default!, default!, default!, default!))
            .Do(_ => Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0))));
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);

        using FormCheckoutRevision form = new(commands);
        Button checkout = form.FindControl<Button>("OkCheckout")!;
        CheckBox force = form.FindControl<CheckBox>("Force")!;
        int starts = 0;
        scripts.RunEventScripts(ScriptEvent.BeforeCheckout, form).Returns(_ =>
        {
            starts++;
            if (change == "replace-repository")
            {
                IGitModule replacement = Substitute.For<IGitModule>();
                replacement.WorkingDir.Returns(module.WorkingDir);
                commands.Module.Returns(replacement);
            }

            return true;
        });
        bool inputAttempted = false;
        using IDisposable processOpened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((_, _) =>
        {
            inputAttempted = true;
            form.ClickControl(change == "force-change" ? force : checkout);
        });
        try
        {
            form.Show();
            form.SetRevision(selected.ToString());
            Dispatcher.UIThread.RunJobs();

            form.ClickControl(checkout);

            starts.Should().Be(1);
            bool dispatch = change != "replace-repository";
            inputAttempted.Should().Be(dispatch);
            force.IsChecked.Should().BeFalse();
            runner.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IConsoleCommandRunner.StartCommand))
                .Should().Be(dispatch ? 1 : 0);
            if (dispatch)
            {
                runner.Received(1).StartCommand(Arg.Any<string>(), Commands.Checkout(selected.ToString(), LocalChangesAction.DontChange),
                    module.WorkingDir, Arg.Any<Dictionary<string, string>>());
            }

            scripts.Received(dispatch ? 1 : 0).RunEventScripts(ScriptEvent.AfterCheckout, form);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void SearchControl_should_focus_without_selecting_existing_text()
    {
        SearchControl<string> search = new(_ => [], _ => { }) { Text = "src/App.cs" };
        Window host = new() { Content = search };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox searchBox = search.FindControl<TextBox>("txtSearchBox")!;

            searchBox.IsKeyboardFocusWithin.Should().BeTrue();
            searchBox.SelectionEnd.Should().Be(searchBox.SelectionStart);
        }
        finally
        {
            host.Close();
        }
    }

    [TestCase("app.cs", "src/App.cs", true)]
    [TestCase("APP.CS", "src/App.cs", true)]
    [TestCase("missing", "src/App.cs", false)]
    public void FindFilePredicate_should_match_portable_paths_case_insensitively(string pattern, string candidate, bool expected)
    {
        FindFilePredicateProvider provider = new();

        provider.Get(pattern, "/work/repository")(candidate).Should().Be(expected);
    }

    [Test]
    public void FindFilePredicate_should_strip_an_absolute_working_directory_prefix()
    {
        FindFilePredicateProvider provider = new();

        provider.Get("/work/repository/src", "/work/repository")("src/App.cs").Should().BeTrue();
        provider.Get("/work/repository/src", "/work/repository")("tests/AppTests.cs").Should().BeFalse();
    }

    private static void Invoke(object target, string methodName, params object[] arguments)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{methodName} was not found.");
        method.Invoke(target, arguments);
    }

    private static void RaiseKey(InputElement target, RoutedEvent<KeyEventArgs> routedEvent, Key key)
    {
        target.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = routedEvent,
            Key = key,
        });
    }

    private static void AssertBounds(Control control, double x, double y, double width, double height)
    {
        TopLevel topLevel = TopLevel.GetTopLevel(control)
            ?? throw new InvalidOperationException($"{control.Name} is not attached to its window.");
        Point origin = control.TranslatePoint(default, topLevel)
            ?? throw new InvalidOperationException($"{control.Name} is not attached to its window.");
        origin.X.Should().BeApproximately(x, 1, control.Name);
        origin.Y.Should().BeApproximately(y, 1, control.Name);
        control.Bounds.Width.Should().BeApproximately(width, 1, control.Name);
        control.Bounds.Height.Should().BeApproximately(height, 1, control.Name);
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.GetRefs(Arg.Any<RefsFilter>()).Returns([]);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        return (commands, module);
    }

    private static IGitRef CreateRef(string localName, string objectId)
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.LocalName.Returns(localName);
        gitRef.Guid.Returns(objectId);
        return gitRef;
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!predicate() && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        predicate().Should().BeTrue("the asynchronous navigation operation should complete within five seconds");
    }

    private sealed class StubClipboard : WinFormsShims.IClipboard
    {
        public string Text { get; set; } = string.Empty;

        public bool ContainsText() => !string.IsNullOrEmpty(Text);

        public string GetText() => Text;

        public void SetText(string value)
        {
            Text = value;
        }
    }

    private sealed class RecordingOsShell : WinFormsShims.IOsShell
    {
        public string? Target { get; private set; }

        public WinFormsShims.OsShellLaunchKind? Kind { get; private set; }

        public bool TryLaunch(string target, WinFormsShims.OsShellLaunchKind kind)
        {
            Target = target;
            Kind = kind;
            return true;
        }
    }

    private sealed class RecordingMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public List<string> Captions { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            Captions.Add(caption ?? string.Empty);
            return WinFormsShims.DialogResult.OK;
        }
    }
}
