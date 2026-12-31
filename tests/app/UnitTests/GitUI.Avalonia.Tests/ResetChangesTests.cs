using System.ComponentModel.Design;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.LeftPanel;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ResetChangesTests
{
    [AvaloniaTest]
    public void FormResetChanges_should_construct()
    {
        using FormResetChanges form = new();
        form.SelectedAction.Should().Be(FormResetChanges.ActionEnum.Cancel, "closing the dialog must not reset anything");
    }

    [AvaloniaTest]
    public void Reset_confirmation_should_limit_the_message_to_the_current_screen()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: false, confirmationMessage: "First\nSecond");

        form.cbDeleteNewFilesAndDirectories.Classes.Should().Contain("gitextensions-native-disabled-caption");
        form.txtMessage.Classes.Should().Contain("gitextensions-native-readonly-surface");
        form.txtMessage.Text.Should().Be($"First{Environment.NewLine}Second");
        if ((form.Screens.ScreenFromWindow(form) ?? form.Screens.Primary) is { } screen)
        {
            form.MaxWidth.Should().Be(screen.WorkingArea.Width / screen.Scaling * 3 / 4);
            form.MaxHeight.Should().Be(screen.WorkingArea.Height / screen.Scaling * 3 / 4);
        }
    }

    [AvaloniaTest]
    public void FormResetChanges_should_force_deleting_new_files_when_only_new_files_are_selected()
    {
        using FormResetChanges form = new(hasExistingFiles: false, hasNewFiles: true);

        form.cbDeleteNewFilesAndDirectories.IsChecked.Should().BeTrue();
        form.cbDeleteNewFilesAndDirectories.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormResetChanges_should_forbid_deleting_new_files_when_none_are_selected()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: false);

        form.cbDeleteNewFilesAndDirectories.IsChecked.Should().BeFalse();
        form.cbDeleteNewFilesAndDirectories.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormResetChanges_should_offer_deleting_new_files_for_a_mixed_selection()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true);

        form.cbDeleteNewFilesAndDirectories.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormResetChanges_should_show_the_confirmation_message()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true, confirmationMessage: "Reset 3 files?");

        form.txtMessage.Text.Should().Be("Reset 3 files?");
    }

    // Like the WinForms original, a long message grows the dialog, but never below its
    // designed size and never past three quarters of the screen.
    [AvaloniaTest]
    public void FormResetChanges_should_grow_to_fit_a_long_message_within_bounds()
    {
        string longMessage = string.Join(Environment.NewLine, Enumerable.Range(0, 200).Select(i => $"path/to/some/file{i}.cs"));
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true, confirmationMessage: longMessage);
        form.Show();

        form.MinWidth.Should().Be(460);
        form.MinHeight.Should().Be(121);
        form.Bounds.Height.Should().BeGreaterThan(121, "the dialog must grow to show the message");
        form.Bounds.Height.Should().BeLessThanOrEqualTo(form.MaxHeight, "growth stops at three quarters of the screen");
        form.Close();
    }

    [AvaloniaTest]
    public void FormResetChanges_should_keep_its_designed_size_without_a_message()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true);
        form.Show();

        form.Width.Should().Be(460);
        form.Height.Should().Be(121);
        form.Close();
    }

    [AvaloniaTest]
    [TestCase(true, FormResetChanges.ActionEnum.ResetAndDelete)]
    [TestCase(false, FormResetChanges.ActionEnum.Reset)]
    public void FormResetChanges_reset_should_report_whether_new_files_are_deleted(bool deleteNewFiles, FormResetChanges.ActionEnum expected)
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true);
        form.cbDeleteNewFilesAndDirectories.IsChecked = deleteNewFiles;

        RaiseClick(form.btnReset);

        form.SelectedAction.Should().Be(expected);
    }

    [AvaloniaTest]
    public void FormResetChanges_cancel_should_report_cancel()
    {
        using FormResetChanges form = new(hasExistingFiles: true, hasNewFiles: true);
        form.cbDeleteNewFilesAndDirectories.IsChecked = true;

        RaiseClick(form.btnCancel);

        form.SelectedAction.Should().Be(FormResetChanges.ActionEnum.Cancel);
    }

    [AvaloniaTest]
    [TestCase(false, FormResetChanges.ActionEnum.Reset)]
    [TestCase(true, FormResetChanges.ActionEnum.ResetAndDelete)]
    public void FormResetChanges_should_return_the_action_chosen_in_the_owned_dialog(bool deleteNewFiles, FormResetChanges.ActionEnum expected)
    {
        using OwnerForm owner = new();
        owner.Show();
        using IDisposable observe = Window.WindowOpenedEvent.AddClassHandler<FormResetChanges>((reset, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                reset.cbDeleteNewFilesAndDirectories.IsChecked = deleteNewFiles;
                RaiseClick(reset.btnReset);
            }));

        FormResetChanges.ShowResetDialog(owner, hasExistingFiles: true, hasNewFiles: true).Should().Be(expected);
        owner.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormResetChanges_should_discard_an_accepted_reply_when_its_native_owner_closes()
    {
        using OwnerForm owner = new();
        owner.Show();
        FormResetChanges? confirmation = null;
        using IDisposable observe = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormResetChanges reset)
            {
                confirmation = reset;
                Dispatcher.UIThread.Post(() =>
                {
                    RaiseClick(reset.btnReset);
                    owner.Close();
                });
            }
        });

        FormResetChanges.ShowResetDialog(owner, hasExistingFiles: true, hasNewFiles: true)
            .Should().Be(FormResetChanges.ActionEnum.Cancel);

        confirmation.Should().NotBeNull();
        confirmation!.SelectedAction.Should().Be(FormResetChanges.ActionEnum.Reset);
        owner.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase("move selection")]
    [TestCase("switch repository")]
    [TestCase("close")]
    public void FileStatusList_reset_should_keep_the_reviewed_submodule_and_repository(string action)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using GitModuleTestHelper first = new("status-submodule-reset-first");
        using GitModuleTestHelper second = new("status-submodule-reset-second");
        string firstFile = PrepareWorkTree(first);
        string secondFile = PrepareWorkTree(second);

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(first.Module.WorkingDir);
        module.GetSubmodule("first").Returns(first.Module);
        module.GetSubmodule("second").Returns(second.Module);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommands otherCommands = Substitute.For<IGitUICommands>();
        otherCommands.Module.Returns(second.Module);
        ResourceManager.IHotkeySettingsLoader hotkeys = Substitute.For<ResourceManager.IHotkeySettingsLoader>();
        commands.GetService(typeof(ResourceManager.IHotkeySettingsLoader)).Returns(hotkeys);
        otherCommands.GetService(typeof(ResourceManager.IHotkeySettingsLoader)).Returns(hotkeys);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);

        using FileStatusList control = new() { GroupByRevision = false, UICommandsSource = source };
        using OwnerForm owner = new() { Content = control };
        owner.Show();
        GitItemStatus[] statuses =
        [
            new("first") { IsSubmodule = true, IsTracked = true },
            new("second") { IsSubmodule = true, IsTracked = true },
        ];
        control.SetDiffs(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), statuses);
        control.SelectFileOrFolder(RelativePath.From("first")).Should().BeTrue();
        MenuItem resetSubmodule = control.FindControl<MenuItem>("tsmiResetSubmoduleChanges")!;
        int confirmations = 0;
        using IDisposable observe = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormResetChanges reset)
            {
                return;
            }

            confirmations++;
            Dispatcher.UIThread.Post(() =>
            {
                if (action == "switch repository")
                {
                    source.UICommands.Returns(otherCommands);
                }
                else if (action == "move selection")
                {
                    control.SelectFileOrFolder(RelativePath.From("second")).Should().BeTrue();
                }

                RaiseClick(reset.btnReset);
                if (action == "close")
                {
                    owner.Close();
                }
            });
        });

        resetSubmodule.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        confirmations.Should().Be(1);
        File.ReadAllText(firstFile).Should().Be(action == "move selection" ? "committed" : "edited");
        File.ReadAllText(secondFile).Should().Be("edited");
        owner.Close();
    }

    [AvaloniaTest]
    [TestCase("refresh node")]
    [TestCase("switch repository")]
    public void SubmoduleTree_reset_should_keep_the_reviewed_checkout(string action)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using GitModuleTestHelper first = new("tree-submodule-reset-first");
        using GitModuleTestHelper second = new("tree-submodule-reset-second");
        string firstFile = PrepareWorkTree(first);
        string secondFile = PrepareWorkTree(second);

        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(first.Module);
        commands.GetService(typeof(IGitExecutorProvider)).Returns(services.GetRequiredService<IGitExecutorProvider>());
        IGitUICommands replacement = Substitute.For<IGitUICommands>();
        replacement.Module.Returns(second.Module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using SubmoduleTree tree = new(new TreeViewItem(), source);
        SubmoduleNode node = new(tree, new SubmoduleInfo("first", first.Module.WorkingDir, bold: false),
                                 isCurrent: false, gitStatus: null, localPath: "first", superPath: first.Module.WorkingDir);
        using OwnerForm owner = new();
        owner.Show();
        int confirmations = 0;
        using IDisposable observe = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormResetChanges reset)
            {
                return;
            }

            confirmations++;
            Dispatcher.UIThread.Post(() =>
            {
                if (action == "switch repository")
                {
                    source.UICommands.Returns(replacement);
                }
                else
                {
                    node.Info = new SubmoduleInfo("second", second.Module.WorkingDir, bold: false);
                }

                RaiseClick(reset.btnReset);
            });
        });

        tree.ResetSubmodule(owner, node);

        confirmations.Should().Be(1);
        File.ReadAllText(firstFile).Should().Be(action == "refresh node" ? "committed" : "edited");
        File.ReadAllText(secondFile).Should().Be("edited");
        owner.Close();
    }

    private static string PrepareWorkTree(GitModuleTestHelper repository)
    {
        string file = repository.CreateRepoFile("tracked.txt", "committed");
        repository.Module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
        repository.Module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
        File.WriteAllText(file, "edited");
        return file;
    }

    private static void RaiseClick(Avalonia.Controls.Button button)
        => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    private sealed class OwnerForm : GitExtensionsForm
    {
        public OwnerForm()
        {
            InitializeComplete();
        }
    }
}
