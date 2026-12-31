using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SparseWorkingCopyTests
{
    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(WinFormsShims.DialogResult.Yes)]
    [TestCase(WinFormsShims.DialogResult.No)]
    [TestCase(WinFormsShims.DialogResult.Cancel)]
    public void Sparse_working_copy_should_follow_one_unsaved_close_response(WinFormsShims.DialogResult response)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("sparse-reentrant-close");
        GitModule module = repository.Module;
        module.SetSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout, "true");
        string rulesPath = Path.Join(module.ResolveGitInternalPath("info"), "sparse-checkout");
        const string original = "/original/\n";
        const string draft = "/draft/\n";
        File.WriteAllText(rulesPath, original, GitModule.SystemEncoding);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormSparseWorkingCopy form = new(commands);
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        int prompts = 0;
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            if (++prompts > 1)
            {
                dialog.AnswerMessageBox(accept: false);
                return;
            }

            form.ClickControl(form.AcceptButton!);
            form.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, keySymbol: null);
            form.Close();
            if (response == WinFormsShims.DialogResult.Cancel)
            {
                dialog.Close();
            }
            else
            {
                dialog.AnswerMessageBox(response == WinFormsShims.DialogResult.Yes);
            }
        });
        bool openAfterFirstAnswer = false;
        WinFormsShims.DialogResult resultAfterFirstAnswer = WinFormsShims.DialogResult.None;
        string? rulesAfterFirstAnswer = null;
        string? retainedDraft = null;
        Exception? failure = null;
        form.Opened += (_, _) => Dispatcher.UIThread.Post(() => _ = DriveCloseDialogAsync());
        try
        {
            form.ShowDialog(owner: null).Should().Be(WinFormsShims.DialogResult.Cancel);
            failure.Should().BeNull();
            bool canceled = response == WinFormsShims.DialogResult.Cancel;
            openAfterFirstAnswer.Should().Be(canceled);
            resultAfterFirstAnswer.Should().Be(canceled ? WinFormsShims.DialogResult.None : WinFormsShims.DialogResult.Cancel);
            rulesAfterFirstAnswer.Should().Be(response == WinFormsShims.DialogResult.Yes ? draft : original);
            retainedDraft.Should().Be(draft);
            prompts.Should().Be(canceled ? 2 : 1);
        }
        finally
        {
            hostField.SetValue(null, previousHost);
        }

        return;

        async Task DriveCloseDialogAsync()
        {
            try
            {
                FileViewer editor = form.GetVisualDescendants().OfType<FileViewer>().Single();
                TaskCompletionSource textLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler onTextLoaded = (_, _) => textLoaded.TrySetResult();
                editor.TextLoaded += onTextLoaded;
                try
                {
                    if (editor.GetText() != original)
                    {
                        await textLoaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    }
                }
                finally
                {
                    editor.TextLoaded -= onTextLoaded;
                }

                editor.GetText().Should().Be(original);
                form.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = false;
                editor.TextEditor.Text = draft;
                form.ClickControl(form.CancelButton!);
                openAfterFirstAnswer = form.IsVisible;
                resultAfterFirstAnswer = form.DialogResult;
                rulesAfterFirstAnswer = File.ReadAllText(rulesPath, GitModule.SystemEncoding);
                retainedDraft = editor.GetText();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.CancelButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Sparse_working_copy_refresh_should_open_its_real_Git_process_from_the_settings_window()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = false;
        using GitModuleTestHelper repository = new("sparse-refresh-owner");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        GitUICommands commands = new(services, module);
        using FormSparseWorkingCopy form = new(commands);
        List<FormRemoteProcess> processes = [];
        bool ownedBySettings = false;
        bool settingsVisible = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormRemoteProcess>((process, _) =>
        {
            processes.Add(process);
            Dispatcher.UIThread.Post(() =>
            {
                settingsVisible = form.IsVisible;
                ownedBySettings = ReferenceEquals(process.Owner, form) || form.OwnedWindows.Contains(process);
            });
        });
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (processes.LastOrDefault() is { IsVisible: true } process)
            {
                Button ok = process.FindControl<Button>("Ok")!;
                if (ok.IsEnabled)
                {
                    ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    process.Close();
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));
        form.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            form.AcceptButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

        form.ShowDialog(owner: null).Should().Be(WinFormsShims.DialogResult.OK);

        processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
        settingsVisible.Should().BeTrue();
        ownedBySettings.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Save_should_retain_the_rules_and_retry_after_a_write_error(bool useKeyboard, bool lockConfiguration)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("sparse-rules-retry");
        GitModule module = repository.Module;
        string sparseKey = FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout;
        if (useKeyboard)
        {
            module.SetSetting(sparseKey, "false");
        }

        string rulesPath = Path.Join(module.ResolveGitInternalPath("info"), "sparse-checkout");
        string configLock = module.ResolveGitInternalPath("config.lock");
        if (lockConfiguration)
        {
            File.WriteAllText(configLock, string.Empty);
        }
        else
        {
            Directory.CreateDirectory(rulesPath);
        }

        const string draft = "/src/\n";
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        using FormSparseWorkingCopy form = new(commands);
        FieldInfo messageBoxHostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousMessageBoxHost = messageBoxHostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messageBoxHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messageBoxHost.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            WinFormsShims.MessageBoxButtons.YesNoCancel, Arg.Any<WinFormsShims.MessageBoxIcon>(),
            Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(WinFormsShims.DialogResult.No);
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;
        bool stayedOpen = false;
        bool prematureRulesFile = false;
        string? settingBeforeRetry = null;
        string? retainedDraft = null;
        Exception? error = null;
        form.Opened += (_, _) => Dispatcher.UIThread.Post(DriveDialog);
        try
        {
            WinFormsShims.DialogResult result = form.ShowDialog(owner: null);
            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            error.Should().BeNull();
            result.Should().Be(WinFormsShims.DialogResult.OK);
            stayedOpen.Should().BeTrue();
            retainedDraft.Should().Be(draft);
            settingBeforeRetry.Should().Be(useKeyboard ? "false" : null);
            prematureRulesFile.Should().BeFalse();
            module.GetEffectiveSetting(sparseKey).Should().Be("true");
            File.Exists(rulesPath).Should().BeTrue();
            if (File.Exists(rulesPath))
            {
                File.ReadAllText(rulesPath, GitModule.SystemEncoding).Should().Be(draft);
            }

            messageBoxHost.Received(1).Show(form,
                Arg.Is<string?>(message => message != null && message.Contains("Could not save", StringComparison.Ordinal)),
                Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
        }
        finally
        {
            messageBoxHostField.SetValue(null, previousMessageBoxHost);
        }

        void DriveDialog()
        {
            try
            {
                form.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Content is string text && text == "_Enable")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                form.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = false;
                FileViewer editor = form.GetVisualDescendants().OfType<FileViewer>().Single();
                editor.TextEditor.Text = draft;
                if (useKeyboard)
                {
                    form.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, keySymbol: null);
                }
                else
                {
                    form.AcceptButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                stayedOpen = form.IsVisible;
                settingBeforeRetry = module.GetSettings(sparseKey).LastOrDefault();
                retainedDraft = editor.GetText();
                prematureRulesFile = File.Exists(rulesPath);
                if (stayedOpen)
                {
                    if (lockConfiguration)
                    {
                        File.Delete(configLock);
                    }
                    else
                    {
                        Directory.Delete(rulesPath);
                    }

                    form.AcceptButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.DialogResult = WinFormsShims.DialogResult.Cancel;
                }
            }
        }
    }
}
