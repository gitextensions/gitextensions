using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CherryPickTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _originalAddReference;
    private bool _originalAutoCommit;

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _originalAutoCommit = AppSettings.CommitAutomaticallyAfterCherryPick;
        _originalAddReference = AppSettings.AddCommitReferenceToCherryPick;

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(new GitDirectoryResolver(fileSystem));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.CherryPickTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.CommitAutomaticallyAfterCherryPick.Value = _originalAutoCommit;
        AppSettings.AddCommitReferenceToCherryPick.Value = _originalAddReference;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormCherryPick_should_construct_with_the_original_controls()
    {
        FormCherryPick form = new();
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();

        accessor.Pick.Should().NotBeNull();
        accessor.Abort.Should().NotBeNull();
        accessor.ParentsVisible.Should().BeFalse();
        accessor.BuildCherryPickCommand().Should().BeNull();
    }

    [AvaloniaTest]
    public void FormCherryPick_should_load_and_save_options_only_after_success()
    {
        AppSettings.CommitAutomaticallyAfterCherryPick.Value = false;
        AppSettings.AddCommitReferenceToCherryPick.Value = false;
        FormCherryPick form = CreateForm(new GitRevision(ObjectId.Random()), isMerge: false);
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();

        accessor.Load();
        accessor.AutoCommit.IsChecked.Should().BeFalse();
        accessor.AddReference.IsChecked.Should().BeFalse();
        accessor.AutoCommit.IsChecked = true;
        accessor.AddReference.IsChecked = true;
        form.DialogResult = WinFormsShims.DialogResult.Cancel;
        accessor.Save();
        AppSettings.CommitAutomaticallyAfterCherryPick.Value.Should().BeFalse();
        AppSettings.AddCommitReferenceToCherryPick.Value.Should().BeFalse();

        form.DialogResult = WinFormsShims.DialogResult.OK;
        accessor.Save();
        AppSettings.CommitAutomaticallyAfterCherryPick.Value.Should().BeTrue();
        AppSettings.AddCommitReferenceToCherryPick.Value.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormCherryPick_should_build_the_original_non_merge_options()
    {
        GitRevision revision = new(ObjectId.Parse("0123456789abcdef0123456789abcdef01234567"));
        FormCherryPick form = CreateForm(revision, isMerge: false);
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();
        accessor.Load();
        accessor.AutoCommit.IsChecked = false;
        accessor.AddReference.IsChecked = true;

        ArgumentString? command = accessor.BuildCherryPickCommand();

        command.Should().Be(Commands.CherryPick(revision.ObjectId, commit: false, "-x"));
        accessor.ParentsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Merge_parent_dialog_should_size_for_and_allow_selecting_six_real_parents(bool revert)
    {
        (GitModule module, GitRevision regularRevision) = CreateRepositoryWithCherryPickSource();
        ObjectId baseCommit = module.GetCurrentCheckout();
        string tree = module.GitExecutable.GetOutput("rev-parse HEAD^{tree}").Trim();
        ObjectId[] parents = [.. Enumerable.Range(1, 6).Select(index =>
            ObjectId.Parse(module.GitExecutable.GetOutput(
                $"commit-tree {tree} -p {baseCommit} -m \"Parent {index}\"").Trim()))];
        string parentArguments = string.Join(' ', parents.Select(parent => $"-p {parent}"));
        ObjectId merge = ObjectId.Parse(module.GitExecutable.GetOutput(
            $"commit-tree {tree} {parentArguments} -m \"Six-parent merge\"").Trim());
        GitRevision mergeRevision = module.GetRevision(merge, shortFormat: true, loadRefs: false);
        module.GetParentRevisions(merge).Select(parent => parent.ObjectId).Should().Equal(parents);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        double regularMinimum;
        double regularHeight;
        using (GitExtensionsDialog regularDialog = CreateDialog(regularRevision))
        {
            regularDialog.Show();
            Dispatcher.UIThread.RunJobs();
            regularDialog.UpdateLayout();
            regularMinimum = regularDialog.MinHeight;
            regularHeight = regularDialog.ClientSize.Height;
            regularDialog.FindControl<ListBox>("lvParentsList")!.IsEffectivelyVisible.Should().BeFalse();
            regularDialog.FindControl<CheckBox>(revert ? "AutoCommit" : "cbxAutoCommit")!.IsFocused.Should().BeTrue();
            regularDialog.Close();
        }

        using GitExtensionsDialog mergeDialog = CreateDialog(mergeRevision);
        try
        {
            mergeDialog.Show();
            Dispatcher.UIThread.RunJobs();
            mergeDialog.UpdateLayout();
            ListBox list = mergeDialog.FindControl<ListBox>("lvParentsList")!;
            Control option = mergeDialog.FindControl<Control>(revert ? "AutoCommit" : "cbxAutoCommit")!;
            Button accept = mergeDialog.FindControl<Button>(revert ? "Revert" : "btnPick")!;
            list.ItemCount.Should().Be(6);
            list.SelectedIndex.Should().Be(0);
            list.IsKeyboardFocusWithin.Should().BeTrue();
            mergeDialog.ClientSize.Height.Should().BeGreaterThan(regularHeight);
            mergeDialog.MinHeight.Should().BeGreaterThan(regularMinimum);

            ListBoxItem last = list.ContainerFromIndex(5).Should().BeOfType<ListBoxItem>().Which;
            Point lastCenter = last.TranslatePoint(new Point(last.Bounds.Width / 2, last.Bounds.Height / 2), mergeDialog)!.Value;
            Point optionTop = option.TranslatePoint(default, mergeDialog)!.Value;
            Point optionBottom = option.TranslatePoint(new Point(0, option.Bounds.Height), mergeDialog)!.Value;
            Point acceptTop = accept.TranslatePoint(default, mergeDialog)!.Value;
            Point acceptBottom = accept.TranslatePoint(new Point(0, accept.Bounds.Height), mergeDialog)!.Value;
            lastCenter.Y.Should().BeLessThan(optionTop.Y);
            optionBottom.Y.Should().BeLessThanOrEqualTo(acceptTop.Y);
            acceptBottom.Y.Should().BeLessThanOrEqualTo(mergeDialog.ClientSize.Height);

            mergeDialog.MouseDown(lastCenter, MouseButton.Left);
            mergeDialog.MouseUp(lastCenter, MouseButton.Left);
            list.SelectedIndex.Should().Be(5);
        }
        finally
        {
            mergeDialog.Close();
        }

        GitExtensionsDialog CreateDialog(GitRevision revision)
            => revert ? new FormRevertCommit(commands, revision) : new FormCherryPick(commands, revision);
    }

    [AvaloniaTest]
    public void FormCherryPick_should_keep_focus_on_the_picker_when_the_revision_changes()
    {
        GitRevision merge = new(ObjectId.Random());
        GitRevision firstParent = new(ObjectId.Random());
        GitRevision secondParent = new(ObjectId.Random());
        using FormCherryPick form = CreateForm(merge, isMerge: true, [firstParent, secondParent]);
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            Button picker = form.FindControl<Button>("btnChooseRevision")!;
            picker.Focus().Should().BeTrue();

            form.Revision = firstParent;
            accessor.RevisionChanged();
            Dispatcher.UIThread.RunJobs();
            accessor.Parents.IsEffectivelyVisible.Should().BeFalse();
            picker.IsFocused.Should().BeTrue();

            form.Revision = merge;
            accessor.RevisionChanged();
            Dispatcher.UIThread.RunJobs();
            accessor.Parents.IsEffectivelyVisible.Should().BeTrue();
            accessor.Parents.SelectedIndex.Should().Be(0);
            picker.IsFocused.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCherryPick_should_require_and_use_the_selected_merge_parent()
    {
        GitRevision revision = new(ObjectId.Parse("89abcdef0123456789abcdef0123456789abcdef"));
        GitRevision firstParent = new(ObjectId.Parse("3333333333333333333333333333333333333333"))
        {
            Author = "First Author",
            Subject = "First parent",
        };
        GitRevision secondParent = new(ObjectId.Parse("4444444444444444444444444444444444444444"))
        {
            Author = "Second Author",
            Subject = "Second parent",
        };
        FormCherryPick form = CreateForm(revision, isMerge: true, [firstParent, secondParent]);
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();
        accessor.Load();

        accessor.ParentsVisible.Should().BeTrue();
        accessor.Parents.ItemCount.Should().Be(2);
        accessor.Parents.SelectedIndex.Should().Be(0);
        accessor.Parents.SelectedIndex = 1;
        accessor.BuildCherryPickCommand().Should().Be(
            Commands.CherryPick(revision.ObjectId, commit: false, "-m 2"));

        accessor.Parents.SelectedIndex = -1;
        accessor.BuildCherryPickCommand().Should().BeNull();
    }

    [AvaloniaTest]
    public void FormCherryPick_should_copy_options_between_sequential_dialogs()
    {
        FormCherryPick source = new();
        FormCherryPick target = new();
        source.GetTestAccessor().AutoCommit.IsChecked = true;
        source.GetTestAccessor().AddReference.IsChecked = true;

        target.CopyOptions(source);

        target.GetTestAccessor().AutoCommit.IsChecked.Should().BeTrue();
        target.GetTestAccessor().AddReference.IsChecked.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Revision_grid_should_return_multi_selection_in_cherry_pick_order()
    {
        RevisionGridControl control = new();
        ListBox revisions = control.FindControl<ListBox>("_gridView")!;
        GitRevision newest = new(ObjectId.Parse("1111111111111111111111111111111111111111"));
        GitRevision middle = new(ObjectId.Parse("2222222222222222222222222222222222222222"));
        GitRevision oldest = new(ObjectId.Parse("3333333333333333333333333333333333333333"));
        revisions.ItemsSource = new[] { newest, middle, oldest };
        revisions.SelectedItems!.Add(newest);
        revisions.SelectedItems.Add(oldest);

        revisions.SelectionMode.Should().Be(SelectionMode.Multiple);
        control.GetSelectedRevisions(SortDirection.Ascending).Should().Equal(newest, oldest);
        control.GetSelectedRevisions(SortDirection.Descending).Should().Equal(oldest, newest);
    }

    [AvaloniaTest]
    public void Revision_grid_should_reuse_the_existing_cherry_pick_translation_key()
    {
        RevisionGridControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(RevisionGridControl),
            "cherryPickCommitToolStripMenuItem",
            "Text",
            "Cherr&y pick this commit...");
    }

    [AvaloniaTest]
    public void FormCherryPick_should_create_a_real_commit_from_the_selected_revision()
    {
        (GitModule module, GitRevision sourceRevision) = CreateRepositoryWithCherryPickSource();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormCherryPick form = new(commands, sourceRevision);
        BranchWorkflowTestSupport.CherryPickAccessor accessor = form.GetTestAccessor();
        accessor.Load();
        accessor.AutoCommit.IsChecked = true;
        ArgumentString command = accessor.BuildCherryPickCommand()!.Value;

        module.GitExecutable.RunCommand(command).Should().BeTrue(command.ToString());

        File.ReadAllText(Path.Combine(_workingDirectory, "picked.txt")).Should().Be("picked");
        module.GetSelectedBranch().Should().Be("main");
        module.GitExecutable.GetOutput(new GitArgumentBuilder("log") { "-1", "--format=%s" }).Trim()
            .Should().Be("pick source");
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Cherry_pick_and_revert_should_distinguish_a_rejected_command_from_a_conflict(bool revert, bool createConflict)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        (GitModule module, GitRevision revision) = CreateRepositoryWithCherryPickSource();
        if (revert)
        {
            module.GitExecutable.RunCommand("merge --ff-only pick-source").Should().BeTrue();
        }

        module = new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        File.Exists(Path.Combine(module.WorkingDirGitDir, "index")).Should().BeTrue();
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        if (createConflict)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, "picked.txt"), "conflicting version");
            module.GitExecutable.RunCommand("add -- picked.txt").Should().BeTrue();
            module.GitExecutable.RunCommand("commit --quiet -m conflict").Should().BeTrue();
        }

        ObjectId originalHead = module.GetCurrentCheckout();
        string lockPath = Path.Combine(module.WorkingDirGitDir, "index.lock");
        string messagePath = Path.Combine(module.WorkingDirGitDir, "MERGE_MSG");
        const string draft = "Existing commit message";
        if (!createConflict)
        {
            File.WriteAllText(messagePath, draft);
            File.WriteAllText(lockPath, string.Empty);
        }

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, module);
        using GitModuleForm form = revert ? new FormRevertCommit(commands, revision) : new FormCherryPick(commands, revision);
        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes);

        Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> previousPresenter = MessageBoxTestSupport.TaskDialogPresenter;
        int conflictPrompts = 0;
        try
        {
            AppSettings.DontConfirmResolveConflicts.Value = false;
            MessageBoxTestSupport.TaskDialogPresenter = (owner, _) =>
            {
                owner.Should().BeSameAs(form);
                conflictPrompts++;
                return TaskDialogButton.No;
            };

            form.Show();
            CheckBox autoCommit = form.FindControl<CheckBox>(revert ? "AutoCommit" : "cbxAutoCommit")!;
            Button apply = form.FindControl<Button>(revert ? "Revert" : "btnPick")!;
            autoCommit.IsChecked = true;

            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            FormProcess rejected = processes.Should().ContainSingle().Which;
            rejected.ErrorOccurred().Should().BeTrue();
            if (createConflict)
            {
                conflictPrompts.Should().Be(1);
                module.InTheMiddleOfConflictedMerge().Should().BeTrue();
                module.GetCurrentCheckout().Should().Be(originalHead);
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                form.IsVisible.Should().BeFalse();
                return;
            }

            conflictPrompts.Should().Be(0);
            rejected.GetOutputString().Should().Contain("index.lock");
            module.GetCurrentCheckout().Should().Be(originalHead);
            File.ReadAllText(messagePath).Should().Be(draft);
            form.IsVisible.Should().BeTrue();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
            autoCommit.IsChecked.Should().BeTrue();

            File.Delete(lockPath);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            processes.Should().HaveCount(2);
            processes[1].ErrorOccurred().Should().BeFalse();
            module.GetCurrentCheckout().Should().NotBe(originalHead);
            File.Exists(Path.Combine(_workingDirectory, "picked.txt")).Should().Be(!revert);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            MessageBoxTestSupport.TaskDialogPresenter = previousPresenter;
            File.Delete(lockPath);
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void Cherry_pick_and_revert_should_block_apply_while_its_process_is_open(bool revert)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        (GitModule module, GitRevision revision) = CreateRepositoryWithCherryPickSource();
        if (revert)
        {
            module.GitExecutable.RunCommand("merge --ff-only pick-source").Should().BeTrue();
        }

        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, module);
        using GitModuleForm form = revert ? new FormRevertCommit(commands, revision) : new FormCherryPick(commands, revision);
        form.Show();
        form.FindControl<CheckBox>(revert ? "AutoCommit" : "cbxAutoCommit")!.IsChecked = true;
        Button apply = form.FindControl<Button>(revert ? "Revert" : "btnPick")!;
        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes);
        bool attemptedApply = false;
        using IDisposable reentry = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess && !attemptedApply)
            {
                attemptedApply = true;
                form.ClickControl(apply);
            }
        });

        Dispatcher.UIThread.RunJobs();
        form.ClickControl(apply);

        attemptedApply.Should().BeTrue();
        processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
        File.Exists(Path.Combine(_workingDirectory, "picked.txt")).Should().Be(!revert);
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Cherry_pick_and_revert_should_preserve_closure_during_conflict_recovery(bool revert, bool closeBeforePrompt)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmResolveConflicts.Value = false;
        (GitModule module, GitRevision revision) = CreateRepositoryWithCherryPickSource();
        if (revert)
        {
            module.GitExecutable.RunCommand("merge --ff-only pick-source").Should().BeTrue();
        }

        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        File.WriteAllText(Path.Combine(_workingDirectory, "picked.txt"), "conflicting version");
        module.GitExecutable.RunCommand("add -- picked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m conflict").Should().BeTrue();

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, module);
        using GitModuleForm form = revert ? new FormRevertCommit(commands, revision) : new FormCherryPick(commands, revision);
        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes, closeBeforePrompt ? _ => form.Close() : null);
        Func<WinFormsShims.IWin32Window?, TaskDialogPage, TaskDialogButton> originalPresenter = MessageBoxTestSupport.TaskDialogPresenter;
        using UpstreamTaskDialogObserver prompts = new(dialog =>
        {
            dialog.Owner.Should().BeSameAs(form);
            form.Close();
            dialog.IsVisible.Should().BeFalse();
        });
        try
        {
            MessageBoxTestSupport.TaskDialogPresenter = TaskDialog.ShowDialog;

            form.Show();
            form.FindControl<CheckBox>(revert ? "AutoCommit" : "cbxAutoCommit")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(form.FindControl<Button>(revert ? "Revert" : "btnPick")!);

            prompts.Count.Should().Be(closeBeforePrompt ? 0 : 1);
            prompts.Failure.Should().BeNull();
            processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeTrue();
            module.InTheMiddleOfConflictedMerge().Should().BeTrue();
            form.IsVisible.Should().BeFalse();
            form.DialogResult.Should().NotBe(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            MessageBoxTestSupport.TaskDialogPresenter = originalPresenter;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormCherryPick_should_finish_a_paused_empty_pick_with_no_unmerged_paths(bool useReftable)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule module = new(executors, _workingDirectory);
        string refFormat = useReftable ? " --ref-format=reftable" : string.Empty;
        ExecutionResult init = module.GitExecutable.Execute($"init --quiet -b main{refFormat}", throwOnErrorExit: false);
        if (useReftable && !init.ExitedSuccessfully && init.StandardError.Contains("unknown option", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Ignore("The installed Git cannot create a reftable repository.");
        }

        init.ExitedSuccessfully.Should().BeTrue(init.StandardError);
        module = new GitModule(executors, _workingDirectory);
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        module.GitExecutable.RunCommand("commit --allow-empty -m base").Should().BeTrue();
        File.WriteAllText(Path.Combine(_workingDirectory, "applied.txt"), "already applied");
        module.GitExecutable.RunCommand("add -- applied.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m applied").Should().BeTrue();
        ObjectId originalHead = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("branch CHERRY_PICK_HEAD").Should().BeTrue();
        GitRevision revision = module.GetRevision(originalHead, shortFormat: true, loadRefs: false);

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormCherryPick form = new(new GitUICommands(services, module), revision);
        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes);

        form.Show();
        form.FindControl<CheckBox>("cbxAutoCommit")!.IsChecked = true;
        form.FindControl<Button>("btnPick")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeTrue();
        module.InTheMiddleOfConflictedMerge().Should().BeFalse();
        module.GetCurrentCheckout().Should().Be(originalHead);
        module.GitExecutable.GetOutput("-c core.warnAmbiguousRefs=false rev-parse --symbolic-full-name --verify CHERRY_PICK_HEAD")
            .Trim().Should().Be("CHERRY_PICK_HEAD");
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormCherryPick_should_use_the_existing_translation_keys_once()
    {
        FormCherryPick form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "$this", "Text", "Cherry pick commit");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "_noneParentSelectedText", "Text", "None parent is selected!");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "btnAbort", "Text", "A&bort");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "btnPick", "Text", "&Cherry pick");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "cbxAddReference", "Text", "A&dd commit reference to commit message");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "cbxAutoCommit", "Text", "&Automatically create a commit");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "columnHeader1", "Text", "No.");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "columnHeader2", "Text", "Message");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "columnHeader3", "Text", "Author");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "columnHeader4", "Text", "Date");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "lblAnotherRev", "Text", "C&hoose another revision:");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "lblBranchInfo", "Text", "Cherry pick this commit:");
        translation.Received(1).AddTranslationItem(nameof(FormCherryPick), "lblParents", "Text", "This commit is a merge, select &parent:");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    private FormCherryPick CreateForm(
        GitRevision revision,
        bool isMerge,
        IReadOnlyList<GitRevision>? parents = null)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.IsMerge(revision.ObjectId).Returns(isMerge);
        module.GetParentRevisions(revision.ObjectId).Returns(parents ?? []);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        return new FormCherryPick(commands, revision);
    }

    private static IDisposable CaptureProcessDialogs(List<FormProcess> processes, Action<FormProcess>? dismiss = null)
        => Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processes.Add(process);
                Action close = dismiss is null ? process.Close : () => dismiss(process);
                Button ok = process.FindControl<Button>("Ok")!;
                ok.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                    {
                        Dispatcher.UIThread.Post(close);
                    }
                };
                if (ok.IsEnabled && process.ErrorOccurred())
                {
                    Dispatcher.UIThread.Post(close);
                }
            }
        });

    private (GitModule Module, GitRevision SourceRevision) CreateRepositoryWithCherryPickSource()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "base.txt"), "base");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "base.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "pick-source" }).Should().BeTrue();
        File.WriteAllText(Path.Combine(_workingDirectory, "picked.txt"), "picked");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "picked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "pick source".Quote() }).Should().BeTrue();
        GitRevision sourceRevision = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "main" }).Should().BeTrue();
        return (module, sourceRevision);
    }
}
