using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions.Execution;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DiffPatchDialogTests
{
    private StubFolderPicker _folderPicker = null!;
    private StubMessageBoxHost _messageBoxes = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _folderPicker = new StubFolderPicker();
        _messageBoxes = new StubMessageBoxHost();
        WinFormsShims.ShimHost.FolderPicker = _folderPicker;
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
    }

    [AvaloniaTest]
    [TestCase("accepted")]
    [TestCase("blocked edit")]
    [TestCase("closed")]
    public void Apply_patch_folder_picker_should_block_directory_edits_and_cancel_when_closed(string change)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetRebaseDir().Returns(Path.Combine(module.WorkingDir, "rebase-apply") + Path.DirectorySeparatorChar);
        string previousPath = Path.Combine(module.WorkingDir, "previous patch folder");
        string selectedPath = Path.Combine(module.WorkingDir, "picked patch folder");
        using FormApplyPatch form = new(commands);
        form.SetPatchDir(previousPath);
        TextBox directory = form.FindControl<TextBox>("PatchDir")!;
        int requests = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialPath =>
        {
            requests++;
            initialPath.Should().BeNull();
            if (change == "blocked edit")
            {
                form.TypeText(directory, "blocked");
                directory.Text.Should().Be(previousPath);
            }
            else if (change == "closed")
            {
                form.Close();
            }

            return selectedPath;
        });

        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(form.FindControl<Button>("BrowseDir")!);

        requests.Should().Be(1);
        directory.Text.Should().Be(change == "closed" ? previousPath : selectedPath);
    }

    [AvaloniaTest]
    public void FormDiff_should_open_with_focus_in_the_file_list()
    {
        (IGitUICommands commands, _) = CreateCommands();
        ObjectId head = ObjectId.Parse(new string('a', 40));
        using FormDiff form = new(commands, head, head, "BASE", "Compare");
        FileStatusList files = form.FindControl<FileStatusList>("DiffFiles")!;

        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        files.Focused.Should().BeTrue();
    }

    [AvaloniaTest]
    public async Task FormDiff_should_move_focus_to_the_first_file_when_the_diff_loads()
    {
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty --quiet -m base").Should().BeTrue();
        ObjectId first = module.GetCurrentCheckout();
        repository.CreateRepoFile("work.txt", "changed\n");
        module.GitExecutable.RunCommand("add -- work.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m changed").Should().BeTrue();
        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(module);

        using FormDiff form = new(commands, first, module.GetCurrentCheckout(), "BASE", "Compare");
        FileStatusList files = form.FindControl<FileStatusList>("DiffFiles")!;
        form.Show();
        await WaitUntilAsync(() => files.SelectedItem?.Item.Name == "work.txt");
        form.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Control? focused = form.FindFocusedControl();
        (focused is TreeViewItem or ListBoxItem).Should().BeTrue("the selected file should own the native keyboard focus");
        files.FocusedItem.Should().BeSameAs(files.SelectedItem);
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormDiff_Dispose_should_release_the_editor_and_native_window(bool shown, bool closed)
    {
        (IGitUICommands commands, _) = CreateCommands();
        ObjectId head = ObjectId.Parse(new string('a', 40));
        FormDiff form = new(commands, head, head, "BASE", "Compare");
        FileViewer viewer = form.FindControl<FileViewer>("DiffText")!;
        try
        {
            if (shown)
            {
                form.Show();
                Dispatcher.UIThread.RunJobs();
            }

            if (closed)
            {
                form.Close();
            }

            int closingCalls = 0;
            form.Closing += (_, e) =>
            {
                closingCalls++;
                e.Cancel = true;
            };
            IDisposable owned = form;
            owned.Dispose();
            owned.Dispose();

            Func<Task> view = () => viewer.ViewTextAsync("file.txt", "post-disposal");
            await view.Should().ThrowAsync<ObjectDisposedException>();
            form.PlatformImpl.Should().BeNull();
            closingCalls.Should().Be(0);
        }
        finally
        {
            form.PlatformImpl?.Dispose();
        }
    }

    [AvaloniaTest]
    public void FormDiff_should_emit_the_original_file_tree_menu_translation()
    {
        using TranslationTestScope translationScope = new("");
        using FormDiff form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormDiff), "diffShowInFileTreeToolStripMenuItem", "Text", "Show in File tree");
    }

    [AvaloniaTest]
    public void Diff_and_patch_views_should_construct_through_their_designer_boundaries()
    {
        FormDiff diff = new();
        FormCompareToBranch compareToBranch = new();
        FormFormatPatch formatPatch = new();

        diff.FindControl<FileStatusList>("DiffFiles").Should().NotBeNull();
        diff.FindControl<GitUI.Editor.FileViewer>("DiffText").Should().NotBeNull();
        compareToBranch.FindControl<GitUI.UserControls.BranchSelector>("branchSelector").Should().NotBeNull();
        compareToBranch.FindControl<Button>("btnCompare").Should().NotBeNull();
        formatPatch.FindControl<RevisionGridControl>("RevisionGrid").Should().NotBeNull();
        formatPatch.FindControl<TextBox>("OutputPath").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void Diff_and_patch_views_should_render_their_complete_layouts()
    {
        Window[] forms = [new FormDiff(), new FormCompareToBranch(), new FormFormatPatch()];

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
    public void Diff_and_patch_views_should_preserve_source_and_runtime_dimensions_at_96_dpi()
    {
        FormDiff diff = new();
        FormCompareToBranch compareToBranch = new();
        FormFormatPatch formatPatch = new();

        diff.Width.Should().Be(1042);
        diff.Height.Should().Be(685);
        diff.FindControl<Button>("btnSwap")!.Width.Should().Be(22);
        diff.FindControl<Button>("btnAnotherFirstBranch")!.Height.Should().Be(22);

        compareToBranch.Width.Should().Be(434);
        // Runtime AutoSize resolves the Designer's 110-pixel client minimum to 106 pixels.
        compareToBranch.Height.Should().Be(106);
        // The Designer's 60x23 minimum grows through WinForms AutoSize to 66x25 with the runtime font.
        compareToBranch.FindControl<Button>("btnCompare")!.Width.Should().Be(66);
        compareToBranch.FindControl<Button>("btnCompare")!.Height.Should().Be(25);
        compareToBranch.FindControl<Button>("btnCompare")!.Padding.Left.Should().Be(0);

        // The original FormFormatPatch Designer is authored at 120 DPI, so WinForms AutoScale resolves integer 96-DPI dimensions.
        formatPatch.Width.Should().Be(824);
        formatPatch.Height.Should().Be(532);
        formatPatch.MinWidth.Should().Be(446);
        formatPatch.MinHeight.Should().Be(316);
        formatPatch.FindControl<Grid>("tableLayoutPanelForm")!.Margin.Left.Should().Be(0);
        formatPatch.FindControl<Grid>("tableLayoutPanelForm")!.RowSpacing.Should().Be(0);
        formatPatch.FindControl<Grid>("tableLayoutPanelSaveTo")!.Margin.Left.Should().Be(3);
        formatPatch.FindControl<Grid>("tableLayoutPanelSaveTo")!.ColumnSpacing.Should().Be(0);
        formatPatch.FindControl<Label>("lblPatches")!.Padding.Top.Should().Be(5);
        formatPatch.FindControl<TextBox>("OutputPath")!.Height.Should().Be(23);
        formatPatch.FindControl<Button>("Browse")!.Width.Should().Be(64);
        formatPatch.FindControl<Button>("Browse")!.Height.Should().Be(25);
        formatPatch.FindControl<Button>("FormatPatch")!.Width.Should().Be(140);
        formatPatch.FindControl<Button>("FormatPatch")!.Height.Should().Be(25);
        formatPatch.FindControl<Label>("CurrentBranch")!.Margin.Left.Should().Be(3);
    }

    [AvaloniaTest]
    public void Compare_to_branch_should_preserve_the_original_runtime_auto_layout()
    {
        FormCompareToBranch form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            GitUI.UserControls.BranchSelector branchSelector = form.FindControl<GitUI.UserControls.BranchSelector>("branchSelector")!;
            Button compare = form.FindControl<Button>("btnCompare")!;

            branchSelector.Bounds.X.Should().Be(8);
            branchSelector.Bounds.Y.Should().Be(8);
            branchSelector.Bounds.Width.Should().Be(322);
            branchSelector.Bounds.Height.Should().Be(58);
            compare.Bounds.X.Should().Be(352);
            compare.Bounds.Y.Should().Be(78);
            compare.Bounds.Width.Should().Be(66);
            compare.Bounds.Height.Should().Be(25);
            branchSelector.TabIndex.Should().Be(0);
            compare.TabIndex.Should().Be(1);
            branchSelector.FindControl<Label>("label1")!.Bounds.X.Should().Be(12);
            branchSelector.FindControl<Label>("label1")!.Bounds.Width.Should().Be(78);
            branchSelector.FindControl<RadioButton>("LocalBranch")!.TabIndex.Should().Be(0);
            branchSelector.FindControl<RadioButton>("Remotebranch")!.TabIndex.Should().Be(0);
            branchSelector.FindControl<ComboBox>("Branches")!.Padding.Left.Should().Be(0);
            branchSelector.FindControl<ComboBox>("Branches")!.TabIndex.Should().Be(1);
            branchSelector.FindControl<TextBlock>("lbChanges")!.Bounds.Y.Should().Be(35);
            branchSelector.FindControl<TextBlock>("lbChanges")!.TabIndex.Should().Be(30);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Diff_should_preserve_the_original_runtime_auto_layout()
    {
        FormDiff form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Grid settings = form.FindControl<Grid>("settingsLayoutPanel")!;
            GroupBox firstGroup = form.FindControl<GroupBox>("firstCommitGroup")!;
            StackPanel firstPanel = form.FindControl<StackPanel>("firstCommitPanel")!;
            Button swap = form.FindControl<Button>("btnSwap")!;
            StackPanel options = form.FindControl<StackPanel>("diffOptionsPanel")!;
            Grid split = form.FindControl<Grid>("splitContainer1")!;
            FileStatusList files = form.FindControl<FileStatusList>("DiffFiles")!;

            settings.Bounds.X.Should().Be(3, "the settings panel keeps the original left margin");
            settings.Bounds.Y.Should().Be(3, "the settings panel keeps the original top margin");
            settings.Bounds.Height.Should().Be(106);
            firstGroup.Bounds.Height.Should().Be(50);
            form.FindControl<Label>("lblFirstCommit")!.Bounds.Should().Be(new Avalonia.Rect(3, 6, 200, 15));
            form.FindControl<Label>("lblSecondCommit")!.Bounds.Should().Be(new Avalonia.Rect(3, 6, 200, 15));
            form.FindControl<Label>("lblFirstCommit")!.TabIndex.Should().Be(14);
            form.FindControl<Label>("lblSecondCommit")!.TabIndex.Should().Be(1);
            firstPanel.Bounds.X.Should().Be(
                -3,
                "Avalonia's six-DIP content presenter combines with this offset to preserve the original three-DIP group-box inset");
            firstPanel.Bounds.Width.Should().Be(491);
            swap.Bounds.Y.Should().Be(21);
            options.Bounds.X.Should().Be(3, "the options panel keeps the original left margin");
            options.Bounds.Y.Should().Be(53);
            double optionsWidth = Math.Max(413, options.Children.Sum(option => option.DesiredSize.Width));
            options.Bounds.Width.Should().BeApproximately(optionsWidth, 0.00001,
                "the source options row grows to its measured children while keeping its minimum allocation");
            options.Bounds.Height.Should().Be(25);
            split.Bounds.X.Should().Be(3, "the split panel keeps the original left margin");
            split.Bounds.Y.Should().Be(115);
            split.Bounds.Bottom.Should().Be(form.ClientSize.Height - split.Margin.Bottom,
                "the original split container docks to the remaining client area");
            split.Margin.Top.Should().Be(3, "the split panel records the original table-layout margin");
            files.Bounds.Width.Should().Be(345);
            files.Bounds.Height.Should().Be(split.Bounds.Height);
            files.TabIndex.Should().Be(0);
            form.FindControl<Button>("btnAnotherFirstBranch")!.TabIndex.Should().Be(7);
            form.FindControl<Button>("btnAnotherFirstCommit")!.TabIndex.Should().Be(10);
            form.FindControl<Button>("btnAnotherSecondBranch")!.TabIndex.Should().Be(16);
            form.FindControl<Button>("btnAnotherSecondCommit")!.TabIndex.Should().Be(17);
            swap.TabIndex.Should().Be(6);
            form.FindControl<CheckBox>("ckCompareToMergeBase")!.TabIndex.Should().Be(9);
            form.FindControl<Button>("btnCompareDirectoriesWithDiffTool")!.TabIndex.Should().Be(10);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Diff_options_should_grow_to_fit_their_runtime_captions()
    {
        using FormDiff form = new() { Width = 1400 };
        CheckBox compare = form.FindControl<CheckBox>("ckCompareToMergeBase")!;
        Button diffTool = form.FindControl<Button>("btnCompareDirectoriesWithDiffTool")!;
        StackPanel options = form.FindControl<StackPanel>("diffOptionsPanel")!;
        compare.Content = "Compare to merge _base (e2b0f629)";
        compare.FontSize = 16;
        diffTool.FontSize = 16;

        form.Show();
        form.SetRenderScaling(1.5);
        form.UpdateLayout();

        foreach (ContentControl option in new ContentControl[] { compare, diffTool })
        {
            AccessText caption = option.GetVisualDescendants().OfType<AccessText>().Single();
            string text = ((string)option.Content!).Replace("_", string.Empty, StringComparison.Ordinal);
            FormattedText expected = new(text, System.Globalization.CultureInfo.CurrentUICulture, caption.FlowDirection,
                new Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight), caption.FontSize, foreground: null);
            double captionX = caption.TranslatePoint(default, option)!.Value.X;
            (option.Bounds.Width - captionX).Should().BeGreaterThanOrEqualTo(expected.Width,
                "the source autosized option keeps its full caption in the control");
        }

        options.Bounds.Width.Should().BeGreaterThanOrEqualTo(diffTool.Bounds.Right);
    }

    [AvaloniaTest]
    public void Diff_commit_labels_should_preserve_integer_flow_centering_after_resize()
    {
        FormDiff form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            (string Panel, string Group, string Label)[] controls =
            [
                ("firstCommitPanel", "firstCommitGroup", "lblFirstCommit"),
                ("secondCommitPanel", "secondCommitGroup", "lblSecondCommit"),
            ];
            foreach ((string panelName, string groupName, string labelName) in controls)
            {
                StackPanel panel = form.FindControl<StackPanel>(panelName)!;
                GroupBox group = form.FindControl<GroupBox>(groupName)!;
                Label label = form.FindControl<Label>(labelName)!;
                double originalPanelHeight = panel.Height;
                double originalGroupHeight = group.Height;
                Avalonia.Rect originalLabelBounds = label.Bounds;
                group.Height = originalGroupHeight + 1;
                panel.Height = originalPanelHeight + 1;
                Dispatcher.UIThread.RunJobs();

                panel.Bounds.Height.Should().Be(originalPanelHeight + 1);
                label.Bounds.Y.Should().Be((int)(panel.Bounds.Height - label.Bounds.Height) / 2);
                Avalonia.Rect resizedLabelBounds = label.Bounds;
                Dispatcher.UIThread.RunJobs();
                label.Bounds.Should().Be(resizedLabelBounds);

                panel.Height = originalPanelHeight;
                group.Height = originalGroupHeight;
                Dispatcher.UIThread.RunJobs();
                label.Bounds.Should().Be(originalLabelBounds);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Format_patch_should_preserve_the_original_runtime_table_layout()
    {
        FormFormatPatch form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Grid root = form.FindControl<Grid>("tableLayoutPanelForm")!;
            Grid saveTo = form.FindControl<Grid>("tableLayoutPanelSaveTo")!;
            Label patches = form.FindControl<Label>("lblPatches")!;
            TextBox output = form.FindControl<TextBox>("OutputPath")!;
            Button browse = form.FindControl<Button>("Browse")!;
            RevisionGridControl revisions = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            StackPanel branch = form.FindControl<StackPanel>("flowLayoutPanelBranch")!;
            Button create = form.FindControl<Button>("FormatPatch")!;

            output.IsKeyboardFocusWithin.Should().BeTrue();
            revisions.CanFocusRevisionGridWhenShown!().Should().BeFalse();
            root.Bounds.Should().Be(new Avalonia.Rect(0, 0, 824, 532));
            saveTo.Bounds.Should().Be(new Avalonia.Rect(3, 3, 818, 28));
            patches.Bounds.Should().Be(new Avalonia.Rect(3, 0, 40, 20));
            output.Bounds.Should().Be(new Avalonia.Rect(49, 3, 696, 23));
            browse.Bounds.Should().Be(new Avalonia.Rect(751, 3, 64, 25));
            revisions.Bounds.Should().Be(new Avalonia.Rect(3, 37, 818, 456));
            branch.Bounds.Should().Be(new Avalonia.Rect(3, 499, 672, 30));
            create.Bounds.Should().Be(new Avalonia.Rect(681, 504, 140, 25));
            browse.HorizontalContentAlignment.Should().Be(Avalonia.Layout.HorizontalAlignment.Center);
            create.HorizontalContentAlignment.Should().Be(Avalonia.Layout.HorizontalAlignment.Center);
            Label selectedBranch = form.FindControl<Label>("SelectedBranch")!;
            Label currentBranch = form.FindControl<Label>("CurrentBranch")!;
            selectedBranch.Bounds.X.Should().Be(3);
            selectedBranch.Bounds.Y.Should().Be(0);
            currentBranch.Bounds.X.Should().Be(selectedBranch.Bounds.Right + 6);
            currentBranch.Bounds.Y.Should().Be(0);
            double originalWidth = selectedBranch.Bounds.Width;
            double originalHeight = selectedBranch.Bounds.Height;
            selectedBranch.Content = "Current branch: releases/maintenance-and-security";
            selectedBranch.FontSize += 3;
            form.UpdateLayout();
            selectedBranch.Bounds.Width.Should().BeGreaterThan(originalWidth);
            selectedBranch.Bounds.Height.Should().BeGreaterThan(originalHeight);
            currentBranch.Bounds.X.Should().Be(selectedBranch.Bounds.Right + 6);
            output.TabIndex.Should().Be(1);
            browse.TabIndex.Should().Be(2);
            revisions.TabIndex.Should().Be(1);
            branch.TabIndex.Should().Be(2);
            selectedBranch.TabIndex.Should().Be(0);
            currentBranch.TabIndex.Should().Be(1);
            create.TabIndex.Should().Be(3);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Diff_designer_instance_should_ignore_runtime_only_merge_base_changes()
    {
        FormDiff form = new();
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        Action toggle = () => accessor.CompareToMergeBase.IsChecked = true;

        toggle.Should().NotThrow();
    }

    [AvaloniaTest]
    public void Compare_to_branch_should_accept_the_selected_branch()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormCompareToBranch form = new(commands, ObjectId.Parse("2222222222222222222222222222222222222222"));
        WorkflowViewTestSupport.CompareAccessor accessor = form.GetTestAccessor();
        accessor.BranchSelector.GetTestAccessor().Branches.Text = "feature/parity";

        accessor.Compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        form.BranchName.Should().Be("feature/parity");
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    public void Compare_to_branch_should_reject_an_empty_selection()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormCompareToBranch form = new(commands, ObjectId.Parse("2222222222222222222222222222222222222222"));
        WorkflowViewTestSupport.CompareAccessor accessor = form.GetTestAccessor();
        accessor.BranchSelector.GetTestAccessor().Branches.Text = "   ";

        accessor.Compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        form.BranchName.Should().BeNull();
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Compare_to_branch_should_count_against_the_requested_commit(bool useCurrentCheckout)
    {
        ObjectId selectedCommit = ObjectId.Parse("2222222222222222222222222222222222222222");
        ObjectId currentCheckout = ObjectId.Parse("3333333333333333333333333333333333333333");
        ObjectId expectedCommit = useCurrentCheckout ? currentCheckout : selectedCommit;
        IGitRef remoteBranch = Substitute.For<IGitRef>();
        remoteBranch.Name.Returns("origin/main");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetRefs(RefsFilter.Remotes).Returns([remoteBranch]);
        module.GetCurrentCheckout().Returns(currentCheckout);
        module.GetCommitCountString(expectedCommit, "refs/remotes/origin/main").Returns("1 ahead, 2 behind");
        FormCompareToBranch form = new(commands, useCurrentCheckout ? default : selectedCommit);
        WorkflowViewTestSupport.CompareAccessor accessor = form.GetTestAccessor();

        accessor.BranchSelector.GetTestAccessor().Branches.SelectedItem = "origin/main";
        await WaitUntilAsync(() => accessor.BranchSelector.GetTestAccessor().Changes.Text == "1 ahead, 2 behind");

        module.Received(1).GetCommitCountString(expectedCommit, "refs/remotes/origin/main");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Compare_to_branch_should_ignore_a_commit_count_for_an_older_selection(bool switchToLocalBranches)
    {
        ObjectId selectedCommit = ObjectId.Parse("2222222222222222222222222222222222222222");
        IGitRef slowBranch = Substitute.For<IGitRef>();
        slowBranch.Name.Returns("origin/slow");
        IGitRef latestBranch = Substitute.For<IGitRef>();
        latestBranch.Name.Returns("origin/latest");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetRefs(RefsFilter.Remotes).Returns([slowBranch, latestBranch]);
        module.GetRefs(RefsFilter.Heads).Returns([]);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using ManualResetEventSlim releaseSlow = new();
        TaskCompletionSource<bool> slowStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource slowReplied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.GetCommitCountString(selectedCommit, "refs/remotes/origin/slow").Returns(_ =>
        {
            bool isOnUiThread = Dispatcher.UIThread.CheckAccess();
            slowStarted.TrySetResult(isOnUiThread);
            if (!isOnUiThread)
            {
                releaseSlow.Wait(deadline.Token);
            }

            slowReplied.TrySetResult();
            return "old count";
        });
        module.GetCommitCountString(selectedCommit, "refs/remotes/origin/latest").Returns("new count");

        using FormCompareToBranch form = new(commands, selectedCommit);
        WorkflowViewTestSupport.CompareAccessor accessor = form.GetTestAccessor();
        SmallControlTestSupport.BranchSelectorAccessor selector = accessor.BranchSelector.GetTestAccessor();
        try
        {
            form.Show();
            selector.Branches.SelectedItem = "origin/slow";
            (await slowStarted.Task.WaitAsync(deadline.Token)).Should().BeFalse("Git should count revisions without blocking branch selection");
            if (switchToLocalBranches)
            {
                accessor.BranchSelector.FindControl<RadioButton>("LocalBranch")!.IsChecked = true;
                selector.Branches.Items.Should().BeEmpty();
                selector.Changes.Text.Should().BeEmpty();
            }
            else
            {
                selector.Branches.SelectedItem = "origin/latest";
                await WaitUntilAsync(() => selector.Changes.Text == "new count");
            }

            releaseSlow.Set();
            await slowReplied.Task.WaitAsync(deadline.Token);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);

            selector.Changes.Text.Should().Be(switchToLocalBranches ? string.Empty : "new count");
        }
        finally
        {
            releaseSlow.Set();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("repository")]
    [TestCase("comparison")]
    [TestCase("closed")]
    public async Task Compare_to_branch_should_ignore_counts_for_an_obsolete_owner_or_revision(string change)
    {
        ObjectId selection = ObjectId.Parse("2222222222222222222222222222222222222222");
        ObjectId replacement = ObjectId.Parse("3333333333333333333333333333333333333333");
        IGitRef branch = Substitute.For<IGitRef>();
        branch.Name.Returns("origin/unchanged");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetRefs(RefsFilter.Remotes).Returns([branch]);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        using ManualResetEventSlim release = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.GetCommitCountString(selection, "refs/remotes/origin/unchanged").Returns(_ =>
        {
            started.TrySetResult();
            release.Wait(deadline.Token);
            return "obsolete count";
        });
        using FormCompareToBranch form = new(commands, selection);
        BranchSelector branchSelector = form.GetTestAccessor().BranchSelector;
        SmallControlTestSupport.BranchSelectorAccessor controls = branchSelector.GetTestAccessor();
        form.Show();
        try
        {
            controls.Branches.SelectedItem = "origin/unchanged";
            await started.Task.WaitAsync(deadline.Token);
            switch (change)
            {
                case "repository":
                    commands.Module.Returns(Substitute.For<IGitModule>());
                    break;
                case "comparison":
                    branchSelector.CommitToCompare = replacement;
                    break;
                case "closed":
                    form.Close();
                    break;
            }

            release.Set();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);

            controls.Changes.Text.Should().BeEmpty();
        }
        finally
        {
            release.Set();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormDiff_should_keep_both_panes_docked_as_the_window_and_splitter_move()
    {
        using FormDiff form = new() { Width = 1400, Height = 900 };
        Grid split = form.FindControl<Grid>("splitContainer1")!;
        FileStatusList files = form.GetDiffTestAccessor().DiffFiles;
        FileViewer diff = form.GetDiffTestAccessor().DiffText;
        GridSplitter divider = split.Children.OfType<GridSplitter>().Single();
        form.Show();
        try
        {
            AssertDocked();
            double wideList = files.Bounds.Width;
            form.Width = 1000;
            form.Height = 585;
            AssertDocked();
            files.Bounds.Width.Should().BeLessThan(wideList);
            files.Bounds.Width.Should().BeApproximately((split.Bounds.Width - divider.Bounds.Width) * 345 / 1032, 1);

            double narrowList = files.Bounds.Width;
            Point start = divider.TranslatePoint(new Rect(divider.Bounds.Size).Center, form)!.Value;
            Point end = start + new Vector(55, 0);
            form.MouseMove(start);
            form.MouseDown(start, MouseButton.Left);
            form.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
            form.MouseUp(end, MouseButton.Left);
            AssertDocked();
            files.Bounds.Width.Should().BeApproximately(narrowList + 55, 1);
        }
        finally
        {
            form.Close();
        }

        void AssertDocked()
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Point top = split.TranslatePoint(default, form)!.Value;
            (top.Y + split.Bounds.Height).Should().Be(form.ClientSize.Height - 3);
            files.Bounds.Height.Should().Be(split.Bounds.Height);
            diff.Bounds.Height.Should().Be(split.Bounds.Height);
            (files.Bounds.Width + divider.Bounds.Width + diff.Bounds.Width).Should().Be(split.Bounds.Width);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormDiff_should_preserve_its_source_line_number_preference_and_inset(bool dark)
    {
        using FormDiff form = new() { RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        form.Resources["GitExtensionsWindowBackgroundBrush"] = new SolidColorBrush(Colors.Magenta);
        FileViewer viewer = form.GetDiffTestAccessor().DiffText;
        FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
        try
        {
            form.Show();
            await viewer.ViewTextAsync(fileName: null, text: "No differences");
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            using AssertionScope assertions = new();
            viewer.ShowLineNumbers.Should().BeFalse();
            viewer.TextEditor.ShowLineNumbers.Should().BeFalse("plain text keeps FormDiff's explicit preference");
            editor.Padding.Left.Should().Be(5);
            viewer.TextEditor.TranslatePoint(default, editor)!.Value.X.Should().Be(5);
            form.TryFindResource("GitExtensionsNativeTreeDefaultBackgroundBrush", form.ActualThemeVariant, out object? background)
                .Should().BeTrue();
            Color? expectedBackground = (background as ISolidColorBrush)?.Color;
            expectedBackground.Should().NotBeNull();
            ((editor.Background as ISolidColorBrush)?.Color).Should().Be(expectedBackground);

            viewer.ViewPatch("@@ -5,2 +11,2 @@\n-old\n+new\n context\n");
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            viewer.TextEditor.ShowLineNumbers.Should().BeFalse();
            viewer.TextEditor.TextArea.LeftMargins.OfType<DiffViewerLineNumberControl>()
                .Should().ContainSingle(gutter => gutter.IsVisible, "patches use the separate diff line numbers");
            viewer.TextEditor.TranslatePoint(default, editor)!.Value.X.Should().Be(5);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Diff_should_resolve_and_offer_the_original_merge_base()
    {
        ObjectId parent = ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);
        module.GetMergeBase(parent, head).Returns(parent);

        FormDiff form = new(commands, parent, head, "HEAD~1", "HEAD");
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        using FormDiff designer = new();
        ITranslation translation = Substitute.For<ITranslation>();
        designer.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(nameof(FormDiff), "_ckCompareToMergeBase", "Text", "Compare to merge &base");
        translation.DidNotReceive().AddTranslationItem(nameof(FormDiff), "ckCompareToMergeBase", "Text", Arg.Any<string>());
        accessor.CompareToMergeBase.IsEnabled.Should().BeTrue();
        accessor.CompareToMergeBase.Content.Should().Be($"Compare to merge _base ({parent.ToShortString()})");
        Avalonia.Controls.ToolTip.GetTip(form.FindControl<Button>("btnAnotherFirstBranch")!).Should().Be("Select another branch");
        Avalonia.Controls.ToolTip.GetTip(form.FindControl<Button>("btnAnotherSecondBranch")!).Should().Be("Select another branch");
        Avalonia.Controls.ToolTip.GetTip(form.FindControl<Button>("btnAnotherFirstCommit")!).Should().Be("Select another commit");
        Avalonia.Controls.ToolTip.GetTip(form.FindControl<Button>("btnAnotherSecondCommit")!).Should().Be("Select another commit");
        Avalonia.Controls.ToolTip.GetTip(accessor.Swap).Should().Be("Swap BASE and Compare commits");
    }

    [AvaloniaTest]
    public void Diff_should_disable_merge_base_when_the_revisions_are_identical()
    {
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);

        FormDiff form = new(commands, head, head, "HEAD", "HEAD");
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        accessor.CompareToMergeBase.IsEnabled.Should().BeFalse();
        module.DidNotReceiveWithAnyArgs().GetMergeBase(default, default);
    }

    [AvaloniaTest]
    public void Diff_should_use_the_merge_base_for_directory_diff_when_selected()
    {
        ObjectId first = ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ObjectId second = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        ObjectId mergeBase = ObjectId.Parse("cccccccccccccccccccccccccccccccccccccccc");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(second);
        module.GetMergeBase(first, second).Returns(mergeBase);
        FormDiff form = new(commands, first, second, "main~1", "main");
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        accessor.CompareToMergeBase.IsChecked = true;
        accessor.CompareDirectories.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        module.Received(1).OpenWithDifftoolDirDiff(mergeBase.ToString(), second.ToString(), customTool: null);
    }

    [AvaloniaTest]
    public void Diff_should_disable_directory_diff_from_the_worktree()
    {
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);
        FormDiff form = new(commands, ObjectId.WorkTreeId, head, "Working directory", "HEAD");
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        Invoke(form, "PopulateDiffFiles");

        accessor.CompareDirectories.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Diff_should_swap_the_original_revision_order_and_directory_diff_arguments()
    {
        ObjectId parent = ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);
        module.GetMergeBase(parent, head).Returns(parent);
        FormDiff form = new(commands, parent, head, "HEAD~1", "HEAD");
        WorkflowViewTestSupport.DiffAccessor accessor = form.GetDiffTestAccessor();

        accessor.Swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        accessor.CompareDirectories.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        accessor.FirstCommit.Content.Should().Be("HEAD");
        accessor.SecondCommit.Content.Should().Be("HEAD~1");
        module.Received(1).OpenWithDifftoolDirDiff(head.ToString(), parent.ToString(), customTool: null);
    }

    [AvaloniaTest]
    [TestCase(true, "accepted")]
    [TestCase(false, "accepted")]
    [TestCase(true, "blocked swap")]
    [TestCase(false, "blocked swap")]
    [TestCase(true, "closed")]
    [TestCase(false, "closed")]
    public void Diff_should_block_swapping_sides_while_choosing_a_revision(bool chooseBranch, string change)
    {
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty --quiet -m first").Should().BeTrue();
        ObjectId first = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty --quiet -m second").Should().BeTrue();
        ObjectId second = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("branch picker-result").Should().BeTrue();
        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(module);
        using FormDiff form = new(commands, first, second, "BASE", "Compare");
        Exception? pickerFailure = null;
        int accepted = 0;
        using IDisposable branchPicker = Window.WindowOpenedEvent.AddClassHandler<FormCompareToBranch>((dialog, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                WorkflowViewTestSupport.CompareAccessor picker = dialog.GetTestAccessor();
                picker.BranchSelector.GetTestAccessor().Branches.Text = "picker-result";
                Accept(() => picker.Compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }));
        using IDisposable commitPicker = Window.WindowOpenedEvent.AddClassHandler<FormChooseCommit>((dialog, _) =>
            dialog.InvokeAndForget(async () =>
            {
                try
                {
                    await WaitUntilAsync(() => dialog.SelectedRevision?.ObjectId == first);
                    Accept(() => dialog.FindControl<Button>("btnOK")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                }
                catch (Exception ex)
                {
                    pickerFailure = ex;
                    dialog.Close();
                }
            }));

        form.Show();
        try
        {
            Button button = form.FindControl<Button>(chooseBranch ? "btnAnotherFirstBranch" : "btnAnotherFirstCommit")!;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            pickerFailure.Should().BeNull();
            bool chose = change != "closed";
            accepted.Should().Be(chose ? 1 : 0);
            form.GetTestAccessor().FirstId.Should().Be(chose && chooseBranch ? second : first);
            form.GetTestAccessor().SecondId.Should().Be(second);
            if (chose)
            {
                form.FindControl<Label>("lblFirstCommit")!.Content.Should().Be(chooseBranch ? "picker-result" : "first");
            }
        }
        finally
        {
            form.Close();
        }

        void Accept(Action click)
        {
            if (change == "closed")
            {
                form.Close();
                return;
            }

            if (change == "blocked swap")
            {
                form.ClickControl(form.FindControl<Button>("btnSwap")!);
            }

            accepted++;
            click();
        }
    }

    [AvaloniaTest]
    public async Task Diff_should_cancel_an_obsolete_file_population_when_restarted()
    {
        ObjectId parent = ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);
        module.GetMergeBase(parent, head).Returns(parent);
        CancellationToken firstToken = default;
        ManualResetEventSlim firstCallStarted = new();
        int callCount = 0;
        module.GetDiffFilesWithSubmodulesStatus(
                Arg.Any<ObjectId>(),
                Arg.Any<ObjectId>(),
                Arg.Any<ObjectId>(),
                Arg.Any<bool>(),
                Arg.Any<UntrackedFilesMode>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                CancellationToken token = callInfo.ArgAt<CancellationToken>(5);
                if (Interlocked.Increment(ref callCount) == 1)
                {
                    firstToken = token;
                    firstCallStarted.Set();
                    token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    token.ThrowIfCancellationRequested();
                }

                return [];
            });
        FormDiff form = new(commands, parent, head, "HEAD~1", "HEAD");

        Invoke(form, "PopulateDiffFiles");
        await WaitUntilAsync(() => firstCallStarted.IsSet);
        Invoke(form, "PopulateDiffFiles");
        await WaitUntilAsync(() => firstToken.IsCancellationRequested && Volatile.Read(ref callCount) >= 2);

        firstToken.IsCancellationRequested.Should().BeTrue();
        form.Close();
    }

    [AvaloniaTest]
    public async Task Diff_should_cancel_file_population_when_closed()
    {
        ObjectId parent = ObjectId.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ObjectId head = ObjectId.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(head);
        module.GetMergeBase(parent, head).Returns(parent);
        CancellationToken populationToken = default;
        ManualResetEventSlim callStarted = new();
        module.GetDiffFilesWithSubmodulesStatus(
                Arg.Any<ObjectId>(),
                Arg.Any<ObjectId>(),
                Arg.Any<ObjectId>(),
                Arg.Any<bool>(),
                Arg.Any<UntrackedFilesMode>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                populationToken = callInfo.ArgAt<CancellationToken>(5);
                callStarted.Set();
                populationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                populationToken.ThrowIfCancellationRequested();
                return [];
            });
        FormDiff form = new(commands, parent, head, "HEAD~1", "HEAD");
        form.Show();

        await WaitUntilAsync(() => callStarted.IsSet);
        form.Close();
        await WaitUntilAsync(() => populationToken.IsCancellationRequested);

        populationToken.IsCancellationRequested.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Format_patch_should_create_the_selected_single_revision_range()
    {
        ObjectId parent = ObjectId.Parse("1111111111111111111111111111111111111111");
        ObjectId head = ObjectId.Parse("2222222222222222222222222222222222222222");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        string outputPath = Path.GetTempPath();
        module.FormatPatch(parent.ToString(), head.ToString(), outputPath).Returns("0001-parity.patch");
        GitRevision revision = new(head) { ParentIds = [parent], Subject = "Port format patch" };
        FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        accessor.OutputPath.Text = outputPath;
        accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions([revision]);
        accessor.RevisionGrid._gridView.SelectedItem = revision;

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.Received(1).FormatPatch(parent.ToString(), head.ToString(), outputPath);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("0001-parity.patch");
        _messageBoxes.Requests.Should().ContainSingle().Which.Should().Match<MessageRequest>(
            request => ReferenceEquals(request.Owner, form)
                       && request.Caption == "Patch result"
                       && request.Icon == WinFormsShims.MessageBoxIcon.Information);
    }

    [AvaloniaTest]
    public void Format_patch_should_reject_an_empty_output_path()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        FormFormatPatch form = new(commands);

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.DidNotReceiveWithAnyArgs().FormatPatch(default!, default!, default!);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("You need to enter an output path.");
        _messageBoxes.Requests.Should().ContainSingle().Which.Caption.Should().Be("Error");
    }

    [AvaloniaTest]
    public void Format_patch_should_use_the_selected_folder_and_preserve_a_cancelled_selection()
    {
        (IGitUICommands commands, _) = CreateCommands();
        FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        accessor.OutputPath.Text = "existing";

        _folderPicker.Result = null;
        accessor.Browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        accessor.OutputPath.Text.Should().Be("existing");

        _folderPicker.Result = Path.GetTempPath();
        accessor.Browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        accessor.OutputPath.Text.Should().Be(Path.GetTempPath());
        _folderPicker.Owners.Should().OnlyContain(owner => ReferenceEquals(owner, form));
    }

    [AvaloniaTest]
    [TestCase("blocked edit")]
    [TestCase("closed")]
    public void Format_patch_picker_should_block_output_edits_and_cancel_when_closed(string change)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(repository.Module);
        string previousPath = Directory.CreateDirectory(Path.Combine(repository.TemporaryPath, "previous")).FullName;
        string selectedPath = Directory.CreateDirectory(Path.Combine(repository.TemporaryPath, "late reply")).FullName;
        using FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        int requests = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialPath =>
        {
            requests++;
            initialPath.Should().BeNull();
            if (change == "blocked edit")
            {
                form.TypeText(accessor.OutputPath, "blocked");
                accessor.OutputPath.Text.Should().Be(previousPath);
            }
            else
            {
                form.Close();
            }

            return selectedPath;
        });
        form.Show();
        accessor.OutputPath.Text = previousPath;
        AppSettings.LastFormatPatchDir.Value.Should().Be(previousPath);
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(accessor.Browse);
        Dispatcher.UIThread.RunJobs();

        requests.Should().Be(1);
        string expected = change == "closed" ? previousPath : selectedPath;
        accessor.OutputPath.Text.Should().Be(expected);
        AppSettings.LastFormatPatchDir.Value.Should().Be(expected);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Format_patch_should_suggest_and_append_only_matching_directories()
    {
        using AppSettingsTestScope settings = new();
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("GitExtensions.FormatPatch-");
        try
        {
            string first = temporary.CreateSubdirectory("patch-one").FullName;
            string second = temporary.CreateSubdirectory("patch-two").FullName;
            File.WriteAllText(Path.Combine(temporary.FullName, "patch.txt"), string.Empty);
            using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
            repository.CreateRepoFile("work.txt", "initial file\n");
            repository.Module.GitExecutable.RunCommand("add -- work.txt").Should().BeTrue();
            repository.Module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
            (IGitUICommands commands, _) = CreateCommands();
            commands.Module.Returns(repository.Module);
            using FormFormatPatch form = new(commands);
            form.Show();
            Dispatcher.UIThread.RunJobs();
            TextBox output = form.FindControl<TextBox>("OutputPath")!;
            output.Focus().Should().BeTrue();
            output.SelectAll();
            string prefix = Path.Combine(temporary.FullName, "patch");
            form.KeyTextInput(prefix);

            Popup popup = output.GetLogicalDescendants().OfType<Popup>().Single();
            Stopwatch timeout = Stopwatch.StartNew();
            while (!popup.IsOpen && timeout.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(10);
            }

            popup.IsOpen.Should().BeTrue();
            popup.Child.Should().BeOfType<ListBox>().Which.Items.Cast<string>().Should().Equal(first, second);
            output.Text.Should().Be(first);
            (output.SelectionStart, output.SelectionEnd).Should().Be((prefix.Length, first.Length));

            form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            output.Text.Should().Be(first);
            form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            output.Text.Should().Be(second);
            form.PressKey(Key.Enter, PhysicalKey.Enter);
            output.Text.Should().Be(second);
            popup.IsOpen.Should().BeFalse();
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            TestDirectory.Delete(temporary.FullName);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Format_patch_input_should_export_the_selected_range_and_remember_its_folder_on_reopen()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        GitModule module = repository.Module;
        repository.CreateRepoFile("work.txt", "base\n");
        module.GitExecutable.RunCommand("add -- work.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m base").Should().BeTrue();
        repository.CreateRepoFile("work.txt", "first\n");
        module.GitExecutable.RunCommand("commit --quiet -am first").Should().BeTrue();
        ObjectId first = module.GetCurrentCheckout();
        repository.CreateRepoFile("work.txt", "second\n");
        module.GitExecutable.RunCommand("commit --quiet -am second").Should().BeTrue();
        ObjectId second = module.GetCurrentCheckout();
        string previous = Directory.CreateDirectory(Path.Combine(repository.TemporaryPath, "previous")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(repository.TemporaryPath, "patch destination")).FullName;
        AppSettings.LastFormatPatchDir.Value = previous;
        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(module);

        using (FormFormatPatch form = new(commands) { Width = 950, Height = 560 })
        {
            using IDisposable boxes = DialogTestSupport.UseNativeMessageBoxes();
            int prompts = 0;
            using IDisposable approval = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                try
                {
                    prompts++;
                    dialog.Owner.Should().BeSameAs(form);
                    dialog.Title.Should().Be("Patch result");
                    Button ok = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"));
                    dialog.ClickControl(ok);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
            int requests = 0;
            using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, _ => ++requests == 1 ? null : destination);
            form.Show();
            try
            {
                DialogTestSupport.FormatPatchAccessor controls = form.GetTestAccessor();
                ListBox grid = controls.RevisionGrid._gridView;
                Stopwatch stopwatch = Stopwatch.StartNew();
                while ((grid.ItemCount < 3 || grid.ContainerFromIndex(0) is null) && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                grid.ItemCount.Should().BeGreaterThanOrEqualTo(3);
                controls.OutputPath.Text.Should().Be(previous);
                form.ClickControl(controls.OutputPath);
                form.PressKey(Key.Tab, PhysicalKey.Tab);
                controls.Browse.IsFocused.Should().BeTrue();
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                controls.OutputPath.Text.Should().Be(previous);
                form.ClickControl(controls.Browse);
                controls.OutputPath.Text.Should().Be(destination);
                requests.Should().Be(2);

                GitRevision latest = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == second);
                GitRevision prior = grid.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == first);
                form.ClickControl(grid.ContainerFromItem(latest)!);
                Control row = grid.ContainerFromItem(prior)!;
                Point hit = row.TranslatePoint(new Rect(row.Bounds.Size).Center, form)!.Value;
                form.MouseDown(hit, MouseButton.Left, RawInputModifiers.Control);
                form.MouseUp(hit, MouseButton.Left, RawInputModifiers.Control);
                controls.RevisionGrid.GetSelectedRevisions().Select(revision => revision.ObjectId).Should().BeEquivalentTo(new[] { first, second });
                for (int step = 0; step < 12 && !controls.FormatPatch.IsFocused; step++)
                {
                    form.PressKey(Key.Tab, PhysicalKey.Tab);
                }

                controls.FormatPatch.IsFocused.Should().BeTrue();
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                prompts.Should().Be(1);
                form.IsVisible.Should().BeFalse();
            }
            finally
            {
                form.Close();
            }
        }

        string[] patches = Directory.GetFiles(destination, "*.patch").Order(StringComparer.Ordinal).ToArray();
        patches.Select(Path.GetFileName).Should().Equal("0001-first.patch", "0002-second.patch");
        File.ReadAllText(patches[0]).Should().StartWith($"From {first} ").And.Contain("+first");
        File.ReadAllText(patches[1]).Should().StartWith($"From {second} ").And.Contain("+second");
        using FormFormatPatch reopened = new(commands);
        reopened.Show();
        try
        {
            reopened.GetTestAccessor().OutputPath.Text.Should().Be(destination);
            reopened.PressKey(Key.Escape, PhysicalKey.Escape);
            reopened.IsVisible.Should().BeFalse();
        }
        finally
        {
            reopened.Close();
        }

        Directory.GetFiles(destination, "*.patch").Should().BeEquivalentTo(patches);
        module.GetCurrentCheckout().Should().Be(second);
    }

    [AvaloniaTest]
    public void Format_patch_should_reject_an_empty_revision_selection()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        FormFormatPatch form = new(commands);
        form.GetTestAccessor().OutputPath.Text = Path.GetTempPath();

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.DidNotReceiveWithAnyArgs().FormatPatch(default!, default!, default!);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("You need to select at least one revision");
        _messageBoxes.Requests.Should().ContainSingle().Which.Should().Match<MessageRequest>(
            request => request.Caption == "Patch error" && request.Icon == WinFormsShims.MessageBoxIcon.Error);
    }

    [AvaloniaTest]
    public void Format_patch_should_report_an_empty_git_result_without_closing()
    {
        ObjectId head = ObjectId.Parse("2222222222222222222222222222222222222222");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        string outputPath = Path.GetTempPath();
        module.FormatPatch(string.Empty, head.ToString(), outputPath).Returns(string.Empty);
        GitRevision revision = new(head) { ParentIds = [] };
        FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        accessor.OutputPath.Text = outputPath;
        accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions([revision]);
        accessor.RevisionGrid._gridView.SelectedItem = revision;

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.Received(1).FormatPatch(string.Empty, head.ToString(), outputPath);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("Unable to create patch file(s)");
        _messageBoxes.Requests.Should().ContainSingle().Which.Should().Match<MessageRequest>(
            request => request.Caption == "Patch error" && request.Icon == WinFormsShims.MessageBoxIcon.Error);
    }

    [AvaloniaTest]
    public void Format_patch_should_keep_the_dialog_open_when_git_cannot_write_to_the_selected_path()
    {
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        GitModule module = repository.Module;
        repository.CreateRepoFile("work.txt", "first\n");
        module.GitExecutable.RunCommand("add -- work.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit -m first").Should().BeTrue();
        ObjectId parent = module.GetCurrentCheckout();
        repository.CreateRepoFile("work.txt", "second\n");
        module.GitExecutable.RunCommand("commit -am second").Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        string blockedPath = repository.CreateRepoFile("blocked", "previous contents");
        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(module);
        using FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        GitRevision revision = new(head) { ParentIds = [parent] };
        try
        {
            form.Show();
            accessor.OutputPath.Text = blockedPath;
            accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions([revision]);
            accessor.RevisionGrid._gridView.SelectedItem = revision;
            accessor.FormatPatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            _messageBoxes.Requests.Should().ContainSingle().Which.Should().Match<MessageRequest>(
                request => ReferenceEquals(request.Owner, form)
                           && request.Caption == "Patch error"
                           && request.Icon == WinFormsShims.MessageBoxIcon.Error);
            _messageBoxes.Messages.Single().Should().Contain("Unable to create patch file(s)").And.Contain("blocked");
            form.IsVisible.Should().BeTrue();
            accessor.OutputPath.Text.Should().Be(blockedPath);
            File.ReadAllText(blockedPath).Should().Be("previous contents");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Format_patch_should_report_each_real_output_file_on_its_own_line(bool blockSecond)
    {
        using GitModuleTestHelper repository = new(nameof(DiffPatchDialogTests));
        GitModule module = repository.Module;
        repository.CreateRepoFile("work.txt", "base\n");
        module.GitExecutable.RunCommand("add -- work.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit -m base").Should().BeTrue();
        ObjectId parent = module.GetCurrentCheckout();
        List<GitRevision> revisions = [];
        foreach (string subject in new[] { "first", "second", "third" })
        {
            repository.CreateRepoFile("work.txt", subject + "\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "-am", subject }).Should().BeTrue();
            ObjectId head = module.GetCurrentCheckout();
            revisions.Insert(0, new GitRevision(head) { ParentIds = [parent], Subject = subject });
            parent = head;
        }

        string outputPath = Path.Combine(repository.Module.WorkingDir, "patches");
        string secondPatch = Path.Combine(outputPath, "0002-second.patch");
        if (blockSecond)
        {
            Directory.CreateDirectory(secondPatch);
        }

        (IGitUICommands commands, _) = CreateCommands();
        commands.Module.Returns(module);
        using FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        try
        {
            form.Show();
            accessor.OutputPath.Text = outputPath;
            accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions(revisions);
            foreach (GitRevision revision in revisions)
            {
                accessor.RevisionGrid._gridView.SelectedItems!.Add(revision);
            }

            if (blockSecond)
            {
                accessor.FormatPatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                _messageBoxes.Requests.Should().ContainSingle().Which.Icon.Should().Be(WinFormsShims.MessageBoxIcon.Error);
                _messageBoxes.Messages.Single().Should().Contain("0001-first.patch").And.Contain("0002-second.patch");
                form.IsVisible.Should().BeTrue();
                File.Exists(Path.Combine(outputPath, "0001-first.patch")).Should().BeTrue();
                File.Exists(Path.Combine(outputPath, "0003-third.patch")).Should().BeFalse();

                Directory.Delete(secondPatch);
                _messageBoxes.Messages.Clear();
                _messageBoxes.Requests.Clear();
            }

            string? result = null;
            int prompts = 0;
            using IDisposable prompt = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                try
                {
                    if (++prompts == 1)
                    {
                        result = dialog.GetLogicalDescendants().OfType<SelectableTextBlock>().Single().Text;
                        form.TypeText(accessor.OutputPath, "blocked");
                        accessor.OutputPath.Text.Should().Be(outputPath);
                        form.ClickControl(accessor.FormatPatch);
                    }
                }
                finally
                {
                    dialog.ClickControl(dialog.GetLogicalDescendants().OfType<Button>().Single());
                }
            });
            WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
            try
            {
                accessor.FormatPatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
            }

            prompts.Should().Be(1);
            result.Should().NotBeNull();
            string[] reportedPaths = result!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            reportedPaths.Should().HaveCount(3);
            reportedPaths.Select(Path.GetFullPath).Should().Equal(
                Path.Combine(outputPath, "0001-first.patch"),
                Path.Combine(outputPath, "0002-second.patch"),
                Path.Combine(outputPath, "0003-third.patch"));
            Directory.EnumerateFiles(outputPath, "*.patch").Should().HaveCount(3);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Format_patch_should_preserve_the_original_two_revision_range()
    {
        ObjectId oldestParent = ObjectId.Parse("1111111111111111111111111111111111111111");
        ObjectId oldest = ObjectId.Parse("2222222222222222222222222222222222222222");
        ObjectId newestParent = ObjectId.Parse("3333333333333333333333333333333333333333");
        ObjectId newest = ObjectId.Parse("4444444444444444444444444444444444444444");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        string outputPath = Path.GetTempPath();
        module.FormatPatch(newestParent.ToString(), oldest.ToString(), outputPath).Returns("two-revision.patch");
        GitRevision oldestRevision = new(oldest) { ParentIds = [oldestParent] };
        GitRevision newestRevision = new(newest) { ParentIds = [newestParent] };
        FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        accessor.OutputPath.Text = outputPath;
        accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions([oldestRevision, newestRevision]);
        accessor.RevisionGrid._gridView.SelectedItems!.Add(oldestRevision);
        accessor.RevisionGrid._gridView.SelectedItems!.Add(newestRevision);

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.Received(1).FormatPatch(newestParent.ToString(), oldest.ToString(), outputPath);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("two-revision.patch");
    }

    [AvaloniaTest]
    public void Format_patch_should_create_each_selected_revision_when_more_than_two_are_selected()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        string outputPath = Path.GetTempPath();
        GitRevision[] revisions =
        [
            CreateRevision('2', '1'),
            CreateRevision('4', '3'),
            CreateRevision('6', '5'),
        ];
        module.FormatPatch(Arg.Any<string>(), Arg.Any<string>(), outputPath, Arg.Any<int>()).Returns("patch");
        FormFormatPatch form = new(commands);
        DialogTestSupport.FormatPatchAccessor accessor = form.GetTestAccessor();
        accessor.OutputPath.Text = outputPath;
        accessor.RevisionGrid.GetNativeTestAccessor().SetRevisions(revisions);
        foreach (GitRevision revision in revisions)
        {
            accessor.RevisionGrid._gridView.SelectedItems!.Add(revision);
        }

        Invoke(form, "FormatPatch_Click", form, EventArgs.Empty);

        module.Received(1).FormatPatch(new string('5', 40), new string('6', 40), outputPath, 1);
        module.Received(1).FormatPatch(new string('3', 40), new string('4', 40), outputPath, 2);
        module.Received(1).FormatPatch(new string('1', 40), new string('2', 40), outputPath, 3);
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("patchpatchpatch");
    }

    private static GitRevision CreateRevision(char objectId, char parentId)
        => new(ObjectId.Parse(new string(objectId, 40)))
        {
            ParentIds = [ObjectId.Parse(new string(parentId, 40))],
        };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int retry = 0; retry < 100; retry++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("The expected asynchronous dialog state was not reached.");
    }

    private static void Invoke(object target, string methodName, params object[] arguments)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{methodName} was not found.");
        method.Invoke(target, arguments);
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.IsValidGitWorkingDir().Returns(true);
        module.GetRefs(Arg.Any<RefsFilter>()).Returns([]);
        module.GetSelectedBranch(Arg.Any<bool>()).Returns("main");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        return (commands, module);
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];
        public List<MessageRequest> Requests { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            Requests.Add(new MessageRequest(owner, text, caption, icon));
            return WinFormsShims.DialogResult.OK;
        }
    }

    private sealed record MessageRequest(
        WinFormsShims.IWin32Window? Owner,
        string? Text,
        string? Caption,
        WinFormsShims.MessageBoxIcon Icon);

    private sealed class StubFolderPicker : WinFormsShims.IFolderPicker
    {
        public List<WinFormsShims.IWin32Window?> Owners { get; } = [];
        public string? Result { get; set; }

        public string? PickFolder(WinFormsShims.IWin32Window? owner, string? selectedPath)
        {
            Owners.Add(owner);
            return Result;
        }
    }
}
