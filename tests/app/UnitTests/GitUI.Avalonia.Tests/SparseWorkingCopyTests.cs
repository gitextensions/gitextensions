using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SparseWorkingCopyTests
{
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
