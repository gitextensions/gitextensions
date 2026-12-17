using System.ComponentModel.Design;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Extensibility.Translations.Xliff;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FormPullTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _bareRemoteDirectory = null!;
    private string _publisherDirectory = null!;
    private string _submoduleBareDirectory = null!;
    private string _submoduleSeedDirectory = null!;
    private string _workingDirectory = null!;
    private bool _autoStash;
    private bool? _autoPopStashAfterPull;
    private bool _closeProcessDialog;
    private bool _dontConfirmFetchAndPruneAll;
    private bool _dontConfirmResolveConflicts;
    private bool? _dontConfirmUpdateSubmodulesOnCheckout;
    private GitPullAction _formPullAction;
    private StubMessageBoxHost _messageBoxes = null!;
    private bool? _updateSubmodulesOnCheckout;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _autoStash = AppSettings.AutoStash;
        _autoPopStashAfterPull = AppSettings.AutoPopStashAfterPull;
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        _dontConfirmFetchAndPruneAll = AppSettings.DontConfirmFetchAndPruneAll.Value;
        _dontConfirmResolveConflicts = AppSettings.DontConfirmResolveConflicts.Value;
        _dontConfirmUpdateSubmodulesOnCheckout = AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value;
        _formPullAction = AppSettings.FormPullAction;
        _updateSubmodulesOnCheckout = AppSettings.UpdateSubmodulesOnCheckout;
        _messageBoxes = new StubMessageBoxHost { Result = WinFormsShims.DialogResult.No };
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;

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

        string testId = Guid.NewGuid().ToString("N");
        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PullTests-{testId}");
        _publisherDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PullTests-{testId}-publisher");
        _bareRemoteDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PullTests-{testId}.git");
        _submoduleBareDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PullTests-{testId}-submodule.git");
        _submoduleSeedDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PullTests-{testId}-submodule-seed");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.AutoStash.Value = _autoStash;
        AppSettings.AutoPopStashAfterPull.Value = _autoPopStashAfterPull;
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        AppSettings.DontConfirmFetchAndPruneAll.Value = _dontConfirmFetchAndPruneAll;
        AppSettings.DontConfirmResolveConflicts.Value = _dontConfirmResolveConflicts;
        AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value = _dontConfirmUpdateSubmodulesOnCheckout;
        AppSettings.FormPullAction.Value = _formPullAction;
        AppSettings.UpdateSubmodulesOnCheckout.Value = _updateSubmodulesOnCheckout;
        _serviceContainer.Dispose();
        DeleteDirectory(_workingDirectory);
        DeleteDirectory(_publisherDirectory);
        DeleteDirectory(_bareRemoteDirectory);
        DeleteDirectory(_submoduleSeedDirectory);
        DeleteDirectory(_submoduleBareDirectory);

        static void DeleteDirectory(string directory)
        {
            if (Directory.Exists(directory))
            {
                TestDirectory.Delete(directory);
            }
        }
    }

    [AvaloniaTest]
    public void FormPull_should_construct_and_use_existing_translation_keys()
    {
        FormPull form = new();
        form.FindControl<ComboBox>("Branches")!.Classes.Should().Contain("gitextensions-native-editable-list");
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormPull), "$this", "Text", "Pull");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "GroupPullFrom", "Text", "Pull from");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "GroupBranch", "Text", "Branch");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "GroupMergeOptions", "Text", "Merge options");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "GroupTagOptions", "Text", "Tag options");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "AddRemote", "Text", "Mana&ge remotes");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "PullFromRemote", "Text", "&Remote");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "PullFromUrl", "Text", "&URL");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Merge", "Text", "&Merge remote branch into current branch");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Rebase", "Text", "R&ebase current branch on top of remote branch, creates linear history (use with caution)");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Fetch", "Text", "Do not merge, only &fetch remote changes");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "ReachableTags", "Text", "Follow &tagopt, if not specified, fetch tags reachable from remote HEAD");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "NoTags", "Text", "Fetch &no tag");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "AllTags", "Text", "Fetch &all tags");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Unshallow", "Text", "Do&wnload full history");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Prune", "Text", "&Prune remote branches");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "PruneTags", "Text", "Prune remote branches an&d tags");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Mergetool", "Text", "&Solve conflicts");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Stash", "Text", "Stash &changes");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "AutoStash", "Text", "Auto stas&h");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "lblLocalBranch", "Text", "&Local branch");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "lblRemoteBranch", "Text", "Rem&ote branch");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "PullFromRemote", "Tooltip", "Remote repository to pull from");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "PullFromUrl", "Tooltip", "Url to pull from");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "lblLocalBranch", "Tooltip", "Local branch to create or reset to the remote branch selected.");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "lblRemoteBranch", "Tooltip", "Remote branch to pull. Leave empty to pull all branches.");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "Pull", "Text", "Pull");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "_buttonFetch", "Text", "&Fetch");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "_buttonPull", "Text", "&Pull");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "_formTitleFetch", "Text", "Fetch ({0})");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "_formTitlePull", "Text", "Pull ({0})");
        translation.Received(1).AddTranslationItem(nameof(FormPull), "_selectRemoteRepository", "Text", "Please select a remote repository");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    public void FormPull_should_register_its_authored_title_before_the_repository_caption()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        const string language = "Pull-caption-source-order";
        using TranslationTestScope translationScope = new(language);
        TranslationFile catalog = new("en", "test");
        typeof(Translator).GetField("_translation", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, new Dictionary<string, TranslationFile> { [string.Empty] = catalog });
        typeof(Translator).GetField("_name", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, language);

        using FormPull runtime = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Merge);
        runtime.Title.Should().StartWith("Pull (");

        using FormPull sourceDefaults = new();
        ITranslation emitted = Substitute.For<ITranslation>();
        sourceDefaults.AddTranslationItems(emitted);
        emitted.Received(1).AddTranslationItem(nameof(FormPull), "$this", "Text", "Pull");
    }

    [AvaloniaTest]
    public void FormPull_should_show_remote_branches_and_fetch_mode()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Fetch);

        form.Show();
        try
        {
            ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")
                ?? throw new InvalidOperationException("Remote selector was not created.");
            TextBox localBranch = form.FindControl<TextBox>("localBranch")
                ?? throw new InvalidOperationException("Local branch field was not created.");
            ComboBox remoteBranch = form.FindControl<ComboBox>("Branches")
                ?? throw new InvalidOperationException("Remote branch field was not created.");
            Button pull = form.FindControl<Button>("Pull")
                ?? throw new InvalidOperationException("Pull button was not created.");
            Label localBranchLabel = form.FindControl<Label>("lblLocalBranch")
                ?? throw new InvalidOperationException("Local branch label was not created.");
            Label remoteBranchLabel = form.FindControl<Label>("lblRemoteBranch")
                ?? throw new InvalidOperationException("Remote branch label was not created.");

            remotes.SelectedItem.Should().Be("origin");
            localBranch.Text.Should().BeEmpty("fetch mode may target a separately named local branch");
            localBranch.IsEnabled.Should().BeTrue();
            remoteBranch.Text.Should().BeNullOrEmpty();
            localBranchLabel.Content.Should().Be("_Local branch");
            remoteBranchLabel.Content.Should().Be("Rem_ote branch");
            pull.Content.Should().Be("_Fetch");
            pull.IsEnabled.Should().BeTrue();
            form.Title.Should().StartWith("Fetch (");
            form.FindControl<HeaderedContentControl>("GroupTagOptions").Should().NotBeNull();
            form.FindControl<RadioButton>("PullFromUrl").Should().NotBeNull();
            form.FindControl<CheckBox>("Prune").Should().NotBeNull();
            Avalonia.Media.Imaging.WriteableBitmap? frame = form.CaptureRenderedFrame();
            frame.Should().NotBeNull("the complete pull dialog should render headlessly");
            frame!.PixelSize.Width.Should().Be(
                674 + GitUI.Properties.Images.HelpPullFetch.PixelSize.Width - 40,
                "the source help control grows the host by the displayed image width minus its Designer width");

            Control mainPanel = form.FindControl<Control>("MainPanel")!;
            Control mainLayout = form.FindControl<Control>("MainLayout")!;
            Control panelRight = form.FindControl<Control>("PanelRight")!;
            Control groupPullFrom = form.FindControl<Control>("GroupPullFrom")!;
            Control groupBranch = form.FindControl<Control>("GroupBranch")!;
            Control groupMergeOptions = form.FindControl<Control>("GroupMergeOptions")!;
            Control groupTagOptions = form.FindControl<Control>("GroupTagOptions")!;
            Control controlsPanel = form.FindControl<Control>("ControlsPanel")!;
            CheckBox prune = form.FindControl<CheckBox>("Prune")!;
            CheckBox pruneTags = form.FindControl<CheckBox>("PruneTags")!;
            CheckBox autoStash = form.FindControl<CheckBox>("AutoStash")!;

            mainPanel.Should().BeOfType<GitUI.Compat.WinFormsControls.Panel>();
            mainLayout.Should().BeOfType<GitUI.Compat.WinFormsControls.TableLayoutPanel>();
            panelRight.Should().BeOfType<GitUI.Compat.WinFormsControls.Panel>();
            ((Decorator)mainPanel).Padding.Should().Be(new Avalonia.Thickness(9));
            mainLayout.Margin.Should().Be(new Avalonia.Thickness(0));
            panelRight.Margin.Should().Be(new Avalonia.Thickness(3));
            groupPullFrom.Bounds.Height.Should().Be(92);
            groupBranch.Bounds.Should().Be(new Avalonia.Rect(3, 101, 598, 91));
            groupMergeOptions.Bounds.Should().Be(new Avalonia.Rect(3, 198, 598, 103));
            groupTagOptions.Bounds.Should().Be(new Avalonia.Rect(3, 307, 598, 103));
            prune.Bounds.Width.Should().Be(ExpectedCheckBoxWidth(prune));
            pruneTags.Bounds.Width.Should().Be(ExpectedCheckBoxWidth(pruneTags));
            autoStash.Bounds.Width.Should().Be(ExpectedCheckBoxWidth(autoStash));
            if (OperatingSystem.IsWindows())
            {
                prune.Bounds.Width.Should().Be(149);
                pruneTags.Bounds.Width.Should().Be(197);
                autoStash.Bounds.Width.Should().Be(82);
            }

            controlsPanel.Bounds.Y.Should().Be(484);
            controlsPanel.Bounds.Height.Should().Be(41);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_resolve_the_configured_merge_ref_when_the_branch_box_is_empty()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        string branch = module.GetSelectedBranch();
        module.SetSetting($"branch.{branch}.merge", $"refs/heads/{branch}");
        using FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Merge);
        form.Show();
        ComboBox branches = form.FindControl<ComboBox>("Branches")!;
        branches.Text.Should().BeNullOrEmpty();
        MethodInfo resolve = typeof(FormPull).GetMethod("CalculateRemoteBranchNameBasedOnBranchesText", BindingFlags.Instance | BindingFlags.NonPublic)!;
        resolve.Invoke(form, null).Should().Be(branch);
        branches.Text = "release";
        resolve.Invoke(form, null).Should().Be("release");
    }

    [AvaloniaTest]
    public void Pull_input_should_use_the_configured_upstream_and_leave_the_remote_branch_empty_on_reopen()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        GitUICommands commands = new(_serviceContainer, module);
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoStash.Value = false;
        AppSettings.UpdateSubmodulesOnCheckout.Value = false;
        using (FormPull form = new(commands, defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Merge))
        {
            form.Show();
            form.FindControl<ComboBox>("Branches")!.Text.Should().BeNullOrEmpty();
            using IDisposable? frame = form.CaptureRenderedFrame();
            Button pull = form.FindControl<Button>("Pull")!;
            Point point = pull.TranslatePoint(new Rect(pull.Bounds.Size).Center, form)!.Value;
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);
            module.GetCurrentCheckout().Should().Be(remoteCommit);
        }

        using FormPull reopened = new(commands, defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Merge);
        reopened.Show();
        reopened.FindControl<ComboBox>("Branches")!.Text.Should().BeNullOrEmpty();
        reopened.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!.SelectedItem.Should().Be("origin");
    }

    private static double ExpectedCheckBoxWidth(CheckBox checkBox)
    {
        string text = checkBox.Content as string ?? string.Empty;
        text = AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(text);
        return Math.Ceiling(WinFormsTextMeasurer.MeasureSize(checkBox, text).Width + 26);
    }

    [AvaloniaTest]
    public void FormPull_should_use_the_exact_configured_or_selected_remote([Values] bool selectExplicitly)
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "Origin", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.SetSetting($"branch.{module.GetSelectedBranch()}.remote", selectExplicitly ? "origin" : "Origin");

        using FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: null, GitPullAction.Fetch);
        form.Show();
        ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
        if (selectExplicitly)
        {
            remotes.SelectedItem = remotes.Items.Cast<string>().Single(remote => remote == "Origin");
            Dispatcher.UIThread.RunJobs();
        }

        remotes.Text.Should().Be("Origin");
        remotes.SelectedItem.Should().Be("Origin");
    }

    [AvaloniaTest]
    public void FormPull_should_offer_only_branches_of_the_selected_remote()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "team/review", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "team/reviewer", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/team/review/topic/first", "HEAD" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/team/reviewer/other", "HEAD" }).Should().BeTrue();

        using FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: "team/review", GitPullAction.Fetch);
        form.Show();
        ComboBox branch = form.FindControl<ComboBox>("Branches")!;
        branch.IsDropDownOpen = true;

        branch.Items.Cast<string>().Should().Equal(string.Empty, "topic/first");
    }

    [AvaloniaTest]
    public void FormPull_should_validate_an_empty_URL_when_the_user_clicks_Pull()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        using FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        form.Show();
        try
        {
            form.FindControl<RadioButton>("PullFromUrl")!.IsChecked = true;
            form.FindControl<ComboBox>("comboBoxPullSource")!.Text = string.Empty;
            Button pull = form.FindControl<Button>("Pull")!;
            Point point = pull.TranslatePoint(new Rect(pull.Bounds.Size).Center, form)!.Value;
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);

            _messageBoxes.Messages.Should().Contain("Please select a source directory");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void StartPullDialogAndPullImmediately_should_pull_from_a_local_bare_remote()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;
        try
        {
            GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
            string branch = module.GetSelectedBranch();
            GitUICommands commands = new(_serviceContainer, module);
            FormPull owner = new(commands, branch, "origin", GitPullAction.Merge);
            owner.Show();

            bool result;
            bool pullCompleted;
            try
            {
                result = commands.StartPullDialogAndPullImmediately(
                    out pullCompleted,
                    owner,
                    remoteBranch: branch,
                    remote: "origin",
                    GitPullAction.Merge);
            }
            finally
            {
                owner.Close();
            }

            result.Should().BeTrue();
            pullCompleted.Should().BeTrue();
            module.GetCurrentCheckout().Should().Be(remoteCommit);
            File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).Should().Contain("remote line");
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormPull_should_keep_the_approved_merge_through_the_script_modal(bool closeBeforeGit)
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoStash.Value = false;
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        ObjectId localCommit = module.GetCurrentCheckout();
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        _serviceContainer.RemoveService(typeof(IScriptsRunner));
        _serviceContainer.AddService(typeof(IScriptsRunner), scripts);
        using FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        RadioButton fetch = form.FindControl<RadioButton>("Fetch")!;
        List<FormProcess> processes = [];
        using IDisposable opened = RecordPullProcesses(processes);
        List<ScriptEvent> events = [];
        using TranslationTestScope translation = new("");
        using UpstreamTaskDialogObserver modal = new(dialog =>
        {
            form.ClickControl(fetch);
            form.ClickControl(form.FindControl<Button>("Pull")!);
            fetch.IsChecked.Should().BeFalse();
            UpstreamTaskDialogObserver.Click(dialog, "OK");
        });
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), form).Returns(call =>
        {
            ScriptEvent scriptEvent = call.Arg<ScriptEvent>();
            events.Add(scriptEvent);
            if (scriptEvent == ScriptEvent.BeforeFetch)
            {
                if (closeBeforeGit)
                {
                    form.Close();
                }
                else
                {
                    TaskDialogPage confirmation = new() { Caption = "Before fetch script" };
                    confirmation.Buttons.Add(TaskDialogButton.OK);
                    TaskDialog.ShowDialog(form, confirmation);
                }
            }

            return true;
        });

        form.Show();
        Dispatcher.UIThread.RunJobs();
        WinFormsShims.DialogResult result = form.PullChanges(form);

        modal.Failure.Should().BeNull();
        modal.Count.Should().Be(closeBeforeGit ? 0 : 1);
        if (closeBeforeGit)
        {
            result.Should().Be(WinFormsShims.DialogResult.Cancel);
            processes.Should().BeEmpty();
            events.Should().Equal(ScriptEvent.BeforePull, ScriptEvent.BeforeFetch);
            module.GetCurrentCheckout().Should().Be(localCommit);
        }
        else
        {
            result.Should().Be(WinFormsShims.DialogResult.OK);
            processes.Should().ContainSingle().Which.ProcessArguments.Should().Contain("pull");
            events.Should().Equal(ScriptEvent.BeforePull, ScriptEvent.BeforeFetch, ScriptEvent.AfterFetch, ScriptEvent.AfterPull);
            module.GetCurrentCheckout().Should().Be(remoteCommit);
        }
    }

    [AvaloniaTest]
    public void StartPullDialogAndPullImmediately_should_fetch_without_changing_head()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        try
        {
            GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
            ObjectId localCommit = module.GetCurrentCheckout();
            string branch = module.GetSelectedBranch();
            GitUICommands commands = new(_serviceContainer, module);
            FormPull owner = new(commands, defaultRemoteBranch: null, "origin", GitPullAction.Fetch);
            owner.Show();

            bool result;
            bool fetchCompleted;
            try
            {
                result = commands.StartPullDialogAndPullImmediately(
                    out fetchCompleted,
                    owner,
                    remoteBranch: null,
                    remote: "origin",
                    GitPullAction.Fetch);
            }
            finally
            {
                owner.Close();
            }

            result.Should().BeTrue();
            fetchCompleted.Should().BeTrue();
            module.GetCurrentCheckout().Should().Be(localCommit);
            module.RevParse($"refs/remotes/origin/{branch}").Should().Be(remoteCommit);
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeFetch, ScriptEvent.AfterFetch);
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormPull_should_keep_the_confirmed_prune_mode_and_ignore_a_closed_owner(bool closeBeforeGit)
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoStash.Value = false;
        AppSettings.DontConfirmFetchAndPruneAll.Value = false;
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        ObjectId localCommit = module.GetCurrentCheckout();
        string branch = module.GetSelectedBranch();
        using FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, "origin", GitPullAction.FetchPruneAll);
        List<FormProcess> processes = [];
        using IDisposable opened = RecordPullProcesses(processes);
        using TranslationTestScope translation = new("");
        using UpstreamTaskDialogObserver modal = new(dialog =>
        {
            if (!closeBeforeGit)
            {
                form.ClickControl(form.FindControl<RadioButton>("Merge")!);
                form.ClickControl(form.FindControl<CheckBox>("Prune")!);
                form.ClickControl(form.FindControl<Button>("Pull")!);
                form.FindControl<CheckBox>("Prune")!.IsChecked.Should().BeTrue();
            }

            UpstreamTaskDialogObserver.Click(dialog, "Yes");
            if (closeBeforeGit)
            {
                form.Close();
            }
        });
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            WinFormsShims.DialogResult result = form.PullAndShowDialogWhenFailed(closeBeforeGit ? null : form, "origin", GitPullAction.FetchPruneAll);

            modal.Failure.Should().BeNull();
            modal.Count.Should().Be(1);
            module.GetCurrentCheckout().Should().Be(localCommit);
            if (closeBeforeGit)
            {
                result.Should().Be(WinFormsShims.DialogResult.Cancel);
                processes.Should().BeEmpty();
                module.RevParse($"refs/remotes/origin/{branch}").Should().Be(localCommit);
            }
            else
            {
                result.Should().Be(WinFormsShims.DialogResult.OK);
                processes.Should().ContainSingle().Which.ProcessArguments.Should().Contain("fetch").And.Contain("--prune");
                module.RevParse($"refs/remotes/origin/{branch}").Should().Be(remoteCommit);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_prune_only_the_remote_offered_before_a_reentrant_edit()
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoStash.Value = false;
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        ObjectId local = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand($"remote add backup {_bareRemoteDirectory.Quote()}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/stale {local}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/backup/stale {local}").Should().BeTrue();
        module.SetSetting($"branch.{module.GetSelectedBranch()}.merge", "refs/heads/unavailable");
        using FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, "origin", GitPullAction.Merge);
        ComboBox remote = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
        form.FindControl<ComboBox>("Branches")!.Text = string.Empty;
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) => processes.Add(process));
        using UpstreamTaskDialogObserver prompt = new(window =>
        {
            window.Title.Should().Be("Pull was rejected");
            remote.SelectedItem = "backup";
            UpstreamTaskDialogObserver.Click(window, "Yes");
        });
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        using IDisposable closeProcesses = DispatcherTimer.Run(() =>
        {
            foreach (FormProcess process in processes.ToArray().Where(process => process.IsVisible))
            {
                if (process.GetOkButton().IsEnabled && process.ErrorOccurred())
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(25));
        form.Show();

        form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);

        prompt.Failure.Should().BeNull();
        prompt.Count.Should().Be(1);
        processes.Should().HaveCount(2);
        processes[1].ProcessArguments.Should().Contain("remote prune").And.Contain("origin").And.NotContain("backup");
        module.RevParse("refs/remotes/origin/stale").IsZero.Should().BeTrue();
        module.RevParse("refs/remotes/backup/stale").Should().Be(local);
    }

    [AvaloniaTest]
    public void FormPull_should_configure_fetch_and_prune_all()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        FormPull form = new(new GitUICommands(_serviceContainer, module), defaultRemoteBranch: null, defaultRemote: null, GitPullAction.FetchPruneAll);
        try
        {
            FormPull.TestAccessor accessor = form.GetTestAccessor();

            accessor.Fetch.IsChecked.Should().BeTrue();
            accessor.Remotes.Text.Should().Be("[ All ]");
            accessor.Prune.IsChecked.Should().BeTrue();
            accessor.PruneTags.IsChecked.Should().BeFalse();
            accessor.Merge.IsEnabled.Should().BeFalse();
            accessor.Rebase.IsEnabled.Should().BeFalse();
            accessor.LocalBranch.IsEnabled.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_build_rebase_and_complete_fetch_arguments()
    {
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        TestConsoleCommandRecorder recorder = TestConsoleCommandRecorder.Install(_serviceContainer);
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoStash.Value = false;
        AppSettings.UpdateSubmodulesOnCheckout.Value = false;
        FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            FormPull.TestAccessor accessor = form.GetTestAccessor();
            RadioButton noTags = form.FindControl<RadioButton>("NoTags")!;
            RadioButton allTags = form.FindControl<RadioButton>("AllTags")!;
            CheckBox unshallow = form.FindControl<CheckBox>("Unshallow")!;

            accessor.Rebase.IsChecked = true;
            noTags.IsChecked = true;
            unshallow.IsChecked = true;
            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            string rebaseArguments = recorder.Arguments.Should().ContainSingle().Which;
            rebaseArguments.Should().Contain("pull");
            rebaseArguments.Should().Contain("--rebase");
            rebaseArguments.Should().Contain("--no-tags");
            rebaseArguments.Should().Contain("--unshallow");

            accessor.Fetch.IsChecked = true;
            allTags.IsChecked = true;
            accessor.PruneTags.IsChecked = true;
            form.FindControl<ComboBox>("Branches")!.Text = string.Empty;
            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            recorder.Arguments.Should().HaveCount(2);
            string fetchArguments = recorder.Arguments[1];
            fetchArguments.Should().Contain("fetch");
            fetchArguments.Should().Contain("--tags");
            fetchArguments.Should().Contain("--unshallow");
            fetchArguments.Should().Contain("--prune");
            fetchArguments.Should().Contain("--prune-tags");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_pull_from_a_portable_local_path_without_a_configured_remote()
    {
        AppSettings.CloseProcessDialog.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        string branch = module.GetSelectedBranch();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "remove", "origin" });
        FormPull form = new(new GitUICommands(_serviceContainer, module), branch, defaultRemote: null, GitPullAction.Merge);
        try
        {
            form.FindControl<RadioButton>("PullFromUrl")!.IsChecked = true;
            form.FindControl<ComboBox>("comboBoxPullSource")!.Text = _bareRemoteDirectory;
            form.FindControl<ComboBox>("Branches")!.Text = branch;

            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            form.ErrorOccurred.Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(remoteCommit);
            scriptEvents.Events.Should().Equal(
                ScriptEvent.BeforePull,
                ScriptEvent.BeforeFetch,
                ScriptEvent.AfterFetch,
                ScriptEvent.AfterPull);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_restore_auto_stashed_changes_after_pull()
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoPopStashAfterPull.Value = true;
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        string localFile = Path.Combine(_workingDirectory, "local.txt");
        File.WriteAllText(localFile, "local edit\n");
        FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            form.GetTestAccessor().AutoStash.IsChecked = true;

            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            form.ErrorOccurred.Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(remoteCommit);
            File.ReadAllLines(localFile).Should().Equal("local edit");
            module.GitExecutable.GetOutput(new GitArgumentBuilder("stash") { "list" }).Should().BeEmpty();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_restore_its_own_stash_when_a_newer_one_appears_during_confirmation()
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoPopStashAfterPull.Value = null;
        using TranslationTestScope translation = new("");
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        string localFile = Path.Combine(_workingDirectory, "local.txt");
        File.WriteAllText(localFile, "changes from pull\n");
        ObjectId newer = default;
        using UpstreamTaskDialogObserver confirmation = new(window =>
        {
            File.WriteAllText(localFile, "newer stash\n");
            module.GitExecutable.RunCommand("stash push -m newer-stash").Should().BeTrue();
            newer = module.RevParse("refs/stash");
            UpstreamTaskDialogObserver.Click(window, "Yes");
        });
        using FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            form.GetTestAccessor().AutoStash.IsChecked = true;

            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);

            form.ErrorOccurred.Should().BeFalse();
            confirmation.Count.Should().Be(1);
            confirmation.Failure.Should().BeNull();
            module.GetCurrentCheckout().Should().Be(remoteCommit);
            File.ReadAllLines(localFile).Should().Equal("changes from pull");
            module.GetStashes().Should().ContainSingle();
            module.RevParse("refs/stash").Should().Be(newer);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("cancel")]
    [TestCase("No")]
    public void FormPull_should_not_persist_a_dismissed_verified_auto_pop_stash_prompt(string answer)
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoPopStashAfterPull.Value = null;
        using TranslationTestScope translation = new("");
        GitModule module = CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit);
        string localFile = Path.Combine(_workingDirectory, "local.txt");
        File.WriteAllText(localFile, "changes kept in the stash");
        FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            using UpstreamTaskDialogObserver observer = new(window =>
            {
                window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                if (answer == "cancel")
                {
                    window.Close();
                }
                else
                {
                    UpstreamTaskDialogObserver.Click(window, answer);
                }
            });
            form.GetTestAccessor().AutoStash.IsChecked = true;

            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);

            observer.Count.Should().Be(1);
            observer.Failure.Should().BeNull();
            AppSettings.AutoPopStashAfterPull.Value.Should().Be(answer == "cancel" ? null : false);
            form.ErrorOccurred.Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(remoteCommit);
            File.ReadAllLines(localFile).Should().Equal("initial local");
            module.GetStashes().Should().ContainSingle();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_offer_conflict_recovery_after_a_failed_merge()
    {
        AppSettings.DontConfirmResolveConflicts.Value = false;
        AppSettings.AutoStash.Value = false;
        TestScriptEventRecorder scripts = TestScriptEventRecorder.Install(_serviceContainer);
        bool confirmationPresented = false;
        MessageBoxTestSupport.TaskDialogPresenter = (_, _) =>
        {
            confirmationPresented = true;
            return TaskDialogButton.No;
        };
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "local line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "local-conflict" });
        FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            FormProcess? observed = null;
            bool completed = false;
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormProcess process)
                {
                    observed = process;
                }
            });
            DateTime timeout = DateTime.UtcNow.AddSeconds(30);
            using IDisposable closeProcess = DispatcherTimer.Run(() =>
            {
                if (observed is not { IsVisible: true } process)
                {
                    return true;
                }

                if (process.GetOkButton().IsEnabled)
                {
                    completed = true;
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= timeout)
                {
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                return true;
            }, TimeSpan.FromMilliseconds(25));

            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            completed.Should().BeTrue("the conflicting pull process should finish");
            form.ErrorOccurred.Should().BeTrue();
            module.InTheMiddleOfConflictedMerge().Should().BeTrue(
                "the pull should fail because of the expected content conflict, but its output was:{0}{1}",
                Environment.NewLine,
                observed?.GetOutputString());
            scripts.Events.Should().Equal(ScriptEvent.BeforePull, ScriptEvent.BeforeFetch, ScriptEvent.AfterFetch, ScriptEvent.AfterPull);
            confirmationPresented.Should().BeTrue("the failed pull should offer the shared conflict-resolution flow");
        }
        finally
        {
            MessageBoxTestSupport.TaskDialogPresenter = TaskDialog.ShowDialog;
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPull_should_initialize_a_newly_pulled_submodule()
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UpdateSubmodulesOnCheckout.Value = true;
        GitModule module = CreateRepositoryWithNewRemoteCommit(out _);
        AddSubmoduleToPublisher(module);
        module.SetSetting("protocol.file.allow", "always");
        string? originalAllowedProtocols = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
        FormPull form = new(new GitUICommands(_serviceContainer, module), module.GetSelectedBranch(), "origin", GitPullAction.Merge);
        try
        {
            form.PullChanges(form).Should().Be(WinFormsShims.DialogResult.OK);
            form.ErrorOccurred.Should().BeFalse();
            module.GetSubmodule("deps/sample").IsValidGitWorkingDir().Should().BeTrue();
        }
        finally
        {
            form.Close();
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", originalAllowedProtocols);
        }
    }

    private static IDisposable RecordPullProcesses(List<FormProcess> processes)
        => Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) =>
        {
            processes.Add(process);
            Button ok = process.GetOkButton();
            ok.PropertyChanged += (_, args) =>
            {
                if (args.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                {
                    Dispatcher.UIThread.Post(process.Close);
                }
            };
            if (ok.IsEnabled && process.ErrorOccurred())
            {
                Dispatcher.UIThread.Post(process.Close);
            }
        });

    private GitModule CreateRepositoryWithNewRemoteCommit(out ObjectId remoteCommit)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "initial line\n");
        File.WriteAllText(Path.Combine(_workingDirectory, "local.txt"), "initial local\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt", "local.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });

        string branch = module.GetSelectedBranch();
        // Seed the bare remote from the initial commit before opening it through Git's transport.
        module.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", "--bare", ".", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "-f", "origin", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { $"--set-upstream-to=origin/{branch}", branch }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", _bareRemoteDirectory.Quote(), _publisherDirectory.Quote() }).Should().BeTrue();

        GitModule publisher = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _publisherDirectory);
        publisher.SetSetting("user.name", "Avalonia Publisher");
        publisher.SetSetting("user.email", "publisher@example.com");
        File.WriteAllText(Path.Combine(_publisherDirectory, "tracked.txt"), "remote line\n");
        publisher.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        publisher.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "remote-commit" });
        publisher.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "--quiet", "origin", branch });
        remoteCommit = publisher.GetCurrentCheckout();
        return module;
    }

    private void AddSubmoduleToPublisher(GitModule module)
    {
        Directory.CreateDirectory(_submoduleSeedDirectory);
        GitModule seed = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _submoduleSeedDirectory);
        seed.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        seed.SetSetting("user.name", "Avalonia Submodule");
        seed.SetSetting("user.email", "submodule@example.com");
        File.WriteAllText(Path.Combine(_submoduleSeedDirectory, "README.md"), "submodule\n");
        seed.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "README.md" });
        seed.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "submodule-initial" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", "--bare", _submoduleSeedDirectory, _submoduleBareDirectory });

        GitModule publisher = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _publisherDirectory);
        GitArgumentBuilder addSubmodule = new("submodule")
        {
            new GitConfigItem("protocol.file.allow", "always"),
            "add",
            _submoduleBareDirectory.Quote(),
            "deps/sample",
        };
        publisher.GitExecutable.RunCommand(addSubmodule);
        publisher.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "add-submodule" });
        publisher.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "--quiet", "origin", module.GetSelectedBranch() });
    }

    [AvaloniaTest]
    [TestCase("repeat", 1)]
    [TestCase("close while running", 0)]
    [TestCase("close during confirmation", 1)]
    public async Task FormPull_should_keep_merge_tool_completion_with_the_original_dialog(string change, int expectedQuestions)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetSelectedBranch().Returns("main");
        module.GetRemoteNames().Returns(Array.Empty<string>());
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
        using ManualResetEventSlim releaseTool = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.When(candidate => candidate.RunMergeTool()).Do(_ =>
        {
            started.TrySetResult();
            releaseTool.Wait(deadline.Token);
        });

        using FormPull form = new(new GitUICommands(_serviceContainer, module), null, null, GitPullAction.Merge);
        bool commitOpened = false;
        using IDisposable windowOpened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormCommit)
            {
                commitOpened = true;
                Dispatcher.UIThread.Post(window.Close);
            }
        });
        form.Show();
        try
        {
            form.Mergetool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await started.Task.WaitAsync(deadline.Token);
            if (change == "repeat")
            {
                form.IsEnabled.Should().BeFalse();
                form.ClickControl(form.Mergetool);
            }
            else if (change == "close while running")
            {
                form.Close();
            }
            else
            {
                _messageBoxes.OnQuestion = form.Close;
                _messageBoxes.Result = WinFormsShims.DialogResult.Yes;
            }
        }
        finally
        {
            releaseTool.Set();
        }

        await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        module.Received(1).RunMergeTool();
        _messageBoxes.Messages.Count(message => message.Contains("Are all merge conflicts solved?", StringComparison.Ordinal))
            .Should().Be(expectedQuestions);
        commitOpened.Should().BeFalse();
        form.Close();
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Result { get; set; }
        public Action? OnQuestion { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            if (buttons is WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel)
            {
                OnQuestion?.Invoke();
                return Result;
            }

            return WinFormsShims.DialogResult.OK;
        }
    }
}
