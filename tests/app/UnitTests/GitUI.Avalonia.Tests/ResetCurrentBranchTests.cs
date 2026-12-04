using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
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
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ResetCurrentBranchTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private StubMessageBoxHost _messageBoxes = null!;

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(new GitDirectoryResolver(fileSystem));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _messageBoxes = new StubMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.ResetCurrentBranchTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_should_construct_with_the_original_controls_and_palette()
    {
        FormResetCurrentBranch form = new();
        FormResetCurrentBranchTestSupport.Accessor accessor = form.GetTestAccessor();

        accessor.SelectedResetType.Should().Be(FormResetCurrentBranch.ResetType.Soft);
        accessor.BuildResetCommand().Should().BeNull();
        accessor.Ok.Should().NotBeNull();
        accessor.Cancel.Should().NotBeNull();
        accessor.Help.Should().NotBeNull();
        GetColor(accessor.Soft.Background).Should().NotBe(GetColor(accessor.Mixed.Background));
        GetColor(accessor.Mixed.Background).Should().NotBe(GetColor(accessor.Hard.Background));
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_should_build_every_reset_mode_and_help_target()
    {
        GitRevision revision = new(ObjectId.Parse("0123456789abcdef0123456789abcdef01234567"));
        IGitModule module = Substitute.For<IGitModule>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, revision);
        FormResetCurrentBranchTestSupport.Accessor accessor = form.GetTestAccessor();
        (FormResetCurrentBranch.ResetType Type, ResetMode Mode, string HelpSection)[] cases =
        [
            (FormResetCurrentBranch.ResetType.Soft, ResetMode.Soft, "--soft"),
            (FormResetCurrentBranch.ResetType.Mixed, ResetMode.Mixed, "--mixed"),
            (FormResetCurrentBranch.ResetType.Keep, ResetMode.Keep, "--keep"),
            (FormResetCurrentBranch.ResetType.Merge, ResetMode.Merge, "--merge"),
            (FormResetCurrentBranch.ResetType.Hard, ResetMode.Hard, "--hard"),
        ];

        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        try
        {
            foreach ((FormResetCurrentBranch.ResetType type, ResetMode mode, string helpSection) in cases)
            {
                accessor.SelectResetType(type);

                accessor.SelectedResetType.Should().Be(type);
                accessor.BuildResetCommand().Should().Be(Commands.Reset(mode, revision.Guid, quiet: false));
                accessor.Help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                shell.Received(1).TryLaunch(
                    $"https://git-scm.com/docs/git-reset#Documentation/git-reset.txt-{helpSection}",
                    WinFormsShims.OsShellLaunchKind.OpenUri);
            }
        }
        finally
        {
            shellField.SetValue(null, previousShell);
        }
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_should_load_the_selected_branch_and_revision_summary()
    {
        GitRevision revision = new(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSelectedBranch().Returns("feature/reset-dialog");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, revision);
        FormResetCurrentBranchTestSupport.Accessor accessor = form.GetTestAccessor();

        form.Show();
        try
        {
            accessor.BranchInfo.Should().Be("Reset branch 'feature/reset-dialog' to revision:");
            accessor.SummaryRevision.Should().BeSameAs(revision);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_cancel_should_return_cancel()
    {
        FormResetCurrentBranch form = new();

        form.GetTestAccessor().Cancel.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_should_hard_reset_a_real_repository()
    {
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, target, FormResetCurrentBranch.ResetType.Hard);
        ArgumentString command = form.GetTestAccessor().BuildResetCommand()!.Value;

        module.GitExecutable.RunCommand(command).Should().BeTrue(command.ToString());

        module.GetCurrentCheckout().Should().Be(target.ObjectId);
        File.ReadAllText(Path.Combine(_workingDirectory, "content.txt")).Should().Be("before");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormResetCurrentBranch_should_only_report_success_and_update_submodules_after_a_successful_reset(bool hasLocalChanges)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UpdateSubmodulesOnCheckout.Value = true;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget(hasLocalChanges);
        ObjectId originalCheckout = module.GetCurrentCheckout();
        string filePath = Path.Combine(module.WorkingDir, "content.txt");

        File.WriteAllText(Path.Combine(module.WorkingDir, ".gitmodules"), "[submodule \"test\"]\n\tpath = test\n\turl = ../test\n");
        module.HasSubmodules().Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, target, FormResetCurrentBranch.ResetType.Keep);
        FormProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (ReferenceEquals(window, form))
            {
                Dispatcher.UIThread.Post(() => form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }
            else if (window is FormProcess openedProcess)
            {
                process = openedProcess;
            }
        });

        using IDisposable closeResult = CloseResetResultWhenReady(() => process);

        WinFormsShims.DialogResult result = form.ShowDialog(owner: null);

        process.Should().NotBeNull();
        process!.GetOkButton().IsEnabled.Should().BeTrue("Git completed before dismissal");
        process.ErrorOccurred().Should().Be(hasLocalChanges, "the Git output was {0}", process.GetOutputString());
        if (hasLocalChanges)
        {
            process.GetOutputString().Should().Contain("content.txt");
        }

        module.GetCurrentCheckout().Should().Be(hasLocalChanges ? originalCheckout : target.ObjectId);
        File.ReadAllText(filePath).Should().Be(hasLocalChanges ? "dirty" : "before");
        commands.RepoChangedNotifier.Received(1).Notify();
        using AwesomeAssertions.Execution.AssertionScope assertions = new();
        result.Should().Be(hasLocalChanges ? WinFormsShims.DialogResult.Cancel : WinFormsShims.DialogResult.OK);
        commands.Received(hasLocalChanges ? 0 : 1).StartUpdateSubmodulesDialog(form);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormResetCurrentBranch_should_require_acceptance_of_the_branch_it_will_reset(bool switchDuringConfirmation)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UpdateSubmodulesOnCheckout.Value = false;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget();
        ObjectId originalCheckout = module.GetCurrentCheckout();
        const string otherBranch = "other";
        module.GitExecutable.RunCommand($"branch {otherBranch}").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, target, FormResetCurrentBranch.ResetType.Hard);
        FormProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess openedProcess)
            {
                process = openedProcess;
            }
        });
        using IDisposable closeResult = CloseResetResultWhenReady(() => process);

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            FormResetCurrentBranchTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.BranchInfo.Should().Contain("'main'");
            if (!switchDuringConfirmation)
            {
                SwitchBranch();
            }

            _messageBoxes.Respond = () =>
            {
                if (switchDuringConfirmation)
                {
                    SwitchBranch();
                }

                return WinFormsShims.DialogResult.Yes;
            };
            accessor.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.RevParse("refs/heads/main").Should().Be(originalCheckout);
            module.RevParse($"refs/heads/{otherBranch}").Should().Be(originalCheckout);
            File.ReadAllText(Path.Combine(module.WorkingDir, "content.txt")).Should().Be("dirty");
            process.Should().BeNull();
            form.IsVisible.Should().BeTrue();
            accessor.BranchInfo.Should().Contain($"'{otherBranch}'");
            _messageBoxes.Messages.Should().HaveCount(switchDuringConfirmation ? 1 : 0);

            _messageBoxes.Respond = () => WinFormsShims.DialogResult.Yes;
            accessor.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            process.Should().NotBeNull();
            process!.ErrorOccurred().Should().BeFalse();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            module.RevParse("refs/heads/main").Should().Be(originalCheckout);
            module.RevParse($"refs/heads/{otherBranch}").Should().Be(target.ObjectId);
            File.ReadAllText(Path.Combine(module.WorkingDir, "content.txt")).Should().Be("before");
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }

        void SwitchBranch()
            => module.GitExecutable.RunCommand($"checkout --quiet {otherBranch}").Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormResetCurrentBranch_should_own_one_hard_reset_while_the_warning_is_open(bool close)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UpdateSubmodulesOnCheckout.Value = false;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget();
        ObjectId original = module.GetCurrentCheckout();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, target, FormResetCurrentBranch.ResetType.Hard);
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processes.Add(process);
            }
        });
        using IDisposable closeResult = CloseResetResultWhenReady(() => processes.LastOrDefault());
        form.Show();
        FormResetCurrentBranchTestSupport.Accessor controls = form.GetTestAccessor();
        int prompts = 0;
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            prompts++;
            if (!close)
            {
                form.ClickControl(controls.Ok);
            }

            dialog.AnswerMessageBox(accept: true);
            if (close)
            {
                form.Close();
            }
        });
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(controls.Ok);
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
        }

        prompts.Should().Be(1);
        processes.Should().HaveCount(close ? 0 : 1);
        module.GetCurrentCheckout().Should().Be(close ? original : target.ObjectId);
        File.ReadAllText(Path.Combine(module.WorkingDir, "content.txt")).Should().Be(close ? "dirty" : "before");
        commands.RepoChangedNotifier.Received(close ? 0 : 1).Notify();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormResetAnotherBranch_should_use_the_approved_checkout_after_the_process_opens(bool checkout)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CheckoutOtherBranchAfterReset.Value = checkout;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget();
        ObjectId original = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("branch approved").Should().BeTrue();
        module.GitExecutable.RunCommand("branch other").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, target);
        form.Show();
        ResetAnotherBranchTestSupport.Accessor controls = form.GetTestAccessor();
        controls.Branches.Text = "approved";
        controls.ForceReset.IsChecked = true;
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormProcess process)
            {
                return;
            }

            processes.Add(process);
            if (processes.Count == 1)
            {
                form.ClickControl(form.FindControl<CheckBox>("cbxCheckoutBranch")!);
                form.ClickControl(controls.Ok);
            }
        });
        using IDisposable closeResult = CloseResetResultWhenReady(() => processes.LastOrDefault());

        Dispatcher.UIThread.RunJobs();
        form.ClickControl(controls.Ok);

        processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
        form.FindControl<CheckBox>("cbxCheckoutBranch")!.IsChecked.Should().Be(checkout);
        commands.Received(checkout ? 1 : 0).StartCheckoutBranch(form, "approved");
        commands.DidNotReceive().StartCheckoutBranch(form, "other");
        module.RevParse("refs/heads/approved").Should().Be(target.ObjectId);
        module.RevParse("refs/heads/other").Should().Be(original);
        module.GetCurrentCheckout().Should().Be(original);
    }

    [AvaloniaTest]
    public async Task FormResetAnotherBranch_should_cancel_an_inflight_validation_when_closed()
    {
        GitRevision revision = new(ObjectId.Random());
        IGitRef branch = Substitute.For<IGitRef>();
        branch.IsHead.Returns(true);
        branch.Name.Returns("feature");
        branch.LocalName.Returns("feature");
        branch.CompleteName.Returns("refs/heads/feature");
        branch.ObjectId.Returns(ObjectId.Random());

        IProcess process = Substitute.For<IProcess>();
        process.StandardOutput.Returns(StreamReader.Null);
        process.StandardError.Returns(string.Empty);
        using ManualResetEventSlim executing = new();
        using CancellationTokenSource releaseProcess = new();
        CancellationToken activeValidation = default;
        process.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(async call =>
        {
            activeValidation = call.Arg<CancellationToken>();
            executing.Set();
            using CancellationTokenSource completion = CancellationTokenSource.CreateLinkedTokenSource(
                activeValidation, releaseProcess.Token);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, completion.Token);
            }
            catch (OperationCanceledException) when (releaseProcess.IsCancellationRequested)
            {
            }

            return 0;
        });

        IExecutable executable = Substitute.For<IExecutable>();
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<bool>(), Arg.Any<System.Text.Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(process);
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(executable);
        module.GetSelectedBranch().Returns("main");
        module.GetRefs(RefsFilter.Heads).Returns([branch]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, revision);
        try
        {
            form.Show();
            ResetAnotherBranchTestSupport.Accessor controls = form.GetTestAccessor();
            controls.Branches.Text = "feature";
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            while (!executing.IsSet)
            {
                await Task.Delay(20, deadline.Token);
            }

            controls.Ok.IsEnabled.Should().BeFalse();
            form.Close();

            activeValidation.IsCancellationRequested.Should().BeTrue();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);
            controls.Ok.IsEnabled.Should().BeFalse();
        }
        finally
        {
            await releaseProcess.CancelAsync();
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormResetAnotherBranch_should_keep_a_branch_that_moved_after_loading(bool refMoved)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CheckoutOtherBranchAfterReset.Value = true;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget();
        const string branch = "kept";
        const string branchRef = "refs/heads/" + branch;
        ObjectId originalCheckout = module.GetCurrentCheckout();
        string tree = module.GitExecutable.GetOutput("rev-parse HEAD^{tree}").Trim();
        ObjectId newerCommit = ObjectId.Parse(module.GitExecutable.GetOutput($"commit-tree {tree} -p {originalCheckout} -m new-tip").Trim());
        module.GitExecutable.RunCommand($"branch {branch}").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, target);
        FormProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess openedProcess)
            {
                process = openedProcess;
            }
        });
        using IDisposable closeResult = CloseResetResultWhenReady(() => process);

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ResetAnotherBranchTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.Branches.Text = branch;
            accessor.ForceReset.IsChecked = true;
            accessor.Ok.IsEnabled.Should().BeTrue();
            if (refMoved)
            {
                module.GitExecutable.RunCommand($"update-ref {branchRef} {newerCommit} {originalCheckout}").Should().BeTrue();
            }

            accessor.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            process.Should().NotBeNull();
            process!.GetOkButton().IsEnabled.Should().BeTrue("Git completed before dismissal");
            module.GetCurrentCheckout().Should().Be(originalCheckout);
            module.RevParse(branchRef).Should().Be(refMoved ? newerCommit : target.ObjectId);
            process.ErrorOccurred().Should().Be(refMoved);
            commands.Received(refMoved ? 0 : 1).StartCheckoutBranch(form, branch);
            commands.RepoChangedNotifier.Received(refMoved ? 0 : 1).Notify();
            form.DialogResult.Should().Be(refMoved ? WinFormsShims.DialogResult.None : WinFormsShims.DialogResult.OK);
            if (refMoved)
            {
                form.IsVisible.Should().BeTrue();
                form.FindControl<Button>("Cancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
            }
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
    [NonParallelizable]
    public void FormResetAnotherBranch_should_preserve_a_branch_checked_out_after_loading()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CheckoutOtherBranchAfterReset.Value = true;
        (GitModule module, GitRevision target) = CreateRepositoryWithResetTarget(hasLocalChanges: false);
        const string branch = "checked-out";
        const string branchRef = "refs/heads/" + branch;
        ObjectId originalCheckout = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand($"branch {branch}").Should().BeTrue();
        string linked = Path.Combine(_workingDirectory, "linked checkout");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, target);
        FormProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess openedProcess)
            {
                process = openedProcess;
            }
        });
        using IDisposable closeResult = CloseResetResultWhenReady(() => process);

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ResetAnotherBranchTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.Branches.Text = branch;
            accessor.ForceReset.IsChecked = true;
            accessor.Ok.IsEnabled.Should().BeTrue();

            module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", linked.Quote(), branch }).Should().BeTrue();
            accessor.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.RevParse(branchRef).Should().Be(originalCheckout);
            module.GitExecutable.GetOutput($"-C {linked.Quote()} status --porcelain").Should().BeNullOrWhiteSpace();
            process.Should().BeNull();
            _messageBoxes.Messages.Should().ContainSingle().Which.Should().Contain(branch).And.Contain("linked checkout");
            commands.DidNotReceive().StartCheckoutBranch(form, branch);
            commands.RepoChangedNotifier.DidNotReceive().Notify();
            form.IsVisible.Should().BeTrue();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);

            module.GitExecutable.RunCommand($"-C {linked.Quote()} switch --quiet --detach").Should().BeTrue();
            accessor.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            process.Should().NotBeNull();
            process!.ErrorOccurred().Should().BeFalse();
            module.RevParse(branchRef).Should().Be(target.ObjectId);
            module.GitExecutable.GetOutput($"-C {linked.Quote()} rev-parse HEAD").Trim().Should().Be(originalCheckout.ToString());
            module.GitExecutable.GetOutput($"-C {linked.Quote()} status --porcelain").Should().BeNullOrWhiteSpace();
            commands.Received(1).StartCheckoutBranch(form, branch);
            commands.RepoChangedNotifier.Received(1).Notify();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            process?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Reset_command_should_preserve_an_unselected_staged_path_matching_the_selected_name()
    {
        (GitModule module, _) = CreateRepositoryWithResetTarget(hasLocalChanges: false);
        const string selected = "file[1].txt";
        const string other = "file1.txt";
        string selectedPath = Path.Combine(_workingDirectory, selected);
        string otherPath = Path.Combine(_workingDirectory, other);
        File.WriteAllText(selectedPath, "selected baseline");
        File.WriteAllText(otherPath, "other baseline");
        module.GitExecutable.RunCommand("--literal-pathspecs add -- file[1].txt file1.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tracked-paths").Should().BeTrue();
        File.WriteAllText(selectedPath, "selected staged work");
        File.WriteAllText(otherPath, "other staged work");
        module.GitExecutable.RunCommand("--literal-pathspecs add -- file[1].txt file1.txt").Should().BeTrue();
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormResetChanges reset)
            {
                Dispatcher.UIThread.Post(() => reset.FindControl<Button>("btnReset")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }
        });

        GitUICommands commands = new(_serviceContainer, module);

        commands.RunCommand(["gitextensions", "reset", selectedPath]).Should().BeTrue();

        File.ReadAllText(selectedPath).Should().Be("selected baseline");
        File.ReadAllText(otherPath).Should().Be("other staged work");
        module.GitExecutable.GetOutput("diff --cached --name-only -z")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(other);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("reset", false)]
    [TestCase("revert", true)]
    public void Reset_command_should_keep_changes_in_a_neighbor_with_the_same_directory_prefix(string command, bool deleteUntracked)
    {
        (GitModule module, _) = CreateRepositoryWithResetTarget(hasLocalChanges: false);
        string chosenFolder = Path.Combine(_workingDirectory, "app");
        string nestedFolder = Path.Combine(chosenFolder, "nested");
        string neighborFolder = Path.Combine(_workingDirectory, "app2");
        Directory.CreateDirectory(nestedFolder);
        Directory.CreateDirectory(neighborFolder);
        string chosenFile = Path.Combine(chosenFolder, "tracked.txt");
        string nestedFile = Path.Combine(nestedFolder, "tracked.txt");
        string neighborFile = Path.Combine(neighborFolder, "tracked.txt");
        foreach (string file in new[] { chosenFile, nestedFile, neighborFile })
        {
            File.WriteAllText(file, "before");
        }

        module.GitExecutable.RunCommand("add -- app app2").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m scoped-reset").Should().BeTrue();
        foreach (string file in new[] { chosenFile, nestedFile, neighborFile })
        {
            File.WriteAllText(file, "changed");
        }

        string chosenDraft = Path.Combine(chosenFolder, "draft.txt");
        string neighborDraft = Path.Combine(neighborFolder, "draft.txt");
        File.WriteAllText(chosenDraft, "selected draft");
        File.WriteAllText(neighborDraft, "unselected draft");
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormResetChanges reset)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    reset.FindControl<CheckBox>("cbDeleteNewFilesAndDirectories")!.IsChecked = deleteUntracked;
                    reset.FindControl<Button>("btnReset")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
        });

        GitUICommands commands = new(_serviceContainer, module);
        string target = deleteUntracked ? chosenFolder + Path.DirectorySeparatorChar : chosenFolder;

        commands.RunCommand(["gitextensions", command, target]).Should().BeTrue();

        File.ReadAllText(chosenFile).Should().Be("before");
        File.ReadAllText(nestedFile).Should().Be("before");
        File.ReadAllText(neighborFile).Should().Be("changed");
        File.Exists(chosenDraft).Should().Be(!deleteUntracked);
        File.ReadAllText(neighborDraft).Should().Be("unselected draft");
    }

    [AvaloniaTest]
    public void GitUICommands_should_report_an_unresolved_reset_target()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.RevParse("missing").Returns(default(ObjectId));
        GitUICommands commands = new(_serviceContainer, module);

        bool result = commands.StartResetCurrentBranchDialog(owner: null, "missing");

        result.Should().BeFalse();
        _messageBoxes.Messages.Should().ContainSingle().Which.Should().Be("Branch \"missing\" could not be resolved.");
    }

    [AvaloniaTest]
    public void Revision_grid_should_reuse_the_existing_reset_current_branch_translation_key()
    {
        RevisionGridControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(RevisionGridControl),
            "resetCurrentBranchToHereToolStripMenuItem",
            "Text",
            "Reset c&urrent branch to here...");
    }

    [AvaloniaTest]
    public void FormResetCurrentBranch_should_use_the_existing_translation_keys_once()
    {
        FormResetCurrentBranch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "$this", "Text", "Reset current branch");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "Cancel", "Text", "Cancel");
        translation.Received(1).AddTranslationItem(
            nameof(FormResetCurrentBranch),
            "Hard",
            "Text",
            "&Hard: reset working directory and index\n(discard ALL local changes, even uncommitted changes)");
        translation.Received(1).AddTranslationItem(
            nameof(FormResetCurrentBranch),
            "Keep",
            "Text",
            "&Keep: update working directory to the commit \n(abort if there are local changes), reset index");
        translation.Received(1).AddTranslationItem(
            nameof(FormResetCurrentBranch),
            "Merge",
            "Text",
            "&Merge: update working directory to the commit and keep local changes \n(abort if there are conflicts), reset index");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "Mixed", "Text", "Mi&xed: leave working directory untouched, reset index");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "Ok", "Text", "OK");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "Soft", "Text", "&Soft: leave working directory and index untouched");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "_branchInfo", "Text", "Reset branch '{0}' to revision:");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "_resetCaption", "Text", "Reset branch");
        translation.Received(1).AddTranslationItem(nameof(FormResetCurrentBranch), "_resetHardWarning", "Text", "You are about to discard ALL local changes, are you sure?");

        AccessorText(form.GetTestAccessor().Keep).Should().StartWith("Keep:").And.Contain("\n(abort if there are local changes)");
        AccessorText(form.GetTestAccessor().Merge).Should().StartWith("Merge:").And.Contain("\n(abort if there are conflicts)");
        AccessorText(form.GetTestAccessor().Hard).Should().StartWith("Hard:").And.Contain("\n(discard ALL local changes");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);

        return;

        static string AccessorText(RadioButton radioButton)
            => (radioButton.Content.Should().BeOfType<AccessText>().Which.Text ?? string.Empty)
                .Replace("_", string.Empty, StringComparison.Ordinal);
    }

    private (GitModule Module, GitRevision Target) CreateRepositoryWithResetTarget(bool hasLocalChanges = true)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        string filePath = Path.Combine(_workingDirectory, "content.txt");
        File.WriteAllText(filePath, "before");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "content.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        ObjectId targetId = module.GetCurrentCheckout();
        File.WriteAllText(filePath, "after");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "change" }).Should().BeTrue();
        if (hasLocalChanges)
        {
            File.WriteAllText(filePath, "dirty");
        }

        return (module, module.GetRevision(targetId, shortFormat: true, loadRefs: false));
    }

    private static IDisposable CloseResetResultWhenReady(Func<FormProcess?> currentProcess)
    {
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        return DispatcherTimer.Run(() =>
        {
            if (currentProcess() is { IsVisible: true } process)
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
    }

    private static Color GetColor(IBrush? brush)
        => brush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public Func<WinFormsShims.DialogResult>? Respond { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return Respond?.Invoke() ?? WinFormsShims.DialogResult.OK;
        }
    }
}
