using System.Collections.Concurrent;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using CommonTestUtils;
using GitCommands;
using GitCommands.Logging;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;
using GitExtensions.Platform.Terminal;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using Iciclecreek.Terminal;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using Porta.Pty;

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
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task Flatpak_script_routes_should_respect_origin_and_the_shell_setting(bool useHost, bool embedded)
    {
        using AppSettingsTestScope settings = new();
        FlatpakShellSettings.UseHostShell.Value = useHost;
        AppSettings.UseConsoleEmulatorForCommands.Value = embedded;
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        AppSettings.CloseProcessDialog.Value = true;
        if (File.Exists("/.flatpak-info"))
        {
            AppPlatform.IsFlatpak.Should().BeTrue();
        }

        if (!AppPlatform.IsFlatpak)
        {
            FlatpakShellSettings.HostEnabled.Should().BeFalse();
            using IDisposable simulated = AppPlatform.GetTestAccessor().Replace(isFlatpak: true);
            ScriptLaunch.User("/bin/sh", "same.sh").Command.Should().Be(useHost ? "/app/bin/gitextensions-host-tool" : "/bin/sh");
            ScriptLaunch.Generated("/bin/sh", "same.sh").Command.Should().Be("/bin/sh");
            BatchScript.GitCommand.Should().Be("/app/bin/git");
            return;
        }

        DirectoryInfo directory = Directory.CreateTempSubdirectory("ge-script-");
        string? previous = Environment.GetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_SELECTED");
        try
        {
            string root = directory.FullName;
            GitUICommands actual = CreateCommands(root);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(actual.Module);
            commands.BrowseRepo.Returns(Substitute.For<IBrowseRepo>());
            commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(_serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>());
            using InitializedTestForm owner = new();
            owner.Show();
            const string probe = "if test -f /.flatpak-info; then echo sandbox; else echo host; fi";
            string expected = useHost ? "host" : "sandbox";
            await File.WriteAllTextAsync(Path.Join(root, "same script.sh"), probe + " | tee \"$1\"");
            foreach (string route in new[] { "direct", "window", "detached" })
            {
                ScriptInfo script = new()
                {
                    Name = route,
                    Command = route == "direct" ? "navigateTo:/bin/sh" : "/bin/sh",
                    Arguments = $"\"same script.sh\" {route}",
                    RunInBackground = route == "detached",
                };
                ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();
                string result = Path.Join(root, route);
                await WaitForCommandDialogAsync(() => File.Exists(result) && new FileInfo(result).Length > 0);
                File.ReadAllText(result).Trim().Should().Be(expected);
            }

            commands.BrowseRepo!.Received().GoToRef(expected, true);
            foreach (string selection in new[] { "0", "1" })
            {
                Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_SELECTED", selection);
                actual.StartBatchFileProcessDialog($"{probe} > generated{selection}\necho $GITEXTENSIONS_HOST_GIT_SELECTED >> generated{selection}\n{BatchScript.GitCommand} --version >> generated{selection}\n");
                File.ReadAllLines(Path.Join(root, "generated" + selection)).Should().ContainInOrder("sandbox", "0");
                File.ReadAllText(Path.Join(root, "generated" + selection)).Should().Contain("git version");
            }

            owner.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_SELECTED", previous);
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    [TestCase(false)]
    [TestCase(true)]
    public async Task PowerShell_script_should_use_the_selected_transport(bool useHost)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using AppSettingsTestScope settings = new();
        FlatpakShellSettings.UseHostShell.Value = useHost;
        string root = Directory.CreateTempSubdirectory("ge-pwsh-").FullName;
        string[] variables = ["PATH", "GITEXTENSIONS_FLATPAK_SPAWN", "HOME", "DISPLAY", "SSH_ASKPASS", "SSH_ASKPASS_REQUIRE"];
        Dictionary<string, string?> previous = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            // Exercise the packaged proxy without requiring PowerShell to be installed on either side.
            string spawn = Path.Join(root, "spawn");
            string pwsh = Path.Join(root, "pwsh");
            await File.WriteAllTextAsync(spawn, "#!/bin/sh\nwhile test \"${1#--}\" != \"$1\"; do shift; done\nexport GE_SCRIPT_TEST=host\nexec \"$@\"\n");
            await File.WriteAllTextAsync(pwsh, "#!/bin/sh\nprintf '%s\\n' \"${GE_SCRIPT_TEST:-local}\" \"$@\" > tmp && mv tmp result\necho foreground-output\n");
            File.SetUnixFileMode(spawn, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.SetUnixFileMode(pwsh, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", root + Path.PathSeparator + previous["PATH"]);
            Environment.SetEnvironmentVariable("GITEXTENSIONS_FLATPAK_SPAWN", spawn);
            using InitializedTestForm owner = new();
            owner.Show();
            GitUICommands commands = CreateCommands(root);
            ScriptInfo script = new() { Name = "PowerShell", IsPowerShell = true, Command = "Write-Output", Arguments = "two words", RunInBackground = true };
            ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();
            string result = Path.Join(root, "result");
            await WaitForCommandDialogAsync(() => File.Exists(result));
            File.ReadAllLines(result).Should().Equal(AppPlatform.IsFlatpak && useHost ? "host" : "local",
                "-ExecutionPolicy", "Unrestricted", "-Command", "Write-Output two words");

            AppSettings.CloseProcessDialog.Value = true;
            AppSettings.UseConsoleEmulatorForCommands.Value = false;
            File.Delete(result);
            script.RunInBackground = false;
            FormProcess? opened = null;
            string? output = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((form, _) => opened = form);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
            using IDisposable driver = DispatcherTimer.Run(() =>
            {
                if (timeout.IsCancellationRequested)
                {
                    opened?.Close();
                    return false;
                }

                if (opened is not { IsVisible: true } form || !form.GetOkButton().IsEnabled)
                {
                    return true;
                }

                output = form.GetOutputString();
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                return form.IsVisible;
            }, TimeSpan.FromMilliseconds(20));

            ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();
            timeout.IsCancellationRequested.Should().BeFalse();
            output.Should().Contain("foreground-output");
            File.ReadAllLines(result).Should().Equal(AppPlatform.IsFlatpak && useHost ? "host" : "local",
                "-ExecutionPolicy", "Unrestricted", "-Command", "Write-Output two words");
            owner.Close();
        }
        finally
        {
            foreach ((string key, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    public void PasswordInput_should_construct()
    {
        PasswordInput control = new();
        control.Password.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void PasswordInput_should_receive_the_first_character_as_the_initial_active_control()
    {
        PasswordInput input = new();
        using InitializedTestForm owner = new() { Content = input, ActiveControl = input };
        owner.Show();
        Dispatcher.UIThread.RunJobs();

        owner.KeyTextInput("x");

        input.Password.IsFocused.Should().BeTrue();
        input.Password.Text.Should().Be("x");
    }

    [AvaloniaTest]
    public void PasswordInput_should_send_on_enter_while_focused_and_restore_the_owner_default_button()
    {
        PasswordInput input = new();
        Button originalAccept = new() { Content = "Owner action" };
        int originalAcceptClicks = 0;
        originalAccept.Click += (_, _) => originalAcceptClicks++;
        List<string> submitted = [];
        input.PasswordEntered += (_, e) => submitted.Add(e.Text);
        using InitializedTestForm owner = new()
        {
            Content = new StackPanel { Children = { input, originalAccept } },
            AcceptButton = originalAccept,
            Width = 380,
            Height = 150,
        };
        owner.Show();
        Dispatcher.UIThread.RunJobs();

        TextBox password = input.Password;
        Button reveal = input.FindControl<Button>("ShowPassword")!;
        password.Text = "example";
        char passwordMask = password.PasswordChar;
        passwordMask.Should().NotBe(default);

        owner.ClickControl(reveal);
        password.PasswordChar.Should().Be(default);
        password.IsFocused.Should().BeTrue();
        reveal.Focus().Should().BeTrue();
        password.PasswordChar.Should().Be(default);
        owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
        owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
        password.PasswordChar.Should().Be(passwordMask);
        password.IsFocused.Should().BeTrue();

        owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, keySymbol: null);
        submitted.Should().Equal("example");
        password.Text.Should().BeEmpty();
        originalAcceptClicks.Should().Be(0);

        originalAccept.Focus().Should().BeTrue();
        owner.AcceptButton.Should().BeSameAs(originalAccept);
        owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, keySymbol: null);
        originalAcceptClicks.Should().Be(1);
        submitted.Should().ContainSingle();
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
    [NonParallelizable]
    public void Status_input_should_submit_only_the_revealed_fixture_text_and_restore_the_password_option()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowProcessDialogPasswordInput.Value = false;
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(_ => new TextBox { Text = "command output", IsReadOnly = true });
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        using InitializedTestForm owner = new();
        owner.Show();

        int aborts = 0;
        GitUICommands commands = CreateCommands(Path.GetTempPath());
        using (FormStatus status = Open())
        {
            status.Owner.Should().BeSameAs(owner);
            CheckBox showPassword = status.FindControl<CheckBox>("ShowPassword")!;
            PasswordInput input = status.FindControl<PasswordInput>("PasswordInput")!;
            showPassword.IsChecked.Should().BeFalse();
            input.IsEffectivelyVisible.Should().BeFalse();
            status.ClickControl(showPassword);
            input.IsEffectivelyVisible.Should().BeTrue();
            input.Padding.Should().Be(new Avalonia.Thickness(8));
            input.Background.Should().NotBeNull().And.NotBeSameAs(status.FindControl<StackPanel>("ControlsPanel")!.Background);
            TextBox password = input.Password;
            status.ClickControl(password);
            status.KeyTextInput("fixture text");
            password.PasswordChar.Should().NotBe(default);
            status.PressKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control);
            password.Text.Should().Be("fixture ");
            status.KeyTextInput("text");
            status.ClickControl(input.FindControl<Button>("ShowPassword")!);
            password.PasswordChar.Should().Be(default);
            status.PressKey(Key.Enter, PhysicalKey.Enter);
            runner.Received(1).WriteCommandProcessInput("fixture text\n");
            password.Text.Should().BeEmpty();

            status.ClickControl(status.GetAbortButton());
            aborts.Should().Be(1);
            status.ErrorOccurred().Should().BeTrue();
            status.GetOutputString().Should().Contain("Aborted");
            status.AcceptButton.Should().BeSameAs(status.GetOkButton());
            status.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.Abort);
            status.PressKey(Key.Enter, PhysicalKey.Enter);
            status.IsVisible.Should().BeFalse();
            status.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.OK);
        }

        using FormStatus reopened = Open();
        PasswordInput reopenedInput = reopened.FindControl<PasswordInput>("PasswordInput")!;
        reopenedInput.IsEffectivelyVisible.Should().BeTrue();
        reopenedInput.Password.PasswordChar.Should().NotBe(default);
        reopenedInput.Password.Text.Should().BeNullOrEmpty();
        ((IDisposable)runner).Received(1).Dispose();
        reopened.ClickControl(reopened.FindControl<CheckBox>("ShowPassword")!);
        reopenedInput.IsEffectivelyVisible.Should().BeFalse();
        AppSettings.ShowProcessDialogPasswordInput.Value.Should().BeFalse();
        reopened.Close();
        ((IDisposable)runner).Received(2).Dispose();

        FormStatus Open()
        {
            FormStatus status = new(commands, registry, useDialogSettings: true);
            SetFormStatusCallback(status, "ProcessCallback", _ => { });
            SetFormStatusCallback(status, "AbortCallback", _ => aborts++);
            status.Show(owner);
            Dispatcher.UIThread.RunJobs();
            return status;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Status_input_should_send_password_text_to_a_local_process_and_keep_the_control_on_reopen()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        AppSettings.CloseProcessDialog.Value = false;
        AppSettings.ShowProcessDialogPasswordInput.Value = false;
        using GitModuleTestHelper repository = new("process password input");
        string directory = repository.Module.WorkingDir;
        const string script = "printf 'waiting for fixture input\\n'\nIFS= read -r line\ntest \"$line\" = 'fixture reply' || exit 7\nprintf 'received fixture input\\n'\n";
        File.WriteAllText(Path.Combine(directory, "read-input.sh"), script);
        ArgumentString arguments = $"-c {"alias.ge-read-input=!sh read-input.sh".Quote()} ge-read-input";
        GitUICommands commands = CreateCommands(directory);
        using InitializedTestForm owner = new();
        owner.Show();

        RunInput(expectedVisible: false);
        AppSettings.ShowProcessDialogPasswordInput.Value.Should().BeTrue();
        RunInput(expectedVisible: true);

        void RunInput(bool expectedVisible)
        {
            FormProcess? opened = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((form, _) => opened = form);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
            bool submitted = false;
            Exception? failure = null;
            using IDisposable driver = DispatcherTimer.Run(() =>
            {
                if (timeout.IsCancellationRequested)
                {
                    failure = new TimeoutException("The local command did not complete.");
                    opened?.Close();
                    return false;
                }

                if (opened is not { IsVisible: true } form)
                {
                    return true;
                }

                try
                {
                    if (submitted)
                    {
                        if (!form.GetOkButton().IsEnabled)
                        {
                            return true;
                        }

                        form.PressKey(Key.Enter, PhysicalKey.Enter);
                        return form.IsVisible;
                    }

                    if (!form.GetOutputString().Contains("waiting for fixture input", StringComparison.Ordinal))
                    {
                        return true;
                    }

                    form.Owner.Should().BeSameAs(owner);
                    CheckBox toggle = form.FindControl<CheckBox>("ShowPassword")!;
                    PasswordInput input = form.FindControl<PasswordInput>("PasswordInput")!;
                    input.IsEffectivelyVisible.Should().Be(expectedVisible);
                    if (!expectedVisible)
                    {
                        form.ClickControl(toggle);
                    }

                    input.IsEffectivelyVisible.Should().BeTrue();
                    form.ClickControl(input.Password);
                    form.KeyTextInput("fixture reply");
                    form.PressKey(Key.Enter, PhysicalKey.Enter);
                    submitted = true;
                    return true;
                }
                catch (Exception ex)
                {
                    failure = ex;
                    form.Close();
                    return false;
                }
            }, TimeSpan.FromMilliseconds(20));

            bool success = FormProcess.ShowDialog(owner, commands, arguments,
                directory, input: null, useDialogSettings: true, out string? output);
            failure.Should().BeNull();
            submitted.Should().BeTrue();
            success.Should().BeTrue();
            output.Should().Contain("waiting for fixture input").And.Contain("received fixture input");
        }
    }

    [AvaloniaTest]
    public void FormStatus_should_show_waiting_success_and_error_window_icons()
    {
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), GitUI.ConsoleEmulation.PlainText.PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: false);
        WindowIcon waiting = form.Icon ?? throw new InvalidOperationException("FormStatus has no waiting icon.");

        InvokeFormStatusMethod(form, "Done", false, null);
        WindowIcon error = form.Icon ?? throw new InvalidOperationException("FormStatus has no error icon.");
        error.Should().NotBeSameAs(waiting);
        form.Title.Should().Be(TranslatedStrings.Error);

        InvokeFormStatusMethod(form, "Reset");
        form.Icon.Should().BeSameAs(waiting);

        InvokeFormStatusMethod(form, "Done", true, null);
        WindowIcon success = form.Icon ?? throw new InvalidOperationException("FormStatus has no success icon.");
        success.Should().NotBeSameAs(waiting).And.NotBeSameAs(error);
        form.Title.Should().Be(TranslatedStrings.Done);
    }

    [AvaloniaTest]
    public async Task FormStatus_should_show_progress_with_an_emulated_console_and_keep_an_explicit_error_titleAsync()
    {
        const string progress = "Receiving objects:  40% (4/10)";
        const string error = "Could not fetch the branch";
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        runner.Control.Returns(new UserControl());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        using FormStatus form = new(CreateCommands(Path.GetTempPath()), registry, useDialogSettings: false);

        MethodInfo setProgress = typeof(FormStatus).GetMethod("SetProgressAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)setProgress.Invoke(form, [progress])!;
        form.Title.Should().Be(progress);

        InvokeFormStatusMethod(form, "Done", false, error);
        form.Title.Should().Be(error);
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
                InvokeFormStatusMethod(form, "Done", true, null);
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

    private static void InvokeFormStatusMethod(FormStatus form, string name, params object?[] arguments)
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
        using AppSettingsTestScope settings = new();
        using InitializedTestForm owner = new();
        FormProcess? openedProcess = null;
        WindowBase? parent = null;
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
                parent = process.Owner;
                if (process.GetOkButton().IsEnabled)
                {
                    if (expectedSuccess)
                    {
                        process.ClickControl(process.GetOkButton());
                    }
                    else
                    {
                        process.PressKey(Key.Enter, PhysicalKey.Enter);
                    }
                }

                if (process.IsVisible)
                {
                    process.Close();
                }
            }
        };
        owner.Show();
        try
        {
            bool success = FormProcess.ShowDialog(owner, CreateCommands(Path.GetTempPath()), arguments, Path.GetTempPath(), input: null, useDialogSettings: false, out string output);

            success.Should().Be(expectedSuccess);
            openedProcess.Should().NotBeNull();
            parent.Should().BeSameAs(owner);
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
    [NonParallelizable]
    public void Process_input_should_persist_keep_open_and_auto_close_the_reopened_successful_command()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = false;
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        using GitModuleTestHelper repository = new("process-keep-open");
        string folder = repository.Module.WorkingDir;
        bool keepChanged = false;
        using InitializedTestForm owner = new();
        List<FormProcess> dialogs = [];
        Exception? fault = null;
        using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) =>
        {
            dialogs.Add(process);
            if (dialogs.Count != 1)
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    process.Owner.Should().BeSameAs(owner);
                    CheckBox keep = process.FindControl<CheckBox>("KeepDialogOpen")!;
                    keep.IsChecked.Should().BeTrue();
                    process.UpdateLayout();
                    process.ClickControl(keep);
                    keep.IsChecked.Should().BeFalse();
                    AppSettings.CloseProcessDialog.Value.Should().BeTrue();
                    keepChanged = true;
                }
                catch (Exception ex)
                {
                    fault = ex;
                    process.Close();
                }
            });
        });
        DateTime deadline = DateTime.UtcNow.AddSeconds(25);
        using IDisposable finish = DispatcherTimer.Run(() =>
        {
            if (dialogs.LastOrDefault() is { IsVisible: true } process)
            {
                // The failed command can finish before the posted checkbox input runs.
                if (dialogs.Count == 1 && keepChanged && process.GetOkButton().IsEnabled)
                {
                    process.ClickControl(process.GetOkButton());
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    process.Close();
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));
        owner.Show();
        try
        {
            IGitUICommands commands = CreateCommands(folder);
            FormProcess.ShowDialog(owner, commands, "definitely-not-a-git-command", folder, input: null, useDialogSettings: true,
                out string failure).Should().BeFalse();
            failure.Should().Contain("definitely-not-a-git-command");
            fault.Should().BeNull();
            AppSettings.CloseProcessDialog.Value.Should().BeTrue();

            FormProcess.ShowDialog(owner, commands, "version", folder, input: null, useDialogSettings: true,
                out string success).Should().BeTrue();
            dialogs.Should().HaveCount(2);
            dialogs[1].FindControl<CheckBox>("KeepDialogOpen")!.IsChecked.Should().BeFalse();
            dialogs[1].IsVisible.Should().BeFalse();
            success.Should().Contain("git version");
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true, TestName = "FormProcess_should_abort_a_running_local_command_from_the_pointer_button")]
    [TestCase(true, true, TestName = "FormRemoteProcess_should_abort_a_running_local_command_from_the_pointer_button")]
    public async Task FormProcess_ShowDialog_should_not_report_a_running_terminal_command_as_successful_after_Escape(bool remote, bool pointerAbort)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = true;
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-process-result-");
        using InitializedTestForm owner = new();
        FormProcess? openedProcess = null;
        int? commandPid = null;
        bool terminalFocused = false;
        bool timedOut = false;
        try
        {
            string executable;
            ArgumentString arguments;
            if (remote)
            {
                executable = AppSettings.GitCommand;
                const string script = "printf 'modal-close-ready\\n'\nexec sleep 90\n";
                File.WriteAllText(Path.Join(directory.FullName, "keep-running.sh"), script);
                arguments = $"-c {"alias.ge-modal-wait=!sh keep-running.sh".Quote()} ge-modal-wait";
            }
            else if (OperatingSystem.IsWindows())
            {
                executable = Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                const string script = "[Console]::WriteLine('modal-close-ready'); Start-Sleep -Seconds 90";
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                arguments = $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}";
            }
            else
            {
                executable = "/bin/sh";
                arguments = """-c "echo modal-close-ready; exec sleep 90" """;
            }

            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormProcess process)
                {
                    openedProcess = process;
                }
            });
            Stopwatch elapsed = Stopwatch.StartNew();
            using IDisposable closeProcess = DispatcherTimer.Run(() =>
            {
                if (openedProcess is { IsVisible: true } process)
                {
                    if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                    {
                        timedOut = true;
                        process.Close();
                        return false;
                    }

                    if (commandPid is null && process.GetOutputString().Contains("modal-close-ready", StringComparison.Ordinal)
                        && process.GetOutputPanel().GetVisualDescendants().OfType<TerminalControl>().SingleOrDefault() is { IsLive: true } terminal)
                    {
                        commandPid = terminal.Pid;
                        terminalFocused = terminal.Focus();
                        if (pointerAbort)
                        {
                            process.ClickControl(process.GetAbortButton());
                        }
                        else
                        {
                            process.PressKey(Key.Escape, PhysicalKey.Escape);
                        }
                    }
                }

                return true;
            }, TimeSpan.FromMilliseconds(20));
            owner.Show();
            GitUICommands commands = CreateCommands(directory.FullName);
            string? output;
            bool success;
            if (remote)
            {
                success = FormRemoteProcess.ShowDialog(owner, commands, arguments);
                output = openedProcess?.GetOutputString();
            }
            else
            {
                success = FormProcess.ShowDialog(
                    owner, commands, arguments, directory.FullName,
                    input: null, useDialogSettings: false, out output, process: executable);
            }

            commandPid.Should().BeGreaterThan(0, "a live terminal must publish its readiness marker. Output: {0}", output);
            terminalFocused.Should().BeTrue("the live terminal must be ready for interactive input");
            timedOut.Should().BeFalse("the abort input must close the live terminal dialog");
            await WaitForCommandDialogAsync(() => ProcessTestHelper.HasExited(commandPid!.Value));
            output.Should().Contain("modal-close-ready");
            success.Should().BeFalse();
        }
        finally
        {
            openedProcess?.Close();
            owner.Close();
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Clean_working_directory_should_only_continue_to_submodules_after_a_successful_repository_preview(bool failRepositoryCommand)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        AppSettings.CloseProcessDialog.Value = false;
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-cleanup-preview-");
        try
        {
            GitUICommands commands = CreateCommands(directory.FullName);
            commands.Module.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
            string untrackedFile = Path.Combine(directory.FullName, "untracked.txt");
            File.WriteAllText(untrackedFile, "preserve this file");

            using FormCleanupRepository form = new(commands);
            form.FindControl<CheckBox>("CleanSubmodules")!.IsChecked = true;
            form.FindControl<CheckBox>("checkBoxIncludePathFilter")!.IsChecked = true;
            form.FindControl<TextBox>("textBoxIncludePaths")!.Text = failRepositoryCommand ? ":(invalid)untracked.txt" : "untracked.txt";
            FormProcess? openedProcess = null;
            int openedCount = 0;
            int completedCount = 0;
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormProcess process)
                {
                    openedProcess = process;
                    openedCount++;
                }
            });
            Stopwatch elapsed = Stopwatch.StartNew();
            using IDisposable closeProcess = DispatcherTimer.Run(() =>
            {
                if (openedProcess is { IsVisible: true } process)
                {
                    if (process.GetOkButton().IsEnabled)
                    {
                        completedCount++;
                        process.Close();
                    }
                    else if (elapsed.Elapsed > TimeSpan.FromSeconds(15))
                    {
                        process.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    }
                }

                return true;
            }, TimeSpan.FromMilliseconds(20));
            form.Show();

            form.FindControl<Button>("Preview")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            int expectedCount = failRepositoryCommand ? 1 : 2;
            openedCount.Should().Be(expectedCount);
            completedCount.Should().Be(expectedCount);
            form.FindControl<TextBox>("PreviewOutput")!.Text.Should().Contain(failRepositoryCommand ? "pathspec magic" : "Would remove untracked.txt");
            File.ReadAllText(untrackedFile).Should().Be("preserve this file");
            form.Close();
        }
        finally
        {
            TestDirectory.Delete(directory.FullName);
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
            AppSettings.CloseProcessDialog.Value = false;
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
            AppSettings.CloseProcessDialog.Value = originalCloseProcessDialog;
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
        using InitializedTestForm owner = new();
        using FormRemoteProcess form = new(CreateCommands(Path.GetTempPath()), "version");
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.GetType().Name == "FormPuttyError")
            {
                prompts++;
                Dispatcher.UIThread.Post(() =>
                {
                    window.Owner.Should().BeSameAs(form);
                    window.ClickControl(window.FindControl<Button>(retry ? "Retry" : "Cancel")!);
                });
            }
        });
        bool originalCloseProcessDialog = AppSettings.CloseProcessDialog;
        try
        {
            AppSettings.CloseProcessDialog.Value = false;
            owner.Show();
            form.Show(owner);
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
            form.PressKey(Key.Enter, PhysicalKey.Enter);
            form.IsVisible.Should().BeFalse();
            owner.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
            AppSettings.CloseProcessDialog.Value = originalCloseProcessDialog;
            AppSettings.SshPath = originalSshPath;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRemoteProcess_should_retry_successfully_after_consent_for_the_original_host_key_wording()
    {
        CheckHostKeyFailure(
            "The server's host key is not cached in the registry.\n",
            expectRetry: true);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRemoteProcess_should_finish_without_prompting_for_plink_085_host_key_wording()
    {
        CheckHostKeyFailure(
            """
            The host key is not cached for this server:
              127.0.0.1 (port 59698)
            You have no guarantee that the server is the computer you
            think it is.
            The server's rsa2 key fingerprint is:
              ssh-rsa 2048 SHA256:Jd07zA8pwJWOacpoji8bMUNZMumOSjKlTdzPfwatFAw
            Connection abandoned.
            FATAL ERROR: Cannot confirm a host key in batch mode

            """,
            expectRetry: false);
    }

    private void CheckHostKeyFailure(string output, bool expectRetry)
    {
        const string remoteUrl = "ssh://parity@127.0.0.1:59698/repository";
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = false;
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new Border());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _serviceContainer.AddService(registry);

        int starts = 0;
        runner.When(value => value.StartCommand(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>()))
            .Do(_ =>
            {
                starts++;
                if (starts == 2)
                {
                    Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0)));
                }
            });

        using InitializedTestForm owner = new();
        using FormRemoteProcess form = new(CreateCommands(Path.GetTempPath()), "version");
        form.SetUrlTryingToConnect(remoteUrl);
        using IDisposable host = DialogTestSupport.UseNativeMessageBoxes();
        int prompts = 0;
        using IDisposable observe = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            prompts++;
            dialog.Owner.Should().BeSameAs(form);
            dialog.AnswerMessageBox(accept: true);
        });

        List<string> connections = [];
        Func<string, bool> originalConnect = FormRemoteProcess.TestAccessor.ConnectHost;
        FormRemoteProcess.TestAccessor.ConnectHost = url =>
        {
            prompts.Should().Be(1);
            connections.Add(url);
            return true;
        };

        try
        {
            owner.Show();
            form.Show(owner);
            form.Plink = true;
            runner.CommandOutputReceived += Raise.EventWith(runner, new ConsoleOutputEventArgs(output));
            runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(1));
            Stopwatch timeout = Stopwatch.StartNew();
            while (!form.GetOkButton().IsEnabled && timeout.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            form.GetOkButton().IsEnabled.Should().BeTrue();
            if (expectRetry)
            {
                prompts.Should().Be(1);
                connections.Should().Equal(remoteUrl);
                starts.Should().Be(2);
                form.ErrorOccurred().Should().BeFalse();
            }
            else
            {
                prompts.Should().Be(0);
                connections.Should().BeEmpty();
                starts.Should().Be(1);
                form.ErrorOccurred().Should().BeTrue();
                form.GetOutputString().Should().Contain("FATAL ERROR: Cannot confirm a host key in batch mode");
            }
        }
        finally
        {
            FormRemoteProcess.TestAccessor.ConnectHost = originalConnect;
            form.Close();
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [NonParallelizable]
    public void Remote_process_input_should_reject_the_host_key_and_finish_without_restarting()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = false;
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner, IDisposable>();
        runner.Control.Returns(new Border());
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
        _serviceContainer.AddService(registry);
        runner.When(value => value.KillCommandProcess()).Do(_ =>
            Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(1))));

        using InitializedTestForm owner = new();
        using FormRemoteProcess form = new(CreateCommands(Path.GetTempPath()), "version");
        using IDisposable host = DialogTestSupport.UseNativeMessageBoxes();
        int questions = 0;
        using IDisposable observe = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            questions++;
            dialog.Owner.Should().BeSameAs(form);
            dialog.AnswerMessageBox(accept: false);
        });
        owner.Show();
        form.Show(owner);
        form.Plink = true;
        runner.CommandOutputReceived += Raise.EventWith(runner,
            new ConsoleOutputEventArgs("If you trust this host, enter \"y\" to add the key to the cache.\n"));
        Stopwatch waiting = Stopwatch.StartNew();
        while (!form.GetOkButton().IsEnabled && waiting.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        questions.Should().Be(1);
        form.GetOkButton().IsEnabled.Should().BeTrue();
        runner.Received(1).StartCommand(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>());
        runner.Received(1).KillCommandProcess();
        form.ErrorOccurred().Should().BeTrue();
        form.PressKey(Key.Enter, PhysicalKey.Enter);
        form.IsVisible.Should().BeFalse();
        owner.IsVisible.Should().BeTrue();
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
        try
        {
            form.Show();

            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    public void FormProcess_Escape_should_terminate_a_running_linux_command()
    {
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

            InvokeFormStatusMethod(form, "Done", false, null);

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
    [NonParallelizable]
    public void TaskbarProgress_should_tolerate_a_Windows_desktop_without_a_taskbar()
    {
        GitUI.Compat.ITaskbarShell previousShell = GitUI.Compat.TaskbarManager.TestAccessor.Shell;
        WindowsJumpListManagerTests.RecordingTaskbarShell shell = new()
        {
            HasMainWindow = true,
            ProgressStateFailure = new ShellException("GetTaskbarList", unchecked((int)0x80004001)),
        };
        try
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = shell;

            Action clear = TaskbarProgress.Clear;
            clear.Should().NotThrow();
            shell.Calls.Should().ContainSingle().Which.Should().Be(nameof(shell.SetProgressState));

            shell.ProgressStateFailure = new ShellException("GetTaskbarList", unchecked((int)0x80004005));
            clear.Should().Throw<ShellException>();
        }
        finally
        {
            GitUI.Compat.TaskbarManager.TestAccessor.Shell = previousShell;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormProcess_should_exchange_terminal_input_and_report_all_output_before_the_exit()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = true;
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-command-dialog-");
        string executable;
        ArgumentString arguments;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                executable = Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                const string script = """
                    if ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected) { exit 19 }
                    [Console]::WriteLine("process-dialog-ready")
                    $reply = [Console]::ReadLine()
                    [Console]::WriteLine("received=$reply")
                    [Console]::Write("final-process-output")
                    exit 7
                    """;
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                arguments = $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}";
            }
            else
            {
                executable = "/bin/sh";
                string scriptFile = Path.Join(directory.FullName, "dialog test.sh");
                File.WriteAllText(scriptFile, """
                    test -t 0 && test -t 1 || exit 19
                    printf 'process-dialog-ready\n'
                    IFS= read -r reply
                    printf 'received=%s\n' "$reply"
                    printf 'final-process-output'
                    exit 7
                    """.ReplaceLineEndings("\n"));
                arguments = scriptFile.Quote();
            }

            using FormProcess form = new(CreateCommands(directory.FullName), arguments, directory.FullName, input: null, useDialogSettings: false, process: executable);
            Window owner = new();
            owner.Show();
            try
            {
                Task<GitExtensions.Shims.WinForms.DialogResult> dialog = form.ShowDialog<GitExtensions.Shims.WinForms.DialogResult>(owner);
                Dispatcher.UIThread.RunJobs();
                TerminalControl terminal = form.GetOutputPanel().GetVisualDescendants().OfType<TerminalControl>().Should().ContainSingle().Subject;
                ProcessExitedEventArgs? exit = null;
                terminal.ProcessExited += (_, args) => exit = args;
                terminal.Process.Should().BeEmpty("the process dialog owns its terminal connection");
                await WaitForCommandDialogAsync(() => terminal.IsLive && form.GetOutputString().Contains("process-dialog-ready", StringComparison.Ordinal));
                terminal.SessionId.Should().Be(1);
                terminal.IsKeyboardFocusWithin.Should().BeTrue();
                form.KeyTextInput("dialog reply");
                form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);

                await WaitForCommandDialogAsync(() => form.GetOkButton().IsEnabled && exit is not null);
                exit.Should().BeEquivalentTo(new { ExitCodeKnown = true, ExitCode = 7 });
                form.ErrorOccurred().Should().BeTrue();
                form.GetOutputString().Should().Contain($"received=dialog reply{Environment.NewLine}final-process-output");
                terminal.Terminal.GetVisibleLines().Should().Contain(line => line.Contains("final-process-output", StringComparison.Ordinal));
                form.Close();
                await dialog;
            }
            finally
            {
                form.Close();
                owner.Close();
            }
        }
        finally
        {
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    [TestCase("disabled")]
    [TestCase("plain text")]
    [TestCase("no PTY")]
    [NonParallelizable]
    public async Task FormProcess_should_use_redirected_output_for_the_plain_text_routes(string mode)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = mode != "disabled";
        AppSettings.ConsoleEmulatorName.Value = mode == "plain text" ? "PlainText" : "ConEmu";
        if (mode == "no PTY")
        {
            IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
            registry.CreateCommandController().Returns(new EmbeddedConsoleCommandRunner(
                new ConsoleEmulatorSettings(Theme: null, Font: null),
                (_, _) => Task.FromException<IPtyConnection>(new PlatformNotSupportedException("The test PTY is unavailable."))));
            _serviceContainer.RemoveService(typeof(IConsoleEmulatorsRegistry));
            _serviceContainer.AddService(registry);
        }

        string workDir = Path.GetTempPath();
        using FormProcess form = new(CreateCommands(workDir), "version", workDir, input: null, useDialogSettings: false);
        try
        {
            form.Show();
            await WaitForCommandDialogAsync(() => form.GetOkButton().IsEnabled);
            form.ErrorOccurred().Should().BeFalse();
            form.GetOutputString().Should().Contain("git version");
            form.GetOutputPanel().GetVisualDescendants().OfType<TerminalControl>().Should().BeEmpty();
            TextEditor output = form.GetOutputPanel().GetVisualDescendants().OfType<TextEditor>()
                .Should().ContainSingle(control => control.Name == "ConsoleOutput").Subject;
            output.Text.Should().Contain("git version").And.Contain("Done");
            form.GetOutputPanel().GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsVisible && text.Text == "A pseudoterminal is not available. Using the plain-text console.")
                .Should().Be(mode == "no PTY");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public async Task FormProcess_should_honor_the_Flatpak_terminal_setting(bool useHost)
    {
        string? fixture = Environment.GetEnvironmentVariable("GITEXTENSIONS_FLATPAK_PTY_TEST_ROOT");
        if (!AppPlatform.IsFlatpak || string.IsNullOrEmpty(fixture))
        {
            Assert.Ignore("The installed Flatpak PTY fixture supplies an isolated host bus and PATH.");
        }

        bool denied = Environment.GetEnvironmentVariable("GITEXTENSIONS_FLATPAK_PTY_DENIED") == "1";
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = true;
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        FlatpakShellSettings.UseHostShell.Value = useHost;

        string script = Path.Combine(fixture, "command dialog test.sh");
        await File.WriteAllTextAsync(script, """
            test -t 0 && test -t 1 && test -t 2 || exit 20
            if test -e /.flatpak-info; then echo sandbox-pty; else echo host-pty; fi
            printf '%s\n' "$GITEXTENSIONS_COMMAND_DIALOG_TEST"
            printf 'argv=<%s><%s><%s>\n' "$1" "$2" "$3"
            exit 6
            """.ReplaceLineEndings("\n"));
        ArgumentString arguments = $$"""
            {{script.Quote()}} "quote \"inside\"" "" "backslash\\"
            """;
        using FormProcess form = new(CreateCommands(fixture), arguments, fixture, input: null, useDialogSettings: false, process: "/bin/sh");
        const string environment = "dialog value with spaces, \"quotes\" and é";
        form.ProcessEnvVariables.Add("GITEXTENSIONS_COMMAND_DIALOG_TEST", environment);
        try
        {
            form.Show();
            await WaitForCommandDialogAsync(() => form.GetOkButton().IsEnabled);
            form.ErrorOccurred().Should().BeTrue();
            form.GetOutputString().Should().Contain(useHost && !denied ? "host-pty\n" : "sandbox-pty\n");
            form.GetOutputString().Should().Contain(environment);
            form.GetOutputString().Should().Contain("argv=<quote \"inside\"><><backslash\\>");
            form.GetOutputPanel().GetVisualDescendants().OfType<TerminalControl>().Should().ContainSingle();
            form.GetOutputPanel().GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsVisible && text.Text == "The host terminal is unavailable. Running the command inside Flatpak.")
                .Should().Be(useHost && denied);
        }
        finally
        {
            form.Close();
            File.Delete(script);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormProcess_should_abort_a_running_terminal_command()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = true;
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-command-abort-");
        try
        {
            string executable = OperatingSystem.IsWindows()
                ? Path.Join(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
                : "/bin/sh";
            ArgumentString arguments;
            if (OperatingSystem.IsWindows())
            {
                const string script = "[Console]::WriteLine('terminal-live'); Start-Sleep -Seconds 90";
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                arguments = $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}";
            }
            else
            {
                arguments = """-c "echo terminal-live; exec sleep 90" """;
            }

            using FormProcess form = new(CreateCommands(directory.FullName), arguments, directory.FullName, input: null, useDialogSettings: false, process: executable);
            try
            {
                form.Show();
                await WaitForCommandDialogAsync(() => form.GetOutputString().Contains("terminal-live", StringComparison.Ordinal));
                TerminalControl terminal = form.GetOutputPanel().GetVisualDescendants().OfType<TerminalControl>().Should().ContainSingle().Subject;
                terminal.IsLive.Should().BeTrue();
                int pid = terminal.Pid;

                Button abort = form.GetAbortButton();
                abort.Focus().Should().BeTrue();
                form.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: null);
                form.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: null);

                await WaitForCommandDialogAsync(() => ProcessTestHelper.HasExited(pid));
                form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.Abort);
                form.ErrorOccurred().Should().BeTrue();
                form.GetOutputString().Should().StartWith("terminal-live").And.EndWith("Aborted");
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    public void Redirected_runner_should_reject_a_restart_from_its_disposal_exit_event()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowGitCommandLine.Value = false;
        using PlainTextConsoleCommandRunner runner = new();
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-redirected-dispose-");
        const string arguments = "hash-object --stdin";
        try
        {
            int exitCount = 0;
            runner.CommandProcessExited += (_, args) =>
            {
                args.ExitCode.Should().Be(-1);
                Action restart = () => runner.StartCommand(AppSettings.GitCommand, arguments, directory.FullName, []);
                restart.Should().Throw<ObjectDisposedException>();
                exitCount++;
            };

            runner.StartCommand(AppSettings.GitCommand, arguments, directory.FullName, []);
            runner.Dispose();
            runner.Dispose();

            exitCount.Should().Be(1);
        }
        finally
        {
            runner.Dispose();
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    public async Task Redirected_runner_should_keep_a_replacement_command_after_an_earlier_process_exits()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowGitCommandLine.Value = false;
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-redirected-replace-");
        using PlainTextConsoleCommandRunner runner = new();
        ConcurrentQueue<int> exits = new();
        ConcurrentQueue<string> output = new();
        runner.CommandProcessExited += (_, args) => exits.Enqueue(args.ExitCode);
        runner.CommandOutputReceived += (_, args) => output.Enqueue(args.Text);
        const string script = """
            wait_for_file () {
                attempts=0
                until test -f "$1" || test "$attempts" -ge 300; do
                    attempts=$((attempts + 1))
                    sleep 0.02
                done
            }
            if test "$1" = first; then
                (
                    : > first-ready
                    wait_for_file first-release
                    printf 'old-output-after-replace\n'
                    : > first-done
                ) &
                exit 7
            fi
            : > second-ready
            wait_for_file second-release
            printf 'replacement-output\n'
            exit 19
            """;
        File.WriteAllText(Path.Join(directory.FullName, "retained-output.sh"), script.ReplaceLineEndings("\n"));
        string firstArguments = $"-c {"alias.geprocess=!sh retained-output.sh first".Quote()} geprocess";
        string secondArguments = $"-c {"alias.geprocess=!sh retained-output.sh second".Quote()} geprocess";
        try
        {
            runner.StartCommand(AppSettings.GitCommand, firstArguments, directory.FullName, []);
            int firstPid = CommandLog.Commands.Single(entry => entry.Arguments == firstArguments).ProcessId!.Value;
            await WaitForCommandDialogAsync(() => MarkerExists("first-ready") && ProcessTestHelper.HasExited(firstPid));
            runner.StartCommand(AppSettings.GitCommand, secondArguments, directory.FullName, []);
            int secondPid = CommandLog.Commands.Single(entry => entry.Arguments == secondArguments).ProcessId!.Value;
            await WaitForCommandDialogAsync(() => MarkerExists("second-ready"));
            Release("first-release");
            await WaitForCommandDialogAsync(() => MarkerExists("first-done"));
            Release("second-release");
            await WaitForCommandDialogAsync(() => ProcessTestHelper.HasExited(secondPid) && exits.Count >= 2);

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            exits.Should().Equal(-1, 19);
            output.Should().Contain(line => line.Contains("replacement-output", StringComparison.Ordinal));
            output.Should().NotContain(line => line.Contains("old-output-after-replace", StringComparison.Ordinal));
        }
        finally
        {
            Release("first-release");
            Release("second-release");
            runner.KillCommandProcess();
            TestDirectory.Delete(directory.FullName);
        }

        bool MarkerExists(string name) => File.Exists(Path.Join(directory.FullName, name));
        void Release(string name) => File.WriteAllText(Path.Join(directory.FullName, name), string.Empty);
    }

    private static async Task WaitForCommandDialogAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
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
