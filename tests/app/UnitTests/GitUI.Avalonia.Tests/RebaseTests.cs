using System.ComponentModel.Design;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions.Execution;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class RebaseTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _alwaysShowAdvanced;
    private bool _closeProcessDialog;
    private bool _dontShowHelpImages;
    private bool _rebaseAutoStash;
    private bool _revisionGraphShowArtificialCommits;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _alwaysShowAdvanced = AppSettings.AlwaysShowAdvOpt;
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        _dontShowHelpImages = AppSettings.DontShowHelpImages;
        _rebaseAutoStash = AppSettings.RebaseAutoStash;
        _revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        AppSettings.AlwaysShowAdvOpt.Value = false;
        AppSettings.DontShowHelpImages.Value = false;
        AppSettings.RebaseAutoStash.Value = false;

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.RebaseTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.AlwaysShowAdvOpt.Value = _alwaysShowAdvanced;
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        AppSettings.DontShowHelpImages.Value = _dontShowHelpImages;
        AppSettings.RebaseAutoStash.Value = _rebaseAutoStash;
        AppSettings.RevisionGraphShowArtificialCommits.Value = _revisionGraphShowArtificialCommits;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormRebase_should_use_the_advanced_options_setting_during_initialization(bool showAdvanced)
    {
        AppSettings.AlwaysShowAdvOpt.Value = showAdvanced;
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        using FormRebase form = new(commands, defaultBranch: "main");

        form.FindControl<Control>("flpnlOptionsPanelTop")!.IsVisible.Should().Be(showAdvanced);
        form.FindControl<Control>("flpnlOptionsPanelBottom")!.IsVisible.Should().Be(showAdvanced);
        form.FindControl<Control>("llblShowOptions")!.IsVisible.Should().Be(!showAdvanced);
    }

    [AvaloniaTest]
    public void FormRebase_should_construct_and_use_existing_translation_keys()
    {
        FormRebase form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormRebase), "$this", "Text", "Rebase");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "_continueRebaseText", "Text", "&Continue rebase");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "_solveConflictsText", "Text", "&Solve conflicts");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "_noBranchSelectedText", "Text", "Please select a branch");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnAbort", "Text", "A&bort");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnAddFiles", "Text", "&Add files");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnContinueRebase", "Text", "&Continue rebase");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnEditTodo", "Text", "&Edit todo...");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnRebase", "Text", "Rebase");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnSkip", "Text", "S&kip currently applying commit");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "btnSolveConflicts", "Text", "&Solve conflicts");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "checkBoxUpdateRefs", "Text", "Update dependent r&efs");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkAutosquash", "Text", "Autos&quash");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkCommitterDateIsAuthorDate", "Text", "Co&mmitter date is author date");
        translation.Received(1).AddTranslationItem(
            nameof(FormRebase),
            "chkCommitterDateIsAuthorDate",
            "toolTip1",
            "Sets the commit date to the original author date\r\n(instead of the current date).");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkIgnoreDate", "Text", "Ignore &date");
        translation.Received(1).AddTranslationItem(
            nameof(FormRebase),
            "chkIgnoreDate",
            "toolTip1",
            "Sets the author date to the current date (same as\r\ncommit date), ignoring the original author date.");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkPreserveMerges", "Text", "&Preserve Merges");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkInteractive", "Text", "&Interactive Rebase");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkSpecificRange", "Text", "Specific ra&nge");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "chkStash", "Text", "A&uto stash");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "label2", "Text", "&Rebase on");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "lblCurrent", "Text", "Current branch:");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "lblRebase", "Text", "Rebase current branch on top of another branch");
        translation.Received(1).AddTranslationItem(nameof(FormRebase), "llblShowOptions", "Text", "Show options");
        form.PanelLeftImage.Image1.Should().NotBeNull();

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => call.GetArguments())
            .Where(arguments => Equals(arguments[0], nameof(FormRebase)))
            .Select(arguments => string.Join('.', arguments.Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each FormRebase field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase("Translated date tooltip")]
    public void FormRebase_should_initialize_and_translate_the_date_tooltips_once(string? translatedTip)
    {
        const string ignoreDateTip = "Sets the author date to the current date (same as\r\ncommit date), ignoring the original author date.";
        const string committerDateTip = "Sets the commit date to the original author date\r\n(instead of the current date).";
        using TranslationTestScope translationScope = new();
        string? currentTranslation = AppSettings.CurrentTranslation;
        AppSettings.CurrentTranslation = "";
        try
        {
            FormRebase form = new();
            try
            {
                CheckBox ignoreDate = form.FindControl<CheckBox>("chkIgnoreDate")!;
                CheckBox committerDate = form.FindControl<CheckBox>("chkCommitterDateIsAuthorDate")!;
                ToolTip.GetTip(ignoreDate).Should().Be(ignoreDateTip);
                ToolTip.GetTip(committerDate).Should().Be(committerDateTip);
                ITranslation translation = Substitute.For<ITranslation>();
                translation.TranslateItem(nameof(FormRebase), "chkIgnoreDate", "toolTip1", Arg.Any<Func<string?>>()).Returns(translatedTip);
                translation.TranslateItem(nameof(FormRebase), "chkCommitterDateIsAuthorDate", "toolTip1", Arg.Any<Func<string?>>()).Returns(translatedTip);

                form.TranslateItems(translation);

                ToolTip.GetTip(ignoreDate).Should().Be(string.IsNullOrEmpty(translatedTip) ? ignoreDateTip : translatedTip);
                ToolTip.GetTip(committerDate).Should().Be(string.IsNullOrEmpty(translatedTip) ? committerDateTip : translatedTip);
                translation.Received(1).TranslateItem(nameof(FormRebase), "chkIgnoreDate", "toolTip1", Arg.Is<Func<string?>>(getDefault => getDefault() == ignoreDateTip));
                translation.Received(1).TranslateItem(nameof(FormRebase), "chkCommitterDateIsAuthorDate", "toolTip1", Arg.Is<Func<string?>>(getDefault => getDefault() == committerDateTip));
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CurrentTranslation = currentTranslation;
        }
    }

    [AvaloniaTest]
    public void FormRebase_should_load_refs_and_offer_interactive_rebase()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature", "origin/main");
        module.GetSelectedBranch().Returns("feature");

        FormRebase form = new(commands, "main");
        form.Show();

        form.Currentbranch.Text.Should().Be("feature");
        form.cboBranches.Text.Should().Be("main");
        form.cboBranches.ItemCount.Should().Be(3);
        form.chkInteractive.IsVisible.Should().BeTrue();
        form.chkAutosquash.IsVisible.Should().BeTrue();
        form.chkAutosquash.IsEnabled.Should().BeFalse();
        form.chkInteractive.IsChecked = true;
        form.chkAutosquash.IsEnabled.Should().BeTrue();
        form.btnEditTodo.IsVisible.Should().BeFalse();
        form.PatchGrid.IsVisible.Should().BeTrue("upstream keeps the empty commit grid visible before a rebase starts");
        form.Close();
    }

    [AvaloniaTest]
    public void FormRebase_should_apply_plain_advanced_option_dependencies()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        FormRebase form = new(commands, "main");
        form.Show();

        form.flpnlOptionsPanelTop.IsVisible.Should().BeTrue("normal dialog mode opens options like upstream");
        form.chkSpecificRange.IsChecked = true;
        form.txtFrom.IsEnabled.Should().BeTrue();
        form.cboTo.IsEnabled.Should().BeTrue();

        form.chkIgnoreDate.IsChecked = true;
        form.chkCommitterDateIsAuthorDate.IsEnabled.Should().BeFalse();
        form.chkInteractive.IsEnabled.Should().BeTrue("interactive rebase can be combined with the date options");
        form.chkPreserveMerges.IsEnabled.Should().BeTrue();

        form.chkIgnoreDate.IsChecked = false;
        form.chkCommitterDateIsAuthorDate.IsChecked = true;
        form.chkIgnoreDate.IsEnabled.Should().BeFalse();
        form.Close();
    }

    [AvaloniaTest]
    public void FormRebase_should_show_the_conflict_controller_during_a_rebase()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.InTheMiddleOfRebase().Returns(true);
        module.InTheMiddleOfConflictedMerge().Returns(true);

        using DialogThemeProbe palette = new();
        FormRebase form = new(commands, defaultBranch: null);
        form.Show();
        palette.Check(() => form.MergeToolPanel.Background, "GitExtensionsRebaseConflictBackgroundBrush");

        form.rebasePanel.IsVisible.Should().BeFalse();
        form.btnRebase.IsVisible.Should().BeFalse();
        form.btnSolveConflicts.IsVisible.Should().BeTrue();
        form.btnSolveMergeconflicts.IsVisible.Should().BeTrue();
        form.btnSkip.IsVisible.Should().BeTrue();
        form.btnAbort.IsVisible.Should().BeTrue();
        form.btnAddFiles.IsVisible.Should().BeTrue();
        form.btnEditTodo.IsVisible.Should().BeTrue();
        form.PatchGrid.IsVisible.Should().BeTrue();
        form.btnContinueRebase.IsVisible.Should().BeFalse();
        form.Close();
    }

    [AvaloniaTest]
    public void FormRebase_should_preselect_interactive_mode()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");

        FormRebase form = new(
            commands,
            from: string.Empty,
            to: null,
            defaultBranch: "main",
            interactive: true,
            startRebaseImmediately: false);
        form.Show();

        form.chkInteractive.IsChecked.Should().BeTrue();
        form.chkAutosquash.IsEnabled.Should().BeTrue();
        form.Close();
    }

    [AvaloniaTest]
    [TestCase(true, null, true)]
    [TestCase(false, null, false)]
    [TestCase(true, false, false)]
    [TestCase(false, true, true)]
    public void FormRebase_should_default_autosquash_from_interactive_mode_when_the_setting_is_unset(bool interactive, bool? autosquashSetting, bool expected)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.GetEffectiveSetting<bool>("rebase.autosquash").Returns(autosquashSetting);

        FormRebase form = new(commands, from: string.Empty, to: null, defaultBranch: "main", interactive: interactive, startRebaseImmediately: false);
        form.Show();

        form.chkAutosquash.IsChecked.Should().Be(expected);
        form.Close();
    }

    [AvaloniaTest]
    [TestCase(null, true)]
    [TestCase(false, false)]
    public void FormRebase_should_check_autosquash_when_interactive_is_enabled_and_the_setting_is_unset(bool? autosquashSetting, bool expected)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.GetEffectiveSetting<bool>("rebase.autosquash").Returns(autosquashSetting);

        FormRebase form = new(commands, "main");
        form.Show();
        form.chkInteractive.IsChecked = true;

        form.chkAutosquash.IsChecked.Should().Be(expected);
        form.Close();
    }

    [AvaloniaTest]
    public async Task FormRebase_should_rebase_a_real_repository()
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId oldFeatureId);
        GitUICommands commands = new(_serviceContainer, module);
        FormRebase form = new(commands, "main");
        int rebaseProcesses = 0;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) =>
        {
            if (++rebaseProcesses == 1)
            {
                form.ClickControl(form.btnRebase);
            }
            else
            {
                process.Close();
            }
        });
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.cboBranches.Text == "main");

            form.CaptureRenderedFrame().Should().NotBeNull("the ready-to-rebase dialog should render headlessly");
            form.ClickControl(form.btnRebase);

            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() != oldFeatureId);

            GitRevision rebasedFeature = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
            rebaseProcesses.Should().Be(1);
            rebasedFeature.FirstParentId.Should().Be(mainId);
            File.ReadAllText(Path.Combine(_workingDirectory, "feature.txt")).Should().Contain("feature line");
            File.ReadAllText(Path.Combine(_workingDirectory, "main.txt")).Should().Contain("main line");
            module.InTheMiddleOfRebase().Should().BeFalse();
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormRebase_should_use_the_selected_ref_when_a_branch_and_tag_share_a_name(bool selectTag)
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId featureId);
        module.SetSetting("core.editor", "true");
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        module.GitExecutable.RunCommand("tag main HEAD~").Should().BeTrue();
        using FormRebase form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);
        form.Show();

        string selectedName = selectTag ? "refs/tags/main" : "refs/heads/main";
        IGitRef selected = ((IEnumerable<IGitRef>)form.cboBranches.ItemsSource!).Single(gitRef => gitRef.CompleteName == selectedName);
        form.cboBranches.SelectedItem = selected;
        await WaitUntilAsync(() => ReferenceEquals(form.cboBranches.SelectedItem, selected));
        form.btnRebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !form.IsVisible);

        module.GetSelectedBranch().Should().Be("feature");
        ObjectId currentHead = module.GetCurrentCheckout();
        if (selectTag)
        {
            currentHead.Should().Be(featureId);
        }
        else
        {
            currentHead.Should().NotBe(featureId);
            module.GetRevision(currentHead, shortFormat: true, loadRefs: false).FirstParentId.Should().Be(mainId);
        }
    }

    [AvaloniaTest]
    public async Task FormRebase_should_keep_the_dialog_open_after_a_rejected_command()
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId featureId);
        module.SetSetting("core.editor", "true");
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        using FormRebase form = new(new GitUICommands(_serviceContainer, module), "deleted-target");
        FormProcess? rejectedProcess = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process && rejectedProcess is null)
            {
                rejectedProcess = process;
                Button ok = process.FindControl<Button>("Ok")!;
                ok.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                    {
                        Dispatcher.UIThread.Post(process.Close);
                    }
                };
                if (ok.IsEnabled && process.ErrorOccurred())
                {
                    Dispatcher.UIThread.Post(process.Close);
                }
            }
        });

        form.Show();
        await WaitUntilAsync(() => form.cboBranches.Text == "deleted-target");
        form.btnRebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        rejectedProcess.Should().NotBeNull();
        rejectedProcess!.ErrorOccurred().Should().BeTrue();
        rejectedProcess.GetOutputString().Should().Contain("deleted-target");
        module.GetCurrentCheckout().Should().Be(featureId);
        form.IsVisible.Should().BeTrue();
        form.cboBranches.Text.Should().Be("deleted-target");

        form.cboBranches.Text = "main";
        form.btnRebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !form.IsVisible);

        module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false).FirstParentId.Should().Be(mainId);
    }

    [AvaloniaTest]
    public async Task FormRebase_should_update_the_selected_range_branch_and_keep_it_checked_out()
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId featureId);
        module.SetSetting("core.editor", "true");
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        ObjectId firstParent = module.GetRevision(featureId, shortFormat: true, loadRefs: false).FirstParentId;
        module.GitExecutable.RunCommand("switch main").Should().BeTrue();
        using FormRebase form = new(
            new GitUICommands(_serviceContainer, module),
            from: firstParent.ToString(),
            to: null,
            defaultBranch: "main",
            startRebaseImmediately: false);
        form.Show();
        await WaitUntilAsync(() => form.cboBranches.Text == "main");

        IGitRef feature = ((IEnumerable<IGitRef>)form.cboTo.ItemsSource!).Single(gitRef => gitRef.CompleteName == "refs/heads/feature");
        form.cboTo.SelectedItem = feature;
        await WaitUntilAsync(() => ReferenceEquals(form.cboTo.SelectedItem, feature));
        form.btnRebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !form.IsVisible);

        module.GetSelectedBranch().Should().Be("feature");
        ObjectId updatedFeature = module.RevParse("refs/heads/feature");
        updatedFeature.Should().Be(module.GetCurrentCheckout()).And.NotBe(featureId);
        module.GetRevision(updatedFeature, shortFormat: true, loadRefs: false).FirstParentId.Should().Be(mainId);
        module.RevParse("refs/heads/main").Should().Be(mainId);
    }

    [AvaloniaTest]
    public async Task FormRebase_should_run_a_real_interactive_rebase()
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId oldFeatureId);
        module.SetSetting("sequence.editor", "true");
        GitUICommands commands = new(_serviceContainer, module);
        FormRebase form = new(
            commands,
            from: string.Empty,
            to: null,
            defaultBranch: "main",
            interactive: true,
            startRebaseImmediately: false);
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.cboBranches.Text == "main");

            form.chkAutosquash.IsChecked = true;
            form.btnRebase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() != oldFeatureId);

            GitRevision rebasedFeature = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
            rebasedFeature.FirstParentId.Should().Be(mainId);
            module.InTheMiddleOfRebase().Should().BeFalse();
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void PatchGrid_should_use_existing_header_translation_keys()
    {
        PatchGrid patchGrid = new();
        ITranslation translation = Substitute.For<ITranslation>();

        patchGrid.AddTranslationItems(translation);
        patchGrid.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "Action", "HeaderText", "Action");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "CommitHash", "HeaderText", "Commit hash");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "FileName", "HeaderText", "Name");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "Status", "HeaderText", "Status");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "authorDataGridViewTextBoxColumn", "HeaderText", "Author");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "dateDataGridViewTextBoxColumn", "HeaderText", "Date");
        translation.Received(1).AddTranslationItem(nameof(PatchGrid), "subjectDataGridViewTextBoxColumn", "HeaderText", "Subject");
        translation.Received(1).AddTranslationItem(
            nameof(PatchGrid),
            "_unableToShowPatchDetails",
            "Text",
            "Unable to show details of patch file.");
    }

    [AvaloniaTest]
    public void PatchGrid_should_parse_interactive_rebase_state()
    {
        GitModule module = CreateLinearRepository(out ObjectId firstId, out ObjectId applyingId, out ObjectId todoId);
        string rebaseDirectory = Path.Combine(_workingDirectory, ".git", "rebase-merge");
        Directory.CreateDirectory(rebaseDirectory);
        File.WriteAllText(
            Path.Combine(rebaseDirectory, "done"),
            $"pick {firstId} first{Environment.NewLine}pick {applyingId} applying{Environment.NewLine}");
        File.WriteAllText(Path.Combine(rebaseDirectory, "stopped-sha"), applyingId.ToShortString());
        File.WriteAllText(
            Path.Combine(rebaseDirectory, "git-rebase-todo"),
            $"pick {todoId} todo{Environment.NewLine}");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);

        PatchGrid patchGrid = new()
        {
            UICommandsSource = source,
            IsManagingRebase = true,
        };
        patchGrid.Initialize();

        patchGrid.PatchFiles.Should().HaveCount(3);
        patchGrid.PatchFiles![0].IsApplied.Should().BeTrue();
        patchGrid.PatchFiles[1].IsNext.Should().BeTrue();
        patchGrid.PatchFiles[2].IsApplied.Should().BeFalse();
        patchGrid.Patches.SelectedItem.Should().BeSameAs(patchGrid.PatchFiles[1]);
    }

    [AvaloniaTest]
    public async Task Interactive_patch_rows_should_offer_the_full_commit_body_as_the_cell_tooltip()
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateConflictingRepository();
        File.WriteAllText(Path.Combine(_workingDirectory, "tooltip.txt"), "owned tooltip fixture\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tooltip.txt" }).Should().BeTrue();
        module.SetSetting("user.name", "A");
        module.SetSetting("user.email", "a@b.c");
        string message = "Tooltip subject\n\nDetailed first paragraph.\nSecond line of explanation.";
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message.Quote() }).Should().BeTrue();
        ObjectId detailedId = module.GetCurrentCheckout();
        ExecutionResult result = module.GitExecutable.Execute("rebase -i main", throwOnErrorExit: false);
        result.ExitCode.Should().NotBe(0);
        module.InTheMiddleOfRebase().Should().BeTrue();
        FormRebase form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.PatchGrid.PatchFiles?.Count == 3);
            IReadOnlyList<PatchFile> patchFiles = form.PatchGrid.PatchFiles ?? throw new AssertionException("The actual rebase grid did not populate.");
            PatchFile target = patchFiles.Single(patch => patch.ObjectId == detailedId);
            string expected = target.Subject ?? throw new AssertionException("The real commit body is missing.");
            expected.Should().Contain("Tooltip subject").And.Contain("Detailed first paragraph.").And.Contain("Second line of explanation.");
            expected.Should().Contain("\n");
            form.PatchGrid.Patches.ScrollIntoView(target);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control container = form.PatchGrid.Patches.ContainerFromItem(target)
                ?? throw new AssertionException("The actual patch row was not materialized.");
            TextBlock cell = container.GetVisualDescendants().OfType<TextBlock>().Single(block => Grid.GetColumn(block) == 3);
            cell.IsEffectivelyVisible.Should().BeTrue();
            cell.Foreground.Should().NotBeNull("ordinary patch cells must inherit the themed text color");
            ToolTip.GetTip(cell).Should().Be(expected);
            Grid row = cell.Parent as Grid ?? throw new AssertionException("The actual subject cell has no grid row.");
            TextBlock hash = row.Children.OfType<TextBlock>().Single(block => Grid.GetColumn(block) == 6);
            using (AssertionScope scope = new())
            {
                cell.Text.Should().Be(expected.ReplaceLineEndings(string.Empty));
                cell.TextLayout.TextLines.Any(line => line.HasCollapsed).Should().BeTrue();
                ToolTip.GetTip(hash).Should().Be(detailedId.ToString());
                hash.Text.Should().Be(detailedId.ToString());
            }

            cell.MaxLines.Should().Be(1);
            cell.TextLayout.TextLines.Should().ContainSingle();
            CancelRoutedEventArgs opening = new(ToolTip.ToolTipOpeningEvent);
            cell.RaiseEvent(opening);
            opening.Handled.Should().BeFalse();
            TextBlock author = row.Children.OfType<TextBlock>().Single(block => Grid.GetColumn(block) == 4);
            author.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed);
            CancelRoutedEventArgs authorOpening = new(ToolTip.ToolTipOpeningEvent);
            author.RaiseEvent(authorOpening);
            authorOpening.Handled.Should().BeTrue();
            TextBlock clippedAuthor = form.PatchGrid.Patches.GetVisualDescendants().OfType<TextBlock>().First(block =>
                Grid.GetColumn(block) == 4 && block.Text?.StartsWith("Avalonia Test", StringComparison.Ordinal) == true);
            clippedAuthor.TextLayout.TextLines.Should().Contain(line => line.HasCollapsed);
            CancelRoutedEventArgs clippedAuthorOpening = new(ToolTip.ToolTipOpeningEvent);
            clippedAuthor.RaiseEvent(clippedAuthorOpening);
            clippedAuthorOpening.Handled.Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

#if DEBUG
    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void PatchGrid_should_diagnose_a_changed_patch_count_outside_rebase_management(bool isManagingRebase)
    {
        GitModule module = CreateLinearRepository(out _, out ObjectId applyingId, out ObjectId todoId);
        string rebaseDirectory = Path.Combine(_workingDirectory, ".git", "rebase-merge");
        Directory.CreateDirectory(rebaseDirectory);
        string todoFile = Path.Combine(rebaseDirectory, "git-rebase-todo");
        File.WriteAllText(todoFile, $"pick {applyingId} applying{Environment.NewLine}");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        PatchGrid grid = new() { UICommandsSource = source, IsManagingRebase = isManagingRebase };
        Window window = new() { Content = grid };
        window.Show();
        const string failFast = "GITEXTENSIONS_DEBUG_FAIL_FAST";
        string? previous = Environment.GetEnvironmentVariable(failFast);
        try
        {
            grid.PatchFiles.Should().ContainSingle();
            File.AppendAllText(todoFile, $"pick {todoId} todo{Environment.NewLine}");
            Environment.SetEnvironmentVariable(failFast, "1");

            if (isManagingRebase)
            {
                grid.RefreshGrid();
                grid.PatchFiles.Should().HaveCount(2);
            }
            else
            {
                Action refresh = grid.RefreshGrid;
                refresh.Should().Throw<InvalidOperationException>().WithMessage(
                    "PatchGrid: RefreshGrid: PatchFiles count 1 is different from updatedPatches count 2. This should not happen.");
                grid.PatchFiles.Should().ContainSingle();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(failFast, previous);
            window.Close();
        }
    }
#endif

    [AvaloniaTest]
    public async Task FormRebase_should_display_a_real_interactive_conflict()
    {
        GitModule module = CreateConflictingRepository();
        ExecutionResult result = module.GitExecutable.Execute("rebase -i main", throwOnErrorExit: false);
        result.ExitCode.Should().NotBe(0);
        module.InTheMiddleOfRebase().Should().BeTrue();

        GitUICommands commands = new(_serviceContainer, module);
        FormRebase form = new(commands, defaultBranch: null);
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.PatchGrid.PatchFiles?.Count == 2);

            form.PatchGrid.IsVisible.Should().BeTrue();
            form.PatchGrid.PatchFiles!.Should().ContainSingle(patchFile => patchFile.IsNext);
            form.PatchGrid.PatchFiles.Should().OnlyContain(patchFile =>
                !string.IsNullOrWhiteSpace(patchFile.Action)
                && !string.IsNullOrWhiteSpace(patchFile.Subject));
            Dispatcher.UIThread.RunJobs();
            string[] renderedTexts = form.PatchGrid.Patches.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(textBlock => textBlock.Text ?? string.Empty)
                .ToArray();
            renderedTexts.Should().Contain("pick");
            renderedTexts.Should().Contain("feature conflict");
            renderedTexts.Should().Contain("feature after");
            form.CaptureRenderedFrame().Should().NotBeNull(
                "the interactive conflict controller and patch list should render headlessly");
        }
        finally
        {
            form.Close();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("rebase") { "--abort" });
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormRebase_should_mark_a_patch_skipped_only_after_Git_advances(bool anotherConflict)
    {
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateConflictingRepository(secondConflict: anotherConflict);
        module.SetSetting("core.hooksPath", Path.Combine(_workingDirectory, "unused-hooks"));
        module.SetSetting("core.editor", "true");
        module.GitExecutable.Execute("rebase -i main", throwOnErrorExit: false).ExitCode.Should().NotBe(0);
        module.InTheMiddleOfRebase().Should().BeTrue();
        ObjectId originalPatch = module.RevParse("REBASE_HEAD");
        string indexLock = Path.Combine(_workingDirectory, ".git", "index.lock");

        using FormRebase form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);
        List<FormProcess> errors = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) =>
        {
            Button ok = process.FindControl<Button>("Ok")!;
            ok.PropertyChanged += (_, e) =>
            {
                if (e.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                {
                    errors.Add(process);
                    Dispatcher.UIThread.Post(process.Close);
                }
            };
            if (ok.IsEnabled && process.ErrorOccurred())
            {
                errors.Add(process);
                Dispatcher.UIThread.Post(process.Close);
            }
        });
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.btnSkip.IsEffectivelyVisible && form.PatchGrid.PatchFiles?.Count == 2);
            form.PatchGrid.PatchFiles!.Should().ContainSingle(patch => patch.IsNext && patch.ObjectId == originalPatch);

            File.WriteAllText(indexLock, string.Empty);
            form.btnSkip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            errors.Should().ContainSingle();
            errors[0].GetOutputString().Should().Contain("index.lock");
            module.RevParse("REBASE_HEAD").Should().Be(originalPatch);
            form.IsVisible.Should().BeTrue();
            form.PatchGrid.PatchFiles!.Should().ContainSingle(patch =>
                patch.IsNext && patch.ObjectId == originalPatch && !patch.IsSkipped);

            File.Delete(indexLock);
            form.btnSkip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (anotherConflict)
            {
                errors.Should().HaveCount(2);
                module.InTheMiddleOfRebase().Should().BeTrue();
                ObjectId nextPatch = module.RevParse("REBASE_HEAD");
                nextPatch.Should().NotBe(originalPatch);
                form.PatchGrid.PatchFiles!.Should().ContainSingle(patch =>
                    patch.ObjectId == originalPatch && patch.IsSkipped && !patch.IsNext);
                form.PatchGrid.PatchFiles!.Should().ContainSingle(patch =>
                    patch.ObjectId == nextPatch && patch.IsNext && !patch.IsSkipped);
            }
            else
            {
                errors.Should().ContainSingle();
                await WaitUntilAsync(() => !form.IsVisible);
                module.InTheMiddleOfRebase().Should().BeFalse();
                File.ReadAllText(Path.Combine(_workingDirectory, "after.txt")).Trim().Should().Be("after");
            }
        }
        finally
        {
            File.Delete(indexLock);
            form.Close();
            if (module.InTheMiddleOfRebase())
            {
                module.GitExecutable.RunCommand("rebase --abort");
            }
        }
    }

    [AvaloniaTest]
    [TestCase("accepted")]
    [TestCase("typed")]
    [TestCase("range toggled")]
    [TestCase("closed")]
    public async Task Rebase_from_chooser_should_block_changes_to_the_range(string change)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowStashes.Value = true;
        GitModule module = CreateDivergedRepository(out ObjectId mainId, out ObjectId selectedId);
        string previousFrom = selectedId.ToString();
        string typedFrom = mainId.ToShortString();
        using FormRebase form = new(new GitUICommands(_serviceContainer, module), previousFrom, to: null,
            defaultBranch: "main", startRebaseImmediately: false);
        TextBox from = form.FindControl<TextBox>("txtFrom")!;
        CheckBox specificRange = form.FindControl<CheckBox>("chkSpecificRange")!;
        Exception? chooserFailure = null;
        int confirmations = 0;
        string? fromDuringChooser = null;
        bool? rangeDuringChooser = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormChooseCommit>((dialog, _) =>
            dialog.InvokeAndForget(async () =>
            {
                try
                {
                    await WaitUntilAsync(() => dialog.SelectedRevision?.ObjectId == selectedId);
                    if (change == "typed")
                    {
                        from.Focus();
                        form.KeyTextInput(typedFrom);
                    }
                    else if (change == "range toggled")
                    {
                        form.ClickControl(specificRange);
                    }

                    fromDuringChooser = from.Text;
                    rangeDuringChooser = specificRange.IsChecked;
                    if (change == "closed")
                    {
                        form.Close();
                        return;
                    }

                    confirmations++;
                    dialog.ClickControl(dialog.FindControl<Button>("btnOK")!);
                }
                catch (Exception ex)
                {
                    chooserFailure = ex;
                    dialog.Close();
                }
            }));

        form.Show();
        try
        {
            await WaitUntilAsync(() => form.cboBranches.Text == "main");
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(form.FindControl<Button>("btnChooseFromRevision")!);

            chooserFailure.Should().BeNull();
            fromDuringChooser.Should().Be(previousFrom);
            rangeDuringChooser.Should().BeTrue();
            confirmations.Should().Be(change == "closed" ? 0 : 1);
            from.Text.Should().Be(change == "closed" ? previousFrom : selectedId.ToShortString());
            AppSettings.ShowStashes.Value.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormChooseCommit_should_preselect_a_real_revision()
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateLinearRepository(out _, out ObjectId selectedId, out _);
        GitUICommands commands = new(_serviceContainer, module);
        FormChooseCommit form = new(commands, selectedId.ToString(), showCurrentBranchOnly: true);
        try
        {
            form.Show();
            TextBlock loadingStatus = form.FindControl<RevisionGridControl>("revisionGrid")!
                .FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() =>
                form.SelectedRevision?.ObjectId == selectedId
                && loadingStatus.Text == "3 revisions");

            form.SelectedRevision!.ObjectId.Should().Be(selectedId);
            form.flowLayoutPanelParents.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormChooseCommit_should_keep_the_accepted_revision_through_native_closing(bool cancelFirstClose)
    {
        GitModule module = CreateLinearRepository(out ObjectId other, out ObjectId approved, out _);
        using FormChooseCommit form = new(new GitUICommands(_serviceContainer, module), approved.ToString(), showCurrentBranchOnly: true);
        RevisionGridControl grid = form.FindControl<RevisionGridControl>("revisionGrid")!;
        TextBlock load = grid.FindControl<TextBlock>("lblLoadingStatus")!;
        Button ok = form.FindControl<Button>("btnOK")!;
        form.Show();
        await WaitUntilAsync(() => form.SelectedRevision?.ObjectId == approved && load.Text == "3 revisions");

        int closingNotifications = 0;
        bool selectionMoved = false;
        form.Closing += (_, args) =>
        {
            if (++closingNotifications == 1)
            {
                selectionMoved = grid.SetSelectedRevision(other);
                args.Cancel = cancelFirstClose;
            }
        };

        ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        selectionMoved.Should().BeTrue();
        if (cancelFirstClose)
        {
            form.IsVisible.Should().BeTrue();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
            form.SelectedRevision!.ObjectId.Should().Be(other);
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        form.IsVisible.Should().BeFalse();
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        form.SelectedRevision!.ObjectId.Should().Be(cancelFirstClose ? other : approved);
    }

    [AvaloniaTest]
    public async Task FormChooseCommit_should_open_the_existing_go_to_commit_dialog()
    {
        GitModule module = CreateLinearRepository(out _, out ObjectId selectedId, out _);
        GitUICommands commands = new(_serviceContainer, module);
        FormChooseCommit form = new(commands, selectedId.ToString(), showCurrentBranchOnly: true);
        FormGoToCommit? opened = null;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormGoToCommit>((dialog, _) =>
        {
            opened = dialog;
            Dispatcher.UIThread.Post(() => dialog.Close());
        });
        WinFormsShims.IClipboard? previousClipboard = GetInstalledClipboard();
        WinFormsShims.IClipboard clipboard = Substitute.For<WinFormsShims.IClipboard>();
        clipboard.GetText().Returns(string.Empty);
        WinFormsShims.ShimHost.Clipboard = clipboard;
        form.Show();
        try
        {
            await WaitUntilAsync(() => form.SelectedRevision?.ObjectId == selectedId);
            if (form.FindControl<TextBox>("txtGotoCommit") is { } inlineCommit)
            {
                inlineCommit.Text = selectedId.ToString();
            }

            Button go = form.FindControl<Button>("buttonGotoCommit")!;
            go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, go));

            opened.Should().NotBeNull();
            form.SelectedRevision!.ObjectId.Should().Be(selectedId, "canceling the source chooser preserves selection");
        }
        finally
        {
            form.Close();
            WinFormsShims.ShimHost.Clipboard = previousClipboard!;
        }

        static WinFormsShims.IClipboard? GetInstalledClipboard()
        {
            try
            {
                return WinFormsShims.ShimHost.Clipboard;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    [AvaloniaTest]
    public async Task FormChooseCommit_should_offer_and_select_artificial_revisions_when_requested()
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateLinearRepository(out _, out _, out _);
        File.AppendAllText(Path.Combine(_workingDirectory, "history.txt"), "worktree change");
        GitUICommands commands = new(_serviceContainer, module);
        FormChooseCommit form = new(
            commands,
            ObjectId.WorkTreeId.ToString(),
            showArtificial: true,
            showCurrentBranchOnly: true);
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("revisionGrid")!;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            await WaitUntilAsync(() =>
                loadingStatus.Text == "5 revisions"
                && form.SelectedRevision?.ObjectId == ObjectId.WorkTreeId);

            GitRevision workTree = revisionGrid.GetRevision(ObjectId.WorkTreeId);
            GitRevision index = revisionGrid.GetRevision(ObjectId.IndexId);
            workTree.Subject.Should().Be(ResourceManager.TranslatedStrings.Workspace);
            workTree.ParentIds.Should().Equal(ObjectId.IndexId);
            index.Subject.Should().Be(ResourceManager.TranslatedStrings.Index);
            index.ParentIds.Should().Equal(module.GetCurrentCheckout());
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task CommitPickerSmallControl_should_publish_only_an_approved_chooser_revision([Values] bool approve)
    {
        GitModule module = CreateLinearRepository(out ObjectId firstId, out _, out _);
        GitUICommands commands = new(_serviceContainer, module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        CommitPickerSmallControl picker = new() { UICommandsSource = source };
        Window window = new() { Width = 500, Height = 80, Content = picker };
        try
        {
            window.Show();
            picker.SetSelectedCommitHash(firstId.ToString());
            Button pick = picker.FindControl<Button>("buttonPickCommit")!;
            pick.Focus();
            int changed = 0;
            Exception? failure = null;
            picker.SelectedObjectIdChanged += (_, _) => changed++;
            bool opened = false;
            using IDisposable registration = Window.WindowOpenedEvent.AddClassHandler<FormChooseCommit>((dialog, _) =>
                dialog.InvokeAndForget(async () =>
                {
                    try
                    {
                        opened = true;
                        await WaitUntilAsync(() => dialog.SelectedRevision?.ObjectId == firstId);
                        if (approve)
                        {
                            dialog.ClickControl(dialog.FindControl<Button>("btnOK")!);
                        }
                        else
                        {
                            dialog.PressKey(Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);
                        }

                        dialog.IsVisible.Should().BeFalse();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        dialog.Close();
                    }
                }));

            // The asynchronous count changes the width of the trailing Auto column.
            TextBlock count = picker.FindControl<TextBlock>("lbCommits")!;
            await WaitUntilAsync(() => count.Text == "(+2-0)");
            window.UpdateLayout();
            window.ClickControl(pick);
            failure.Should().BeNull();
            opened.Should().BeTrue();
            picker.SelectedObjectId.Should().Be(firstId);
            changed.Should().Be(approve ? 1 : 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task CommitPickerSmallControl_should_show_commit_count_relative_to_HEAD()
    {
        GitModule module = CreateLinearRepository(out ObjectId firstId, out _, out _);
        GitUICommands commands = new(_serviceContainer, module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        CommitPickerSmallControl picker = new() { UICommandsSource = source };
        Window window = new() { Width = 500, Height = 80, Content = picker };
        try
        {
            window.Show();
            picker.SetSelectedCommitHash(firstId.ToString());
            TextBlock commitCount = picker.FindControl<TextBlock>("lbCommits")!;
            string expected = module.GetCommitCountString(module.GetCurrentCheckout(), firstId.ToString());
            await WaitUntilAsync(() => commitCount.Text == expected);

            commitCount.Text.Should().Be("(+2-0)");
            commitCount.Bounds.Width.Should().BeGreaterThan(1, "the original auto-sized count label expands to show its text");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FormChooseCommit_should_construct_and_use_existing_translation_keys()
    {
        FormChooseCommit form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "$this", "Text", "Choose Commit");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "btnOK", "Text", "OK");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "buttonGotoCommit", "Text", "Go to commit...");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "label1", "Text", "Find specific commit:");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "labelParents", "Text", "Parent(s):");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "linkLabelParent", "Text", "sha parent 1");
        translation.Received(1).AddTranslationItem(nameof(FormChooseCommit), "linkLabelParent2", "Text", "sha parent 2");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormAddFiles_should_finish_the_preview_before_staging_an_edited_path()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("add-files-native-process");
        repository.CreateRepoFile("approved.txt", "original");
        repository.CreateRepoFile("later.txt", "updated");
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormAddFiles form = new(new GitUICommands(services, repository.Module), "approved.txt");
        form.AcceptButton.Should().BeNull();
        form.FindControl<Button>("AddFiles")!.IsDefault.Should().BeFalse();
        form.Show();
        TextBox filter = form.FindControl<TextBox>("Filter")!;
        Button preview = form.FindControl<Button>("ShowFiles")!;
        Button add = form.FindControl<Button>("AddFiles")!;
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormProcess process)
            {
                return;
            }

            processes.Add(process);
            Button ok = process.GetOkButton();
            ok.PropertyChanged += (_, args) =>
            {
                if (args.Property == Button.IsEnabledProperty && ok.IsEnabled)
                {
                    Dispatcher.UIThread.Post(process.Close);
                }
            };
            if (processes.Count == 1)
            {
                form.ClickControl(preview);
                form.ClickControl(add);
            }
        });

        Dispatcher.UIThread.RunJobs();
        form.ClickControl(preview);

        FormProcess previewProcess = processes.Should().ContainSingle().Which;
        previewProcess.ProcessArguments.Should().Be("add --dry-run approved.txt");
        previewProcess.ErrorOccurred().Should().BeFalse();
        repository.Module.GitExecutable.GetOutput("diff --cached --name-only").Should().BeNullOrWhiteSpace();
        form.IsVisible.Should().BeTrue();

        filter.Text.Should().Be("approved.txt");
        filter.Text = "later.txt";
        form.ClickControl(add);

        processes.Should().HaveCount(2);
        repository.Module.GitExecutable.GetOutput("diff --cached --name-only").Trim().Should().Be("later.txt");
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormAddFiles_should_construct_and_use_existing_translation_keys()
    {
        FormAddFiles form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormAddFiles), "$this", "Text", "Add files");
        translation.Received(1).AddTranslationItem(nameof(FormAddFiles), "AddFiles", "Text", "Add files");
        translation.Received(1).AddTranslationItem(nameof(FormAddFiles), "ShowFiles", "Text", "Show files");
        translation.Received(1).AddTranslationItem(nameof(FormAddFiles), "force", "Text", "Force");
        translation.Received(1).AddTranslationItem(nameof(FormAddFiles), "label1", "Text", "Filter");
        form.Filter.Text.Should().Be(".");
    }

    private (IGitUICommands Commands, IGitModule Module) CreateCommands(params string[] refNames)
    {
        IReadOnlyList<IGitRef> refs = refNames.Select(name => CreateRef(name, isHead: !name.Contains('/'))).ToList();
        IGitVersion gitVersion = Substitute.For<IGitVersion>();
        gitVersion.SupportRebaseMerges.Returns(true);
        gitVersion.SupportUpdateRefs.Returns(true);

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GitVersion.Returns(gitVersion);
        module.GetRefs(Arg.Any<RefsFilter>()).Returns(refs);
        module.GetSelectedBranch().Returns("feature");
        module.GetEffectiveSetting<bool>(Arg.Any<string>()).Returns((bool?)false);
        module.GetRebaseDir().Returns(Path.Combine(_workingDirectory, ".git", "rebase-merge") + Path.DirectorySeparatorChar);
        module.IsDirtyDir().Returns(false);
        module.InTheMiddleOfRebase().Returns(false);
        module.InTheMiddleOfConflictedMerge().Returns(false);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        return (commands, module);
    }

    private GitModule CreateDivergedRepository(out ObjectId mainId, out ObjectId featureId)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        File.WriteAllText(Path.Combine(_workingDirectory, "base.txt"), "base line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "base.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "base" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "-M", "main" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });

        File.WriteAllText(Path.Combine(_workingDirectory, "main.txt"), "main line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "main.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "main" });
        mainId = module.GetCurrentCheckout();

        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "feature" });
        File.WriteAllText(Path.Combine(_workingDirectory, "feature.txt"), "feature line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "feature.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "feature" });
        featureId = module.GetCurrentCheckout();
        return module;
    }

    private GitModule CreateLinearRepository(
        out ObjectId firstId,
        out ObjectId secondId,
        out ObjectId thirdId)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        firstId = Commit("first");
        secondId = Commit("second");
        thirdId = Commit("third");
        return module;

        ObjectId Commit(string message)
        {
            File.AppendAllText(Path.Combine(_workingDirectory, "history.txt"), $"{message}{Environment.NewLine}");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "history.txt" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message.Quote() });
            return module.GetCurrentCheckout();
        }
    }

    private GitModule CreateConflictingRepository(bool secondConflict = false)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        module.SetSetting("sequence.editor", "true");

        File.WriteAllText(Path.Combine(_workingDirectory, "conflict.txt"), "base\n");
        Commit("base", "conflict.txt");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "-M", "main" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });

        File.WriteAllText(Path.Combine(_workingDirectory, "conflict.txt"), "main\n");
        Commit("main", "conflict.txt");

        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "feature" });
        File.WriteAllText(Path.Combine(_workingDirectory, "conflict.txt"), "feature\n");
        Commit("feature conflict", "conflict.txt");
        string secondFile = secondConflict ? "conflict.txt" : "after.txt";
        File.WriteAllText(Path.Combine(_workingDirectory, secondFile), "after\n");
        Commit("feature after", secondFile);
        return module;

        void Commit(string message, string file)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", file });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", message.Quote() });
        }
    }

    private static IGitRef CreateRef(string name, bool isHead)
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.Name.Returns(name);
        gitRef.IsHead.Returns(isHead);
        return gitRef;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the rebase dialog operation should complete before the timeout");
    }
}
