using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

/// <summary>
///  Tests for the ported process dialogs: construction, and an end-to-end run of a real
///  git command through <see cref="FormProcess"/> with the plain text console emulation.
/// </summary>
[TestFixture]
public sealed class ProcessDialogTests
{
    private ServiceContainer _serviceContainer = null!;

    [SetUp]
    public void SetUp()
    {
        // ThreadHelper is static, while Avalonia's test context can change between cases.
        // Capture the current headless UI thread for every process-dialog test.
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        // Like GitExtensions.Avalonia's ServiceContainerRegistry, reduced to what the
        // process dialogs consume.
        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitCommands.Git.GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<GitCommands.Git.IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<GitCommands.UserRepositoryHistory.IRepositoryDescriptionProvider>(new GitCommands.UserRepositoryHistory.RepositoryDescriptionProvider(gitDirectoryResolver));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
    }

    private GitUICommands CreateCommands(string workingDir)
        => new(_serviceContainer, new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), workingDir));

    [AvaloniaTest]
    public void PasswordInput_should_construct()
    {
        PasswordInput control = new();
        control.Password.Should().NotBeNull();
    }

    [AvaloniaTest]
    [TestCase("added", DragDropEffects.Copy, "seedadded")]
    [TestCase(null, DragDropEffects.None, "seed")]
    public void PasswordInput_should_only_insert_dropped_text_at_the_pointer(string? text, DragDropEffects effect, string expected)
    {
        PasswordInput input = new();
        TextBox password = input.Password;
        password.Text = "seed";
        Window window = new() { Content = input, Width = 350, Height = 95 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            password.CaretIndex = 0;
            using DataTransfer data = new();
            if (text is not null)
            {
                data.Add(DataTransferItem.CreateText(text));
            }
            else
            {
                Avalonia.Platform.Storage.IStorageFile file = Substitute.For<Avalonia.Platform.Storage.IStorageFile>();
                data.Add(DataTransferItem.CreateFile(file));
            }

            Avalonia.Point point = new(password.Bounds.Width - 2, password.Bounds.Height / 2);
            DragEventArgs enter = new(DragDrop.DragEnterEvent, data, password, point, KeyModifiers.None)
            {
                DragEffects = DragDropEffects.Move,
            };
            password.RaiseEvent(enter);
            enter.DragEffects.Should().Be(effect);

            DragEventArgs over = new(DragDrop.DragOverEvent, data, password, point, KeyModifiers.None);
            password.RaiseEvent(over);
            over.DragEffects.Should().Be(effect);

            password.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, password, point, KeyModifiers.None));
            password.Text.Should().Be(expected);
            DragDrop.GetAllowDrop(password).Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FormStatus_should_construct()
    {
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), GitUI.ConsoleEmulation.PlainText.PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: false);
        form.ErrorOccurred().Should().BeFalse();
        form.GetKeepDialogOpen().IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormStatus_should_show_waiting_success_and_error_window_icons()
    {
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), GitUI.ConsoleEmulation.PlainText.PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: false);
        WindowIcon waiting = form.Icon ?? throw new InvalidOperationException("FormStatus has no waiting icon.");

        InvokeFormStatusMethod(form, "Done", false);
        WindowIcon error = form.Icon ?? throw new InvalidOperationException("FormStatus has no error icon.");
        error.Should().NotBeSameAs(waiting);

        InvokeFormStatusMethod(form, "Reset");
        form.Icon.Should().BeSameAs(waiting);

        InvokeFormStatusMethod(form, "Done", true);
        WindowIcon success = form.Icon ?? throw new InvalidOperationException("FormStatus has no success icon.");
        success.Should().NotBeSameAs(waiting).And.NotBeSameAs(error);
    }

    [AvaloniaTest]
    public void FormStatus_should_construct_with_the_designer_constructor()
    {
        // The XAML loader needs this constructor. It builds the dialog exactly like the
        // run-time one does — console included — so the designer shows the real thing.
        using FormStatus form = new();

        form.GetOutputPanel().Children.Should().NotBeEmpty("the console control belongs to the dialog");
        form.GetKeepDialogOpen().IsVisible.Should().BeFalse();

        // Only the commands are absent, and asking for them says so.
        form.Invoking(f => _ = f.UICommands).Should().Throw<InvalidOperationException>()
            .WithMessage("*constructed incorrectly*");
    }

    [AvaloniaTest]
    public void FormStatus_should_be_translated_by_the_designer_constructor()
    {
        using TranslationTestScope translationScope = new();
        string original = AppSettings.CurrentTranslation ?? "";
        try
        {
            AppSettings.CurrentTranslation = "German";
            using FormStatus form = new();

            form.GetAbortButton().Content.Should().Be("_Abbrechen", "InitializeComplete must translate the dialog the loader built");
        }
        finally
        {
            AppSettings.CurrentTranslation = original;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormStatus_should_refuse_title_bar_close_without_disposing_the_command_runner(bool completed)
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new UserControl());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), registry, useDialogSettings: false);
        int aborts = 0;
        SetFormStatusCallback(form, "ProcessCallback", _ => { });
        SetFormStatusCallback(form, "AbortCallback", _ => aborts++);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            runner.Received(1).ResetConsole();
            if (completed)
            {
                InvokeFormStatusMethod(form, "Done", true);
            }

            bool cancelled = RequestNativeClose(form, WindowCloseReason.WindowClosing);

            cancelled.Should().BeTrue("the original disables the control-box close command");
            form.IsVisible.Should().BeTrue();
            aborts.Should().Be(0);
            ((IDisposable)runner).DidNotReceive().Dispose();
            runner.DidNotReceive().KillCommandProcess();
            form.GetOutputString().Should().NotContain("Aborted");

            form.Close();

            form.IsVisible.Should().BeFalse("programmatic completion must still be able to close the dialog");
            ((IDisposable)runner).Received(1).Dispose();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormStatus_should_keep_the_explicit_abort_callback_and_result()
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new UserControl());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), registry, useDialogSettings: false);
        int aborts = 0;
        SetFormStatusCallback(form, "ProcessCallback", _ => { });
        SetFormStatusCallback(form, "AbortCallback", _ => aborts++);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            aborts.Should().Be(1);
            form.ErrorOccurred().Should().BeTrue();
            form.GetOutputString().Should().Contain("Aborted");
            form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.Abort);
            form.GetOkButton().IsEnabled.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(WindowCloseReason.OwnerWindowClosing)]
    [TestCase(WindowCloseReason.ApplicationShutdown)]
    [TestCase(WindowCloseReason.OSShutdown)]
    public void FormStatus_should_allow_owner_and_application_shutdown(WindowCloseReason reason)
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new UserControl());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), registry, useDialogSettings: false);
        SetFormStatusCallback(form, "ProcessCallback", _ => { });
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            RequestNativeClose(form, reason).Should().BeFalse();
            form.Close();

            form.IsVisible.Should().BeFalse();
            ((IDisposable)runner).Received(1).Dispose();
        }
        finally
        {
            form.Close();
        }
    }

    private static bool RequestNativeClose(Window form, WindowCloseReason reason)
    {
        PropertyInfo closing = typeof(Avalonia.Platform.IWindowImpl).GetProperty("Closing", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The platform close callback could not be found.");
        Func<WindowCloseReason, bool> requestClose = (Func<WindowCloseReason, bool>?)closing.GetValue(form.PlatformImpl)
            ?? throw new InvalidOperationException("The window has no platform close callback.");
        return requestClose(reason);
    }

    private static void SetFormStatusCallback(FormStatus form, string name, Action<FormStatus> callback)
    {
        FieldInfo field = typeof(FormStatus).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"FormStatus.{name} could not be found.");
        field.SetValue(form, callback);
    }

    private static void InvokeFormStatusMethod(FormStatus form, string name, params object[] arguments)
    {
        MethodInfo method = typeof(FormStatus).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"FormStatus.{name} could not be found.");
        method.Invoke(form, arguments);
    }

    [AvaloniaTest]
    public void FormProcess_should_construct()
    {
        using FormProcess form = new(CreateCommands(Path.GetTempPath()), arguments: "version", Path.GetTempPath(), input: null, useDialogSettings: true);
        form.Title.Should().StartWith("Process");
        form.ProcessString.Should().NotBeNullOrEmpty();
    }

    [AvaloniaTest]
    public void FormProcess_should_pass_WSL_git_globs_directly_without_a_login_shell_reparse()
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.WslArguments-{Guid.NewGuid():N}.settings");
        DistributedSettings settings = new(lowerPriority: null, new GitExtSettingsCache(settingsPath, autoSave: false), SettingLevel.Unknown);
        try
        {
            AppSettings.UsingContainer(settings, () =>
            {
                AppSettings.SetBool(nameof(AppSettings.WslGitEnabled), true);
                AppSettings.SetString(nameof(AppSettings.WslCommand), "wsl");
                AppSettings.SetString(nameof(AppSettings.WslGitCommand), "git");
                const string directory = @"\\wsl$\Ubuntu\home\example repo\";
                const string arguments = "log --exclude=refs/sessions/** --exclude=refs/agents/** --all";
                using FormProcess form = new(CreateCommands(Path.GetTempPath()), arguments, directory, input: null, useDialogSettings: true);

                form.ProcessString.Should().Be("wsl");
                form.ProcessArguments.Should().Be($"-d Ubuntu --cd {directory.RemoveTrailingPathSeparator().Quote()} --exec git {arguments}");
                File.Exists(settingsPath).Should().BeFalse("the argument-only fixture must not persist even its isolated settings");
            });
        }
        finally
        {
            File.Delete(settingsPath);
        }
    }

    [AvaloniaTest]
    [TestCase("version", true)]
    [TestCase("definitely-not-a-git-command", false)]
    public void FormProcess_ShowDialog_should_return_the_completed_command_output_without_changing_success(string arguments, bool expectedSuccess)
    {
        using InitializedTestForm owner = new();
        FormProcess? openedProcess = null;
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
        Stopwatch elapsed = Stopwatch.StartNew();
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                openedProcess = process;
                timer.Start();
            }
        });
        timer.Tick += (_, _) =>
        {
            if (openedProcess is { } process && (process.GetOkButton().IsEnabled || elapsed.Elapsed > TimeSpan.FromSeconds(30)))
            {
                timer.Stop();
                process.Close();
            }
        };
        owner.Show();
        try
        {
            bool success = FormProcess.ShowDialog(owner, CreateCommands(Path.GetTempPath()), arguments, Path.GetTempPath(), input: null, useDialogSettings: false, out string output);

            success.Should().Be(expectedSuccess);
            openedProcess.Should().NotBeNull();
            openedProcess!.GetOkButton().IsEnabled.Should().BeTrue("the process must complete rather than time out");
            output.Should().Be(openedProcess.GetOutputString()).And.NotBeNullOrWhiteSpace();
            if (expectedSuccess)
            {
                output.Should().Contain("git version");
            }
            else
            {
                output.Should().Contain("definitely-not-a-git-command");
            }
        }
        finally
        {
            timer.Stop();
            openedProcess?.Close();
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemoteProcess_should_construct_with_the_existing_translation_boundary()
    {
        using FormRemoteProcess form = new(CreateCommands(Path.GetTempPath()), arguments: "version");
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        form.Should().BeAssignableTo<FormProcess>();
        translation.Received(1).AddTranslationItem(nameof(FormRemoteProcess), "$this", "Text", Arg.Any<string>());
        translation.Received(1).AddTranslationItem(nameof(FormRemoteProcess), "Abort", "Text", "&Abort");
        translation.Received(1).AddTranslationItem(
            nameof(FormRemoteProcess),
            "_fingerprintNotRegistredText",
            "Text",
            Arg.Any<string>());
    }

    [AvaloniaTest]
    public void FormRemoteProcess_should_allow_a_consumer_to_retry_a_failed_remote_command()
    {
        using FormRemoteProcess form = new(
            CreateCommands(Path.GetTempPath()),
            arguments: "definitely-not-a-git-command");
        int exitCallbacks = 0;
        form.HandleOnExitCallback = (ref bool isError, FormProcess process) =>
        {
            exitCallbacks++;
            if (isError && exitCallbacks == 1)
            {
                process.ProcessArguments = "version";
                process.Retry();
                return true;
            }

            return false;
        };

        bool originalCloseProcessDialog = AppSettings.CloseProcessDialog;
        try
        {
            AppSettings.CloseProcessDialog = false;
            form.Show();
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && stopwatch.ElapsedMilliseconds < 30_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue("the retried git command should finish");
            exitCallbacks.Should().Be(2);
            form.ErrorOccurred().Should().BeFalse();
            form.GetOutputString().Should().Contain("git version");
        }
        finally
        {
            form.Close();
            AppSettings.CloseProcessDialog = originalCloseProcessDialog;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public void FormRemoteProcess_should_prompt_for_missing_key_and_obey_retry(bool retry)
    {
        string originalSshPath = AppSettings.SshPath;
        AppSettings.SshPath = "plink.exe";
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new Border());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _serviceContainer.AddService(registry);
        int starts = 0;
        int prompts = 0;
        runner.When(value => value.StartCommand(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>()))
            .Do(_ =>
            {
                starts++;
                if (starts == 2)
                {
                    Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0)));
                }
            });
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.GetType().Name == "FormPuttyError")
            {
                prompts++;
                Dispatcher.UIThread.Post(() => window.FindControl<Button>(retry ? "Retry" : "Cancel")!
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }
        });
        using FormRemoteProcess form = new(CreateCommands(Path.GetTempPath()), "version");
        bool originalCloseProcessDialog = AppSettings.CloseProcessDialog;
        try
        {
            AppSettings.CloseProcessDialog = false;
            form.Show();
            runner.CommandOutputReceived += Raise.EventWith(runner, new ConsoleOutputEventArgs("FATAL ERROR: authentication failed\n"));
            runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(1));
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && stopwatch.ElapsedMilliseconds < 5_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue();
            prompts.Should().Be(OperatingSystem.IsWindows() ? 1 : 0);
            starts.Should().Be(OperatingSystem.IsWindows() && retry ? 2 : 1);
            form.ErrorOccurred().Should().Be(!OperatingSystem.IsWindows() || !retry);
        }
        finally
        {
            form.Close();
            AppSettings.CloseProcessDialog = originalCloseProcessDialog;
            AppSettings.SshPath = originalSshPath;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormProcess_should_not_start_after_the_dialog_closes_during_startup(bool closeDuringConsoleReset)
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new Border());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _serviceContainer.AddService(registry);
        using FormProcess form = new(
            CreateCommands(Path.GetTempPath()),
            arguments: "version",
            Path.GetTempPath(),
            input: null,
            useDialogSettings: false);
        if (closeDuringConsoleReset)
        {
            runner.When(value => value.ResetConsole()).Do(_ => form.Close());
        }
        else
        {
            form.Opened += (_, _) => form.Close();
        }

        form.Show();

        form.IsVisible.Should().BeFalse();
        form.Retry();
        ((IDisposable)runner).Received(1).Dispose();
        runner.Received(closeDuringConsoleReset ? 1 : 0).ResetConsole();
        runner.DidNotReceiveWithAnyArgs().StartCommand(default!, default!, default!, default!);
    }

    [AvaloniaTest]
    public void FormProcess_Escape_should_close_through_the_process_command_handler()
    {
        using FormProcess form = new(
            CreateCommands(Path.GetTempPath()),
            arguments: "version",
            Path.GetTempPath(),
            input: null,
            useDialogSettings: false);
        form.Show();

        form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormProcess_Escape_should_terminate_a_running_linux_command()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Linux process groups are required for this test.");
        }

        using FormProcess form = new(
            CreateCommands(Path.GetTempPath()),
            arguments: "-c \"sleep 100 & echo $!; wait\"",
            Path.GetTempPath(),
            input: null,
            useDialogSettings: true,
            process: "/bin/bash");
        try
        {
            form.Show();
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (string.IsNullOrWhiteSpace(form.GetOutputString()) && stopwatch.ElapsedMilliseconds < 5_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            int childProcessId = int.Parse(form.GetOutputString().Trim());

            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            form.IsVisible.Should().BeFalse();
            SpinWait.SpinUntil(
                () => ProcessTestHelper.HasExited(childProcessId),
                TimeSpan.FromSeconds(5)).Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormProcess_should_report_its_progress_on_the_taskbar_like_the_originalAsync()
    {
        GitUI.Compat.ITaskbarShell previousShell = GitUI.Compat.TaskbarManager.TestAccessor.Shell;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new() { HasMainWindow = true };
        FormProcess? form = null;
        try
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = shell;
            form = new FormProcess(CreateCommands(Path.GetTempPath()), arguments: "version", Path.GetTempPath(), input: null, useDialogSettings: false);
            form.Show();
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && stopwatch.ElapsedMilliseconds < 30_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue();

            // Git reports transfer progress as text; the dialog parses the percentage.
            MethodInfo setProgress = typeof(FormStatus).GetMethod("SetProgressAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)setProgress.Invoke(form, ["Receiving objects:  40% (4/10)"])!;
            form.Close();
            Dispatcher.UIThread.RunJobs();

            shell.ProgressStates.Should().OnlyContain(call => call.Window == shell.OwnerHandle);
            shell.ProgressStates.Select(call => call.State).Should().StartWith(
                [TaskbarProgressBarState.Indeterminate, TaskbarProgressBarState.Normal, TaskbarProgressBarState.Normal]);
            shell.ProgressStates[^1].State.Should().Be(TaskbarProgressBarState.NoProgress);
            shell.ProgressValues.Select(call => (call.Completed, call.Total)).Should().Equal((100UL, 100UL), (40UL, 100UL));
        }
        finally
        {
            form?.Close();
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = previousShell;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormStatus_should_show_a_failed_command_in_the_taskbar_progress()
    {
        GitUI.Compat.ITaskbarShell previousShell = GitUI.Compat.TaskbarManager.TestAccessor.Shell;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new() { HasMainWindow = true };
        try
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = shell;
            using FormStatus form = new(CreateCommands(Path.GetTempPath()), GitUI.ConsoleEmulation.PlainText.PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: false);

            InvokeFormStatusMethod(form, "Done", false);

            shell.ProgressStates.Should().Equal((shell.OwnerHandle, TaskbarProgressBarState.Error));
            shell.ProgressValues.Should().Equal((shell.OwnerHandle, 100UL, 100UL));
        }
        finally
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = previousShell;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void TaskbarProgress_should_need_a_native_main_window_like_the_original()
    {
        GitUI.Compat.ITaskbarShell previousShell = GitUI.Compat.TaskbarManager.TestAccessor.Shell;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new();
        try
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = shell;

            TaskbarProgress.SetProgress(TaskbarProgressBarState.Normal, 10, 100);
            TaskbarProgress.SetState(TaskbarProgressBarState.Paused);
            TaskbarProgress.Clear();

            shell.Calls.Should().BeEmpty("the shell reports no main window");
        }
        finally
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = previousShell;
        }
    }

    [AvaloniaTest]
    public void FormProcess_should_run_a_git_command_and_report_success()
    {
        FormProcess form = new(CreateCommands(Path.GetTempPath()), arguments: "version", Path.GetTempPath(), input: null, useDialogSettings: false);
        try
        {
            form.Show();

            // The command runs in the background; pump the dispatcher until Done enables OK.
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && stopwatch.ElapsedMilliseconds < 30_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue("the git process should finish and enable OK");
            form.ErrorOccurred().Should().BeFalse();
            form.GetOutputString().Should().Contain("git version");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormProcess_should_report_an_error_for_a_failing_command()
    {
        FormProcess form = new(CreateCommands(Path.GetTempPath()), arguments: "definitely-not-a-git-command", Path.GetTempPath(), input: null, useDialogSettings: false);
        try
        {
            form.Show();

            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && stopwatch.ElapsedMilliseconds < 30_000)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(25);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue("the git process should finish and enable OK");
            form.ErrorOccurred().Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }
}
