using System.Reflection;
using Avalonia;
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
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class BranchOperationsTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_should_construct_with_the_original_controls()
    {
        FormDeleteRemoteBranch form = new();
        BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();

        accessor.Delete.Should().NotBeNull();
        accessor.DeleteRemote.Should().NotBeNull();
        accessor.DeleteLocalTrackingBranch.Should().NotBeNull();
        accessor.Branches.Should().NotBeNull();

        // Delete is disabled until the remote checkbox is set, mirroring the original.
        accessor.Delete.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_should_emit_its_translation_keys()
    {
        FormDeleteRemoteBranch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormDeleteRemoteBranch), "$this", "Text", "Delete branch");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteRemoteBranch), "Delete", "Text", "&Delete");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteRemoteBranch), "labelSelectBranches", "Text", "Select &branches");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteRemoteBranch), "DeleteRemote", "Text", "Delete branch(es) from &remote repository");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteRemoteBranch), "DeleteLocalTrackingBranch", "Text", "Delete &local tracking branch (if available)");
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_delete_button_follows_the_remote_checkbox()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.Combine(Path.GetTempPath(), "ge-delete-remote"));
        module.GetMergedRemoteBranches().Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormDeleteRemoteBranch form = new(commands, string.Empty);
        BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();

        accessor.Delete.IsEnabled.Should().BeFalse();

        accessor.DeleteRemote.IsChecked = true;
        accessor.Delete.IsEnabled.Should().BeTrue();

        accessor.DeleteRemote.IsChecked = false;
        accessor.Delete.IsEnabled.Should().BeFalse();

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_should_focus_and_select_the_default_branch_without_enabling_delete()
    {
        IGitRef remote = Substitute.For<IGitRef>();
        remote.Name.Returns("origin/display/release");
        remote.CompleteName.Returns("refs/remotes/origin/display/release");
        remote.IsRemote.Returns(true);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetMergedRemoteBranches().Returns([]);
        module.GetRemoteNames().Returns(["origin"]);
        module.GetRefs(RefsFilter.Remotes).Returns([remote]);
        module.GetRefs(RefsFilter.Heads).Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormDeleteRemoteBranch form = new(commands, remote.Name);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            BranchComboBox selector = form.FindControl<BranchComboBox>("Branches")!;
            ComboBox combo = selector.FindControl<ComboBox>("branches")!;
            TextBox edit = combo.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_EditableTextBox");
            form.FindControl<Button>("Delete")!.IsEnabled.Should().BeFalse();
            edit.Text.Should().Be(remote.Name);
            edit.IsFocused.Should().BeTrue();
            edit.SelectedText.Should().Be(remote.Name);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_should_show_local_tracking_candidates_for_the_selected_remote()
    {
        IGitRef remote = Substitute.For<IGitRef>();
        remote.Name.Returns("origin/feature/delete-me");
        remote.IsRemote.Returns(true);
        IGitRef local = Substitute.For<IGitRef>();
        local.LocalName.Returns("tracking-delete");
        local.IsTrackingRemote(remote).Returns(true);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetMergedRemoteBranches().Returns([]);
        module.GetRefs(RefsFilter.Remotes).Returns([remote]);
        module.GetRefs(RefsFilter.Heads).Returns([local]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormDeleteRemoteBranch form = new(commands, remote.Name);
        BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();

        accessor.Load();

        accessor.DeleteLocalTrackingBranch.IsEnabled.Should().BeTrue();
        accessor.TrackingCandidateText.Should().Be(
            "Local tracking branche(s) candidate to deletion:" + Environment.NewLine + " - tracking-delete");
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("confirmed", true)]
    [TestCase("confirmed", false)]
    [TestCase("closed", true)]
    [TestCase("declined", true)]
    public void FormDeleteRemoteBranch_should_keep_the_approved_remote_and_tracking_candidates(string outcome, bool deleteTracking)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.GetRemoteNames().Returns(["origin"]);
        IGitRef reviewed = new GitRef(module, ObjectId.Random(), "refs/remotes/origin/reviewed", "origin");
        IGitRef other = new GitRef(module, ObjectId.Random(), "refs/remotes/origin/other", "origin");
        module.GetRefs(RefsFilter.Remotes).Returns([reviewed, other]);
        module.GetMergedRemoteBranches().Returns([]);
        IGitRef originalTracking = TrackingRef("local-review");
        IGitRef addedTracking = TrackingRef("added-during-confirmation");
        IReadOnlyList<IGitRef> tracking = [originalTracking];
        module.GetRefs(RefsFilter.Heads).Returns(_ => tracking);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormDeleteRemoteBranch>()).Returns(true);
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        UserControl console = new();
        runner.Control.Returns(console);
        registry.CreateCommandController().Returns(runner);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);
        runner.WhenForAnyArgs(value => value.StartCommand(default!, default!, default!, default!)).Do(_ =>
            Dispatcher.UIThread.Post(() =>
            {
                FormRemoteProcess process = (FormRemoteProcess)TopLevel.GetTopLevel(console)!;
                runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0));
                if (process.IsVisible)
                {
                    process.Close();
                }
            }));

        using FormDeleteRemoteBranch form = new(commands, reviewed.Name);
        BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? originalHost = hostField.GetValue(null);
        int confirmations = 0;
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            confirmations++;
            form.ClickControl(accessor.DeleteLocalTrackingBranch);
            form.ClickControl(accessor.Delete);
            tracking = [originalTracking, addedTracking];
            dialog.AnswerMessageBox(outcome != "declined");
            if (outcome == "closed")
            {
                form.Close();
            }
        });

        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        try
        {
            form.Show();
            accessor.Branches.GetSelectedBranches().Should().Equal(reviewed);
            accessor.DeleteRemote.IsChecked = true;
            accessor.DeleteLocalTrackingBranch.IsEnabled.Should().BeTrue();
            accessor.DeleteLocalTrackingBranch.IsChecked = deleteTracking;
            Dispatcher.UIThread.RunJobs();

            form.ClickControl(accessor.Delete);

            confirmations.Should().Be(1);
            accessor.DeleteLocalTrackingBranch.IsChecked.Should().Be(deleteTracking);
            bool confirmed = outcome == "confirmed";
            string expected = $"push --force-with-lease=refs/heads/reviewed:{reviewed.ObjectId} \"origin\" :refs/heads/reviewed";
            runner.Received(confirmed ? 1 : 0).StartCommand(
                Arg.Any<string>(), expected, module.WorkingDir, Arg.Any<Dictionary<string, string>>());
            runner.DidNotReceive().StartCommand(
                Arg.Any<string>(), Arg.Is<string>(command => command.EndsWith(":refs/heads/other", StringComparison.Ordinal)), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>());
            scripts.Received(confirmed ? 1 : 0).RunEventScripts(ScriptEvent.AfterPush, form);
            if (confirmed && deleteTracking)
            {
                commands.Received(1).StartDeleteBranchDialog(form, Arg.Is<IEnumerable<string>>(names => names.SequenceEqual(new[] { "local-review" })));
            }
            else
            {
                commands.DidNotReceive().StartDeleteBranchDialog(form, Arg.Any<IEnumerable<string>>());
            }

            form.IsVisible.Should().Be(outcome == "declined");
        }
        finally
        {
            hostField.SetValue(null, originalHost);
            form.Close();
        }

        IGitRef TrackingRef(string name)
        {
            IGitRef trackingRef = Substitute.For<IGitRef>();
            trackingRef.LocalName.Returns(name);
            trackingRef.IsTrackingRemote(reviewed).Returns(true);
            return trackingRef;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true, 1)]
    [TestCase(false, 1)]
    [TestCase(true, 0)]
    [TestCase(true, null)]
    public void FormDeleteRemoteBranch_should_offer_local_tracking_only_for_successful_remote_groups(bool firstHasTracking, int? secondExitCode)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        IGitRef firstRemote = RemoteRef("a-good");
        IGitRef secondRemote = RemoteRef("z-other");
        IGitRef firstLocal = TrackingRef("first-tracking", firstRemote);
        IGitRef secondLocal = TrackingRef("second-tracking", secondRemote);

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        string[] mergedBranches = [firstRemote.CompleteName, secondRemote.CompleteName];
        module.GetMergedRemoteBranches().Returns(mergedBranches);
        module.GetRefs(RefsFilter.Remotes).Returns([firstRemote, secondRemote]);
        module.GetRefs(RefsFilter.Heads).Returns(firstHasTracking ? [firstLocal, secondLocal] : [secondLocal]);

        List<FormRemoteProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormRemoteProcess process)
            {
                processes.Add(process);
            }
        });
        List<string> gitCommands = [];
        bool escapeClosed = false;
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        IConsoleCommandRunner firstRunner = CreateRunner(0);
        IConsoleCommandRunner secondRunner = CreateRunner(secondExitCode);
        registry.CreateCommandController().Returns(firstRunner, secondRunner);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormDeleteRemoteBranch>()).Returns(true);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        List<string[]> offered = [];
        commands.StartDeleteBranchDialog(Arg.Any<GitExtensions.Shims.WinForms.IWin32Window>(), Arg.Do<IEnumerable<string>>(names => offered.Add([.. names])))
            .Returns(true);

        using FormDeleteRemoteBranch form = new(commands, string.Empty);
        BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();
        try
        {
            form.Show();
            accessor.Branches.SetSelectedText($"{firstRemote.Name} {secondRemote.Name}");
            accessor.Branches.GetSelectedBranches().Should().Equal(firstRemote, secondRemote);
            accessor.DeleteRemote.IsChecked = true;
            accessor.DeleteLocalTrackingBranch.IsEnabled.Should().BeTrue();
            accessor.DeleteLocalTrackingBranch.IsChecked = true;

            accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            if (secondExitCode is null)
            {
                escapeClosed.Should().BeTrue("Escape should close the active remote process before it exits");
            }

            gitCommands.Should().HaveCount(2);
            gitCommands[0].Should().StartWith("push ").And.Contain("a-good");
            gitCommands[1].Should().StartWith("push ").And.Contain("z-other");
            List<string[]> expected = [];
            if (firstHasTracking)
            {
                expected.Add([firstLocal.LocalName]);
            }

            if (secondExitCode == 0)
            {
                expected.Add([secondLocal.LocalName]);
            }

            offered.Should().BeEquivalentTo(expected, options => options.WithStrictOrdering());
            scripts.Received(secondExitCode == 0 ? 2 : 1).RunEventScripts(ScriptEvent.AfterPush, form);
        }
        finally
        {
            foreach (FormRemoteProcess process in processes)
            {
                process.Close();
            }

            form.Close();
        }

        IConsoleCommandRunner CreateRunner(int? exitCode)
        {
            IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
            runner.Control.Returns(new UserControl());
            runner.WhenForAnyArgs(console => console.StartCommand(default!, default!, default!, default!)).Do(call =>
            {
                gitCommands.Add(call.ArgAt<string>(1));
                Dispatcher.UIThread.Post(() =>
                {
                    if (exitCode is not int completedExitCode)
                    {
                        FormRemoteProcess process = processes.Last();
                        process.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                        escapeClosed = !process.IsVisible;
                        if (!escapeClosed)
                        {
                            process.Close();
                        }

                        return;
                    }

                    runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(completedExitCode));
                    if (completedExitCode != 0)
                    {
                        Dispatcher.UIThread.Post(() => processes.Last().Close(), DispatcherPriority.ApplicationIdle);
                    }
                });
            });
            return runner;
        }

        static IGitRef RemoteRef(string remote)
        {
            IGitRef reference = Substitute.For<IGitRef>();
            reference.Name.Returns($"{remote}/feature");
            reference.CompleteName.Returns($"refs/remotes/{remote}/feature");
            reference.LocalName.Returns("feature");
            reference.Remote.Returns(remote);
            reference.IsRemote.Returns(true);
            return reference;
        }

        static IGitRef TrackingRef(string name, IGitRef remote)
        {
            IGitRef reference = Substitute.For<IGitRef>();
            reference.LocalName.Returns(name);
            reference.IsTrackingRemote(remote).Returns(true);
            return reference;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormDeleteRemoteBranch_should_only_delete_from_an_unambiguous_namespaced_remote(bool overlapping)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("delete-namespaced-remote");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        module.GitExecutable.RunCommand("branch feature").Should().BeTrue();
        if (overlapping)
        {
            module.GitExecutable.RunCommand("branch review/feature").Should().BeTrue();
        }

        const string selectedRemote = "team/review";
        string otherRemote = overlapping ? "team" : "team/reviewer";
        string otherBranch = overlapping ? "review/feature" : "feature";
        string selectedDirectory = Path.Combine(repository.TemporaryPath, "selected.git");
        string otherDirectory = Path.Combine(repository.TemporaryPath, "other.git");
        AddRemote(selectedRemote, selectedDirectory);
        AddRemote(otherRemote, otherDirectory, configureDirectly: overlapping);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("fetch") { "--quiet", selectedRemote }).Should().BeTrue();
        module.GitExecutable.RunCommand("branch local-feature").Should().BeTrue();
        module.SetSetting("branch.local-feature.remote", selectedRemote);
        module.SetSetting("branch.local-feature.merge", "refs/heads/feature");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormDeleteRemoteBranch>()).Returns(true);
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        using FormDeleteRemoteBranch form = new(commands, $"{selectedRemote}/feature");
        FormRemoteProcess? process = null;
        List<string?> messages = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormRemoteProcess remoteProcess)
            {
                process = remoteProcess;
            }
            else if (window.Classes.Contains("gitextensions-message-box"))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    messages.Add(window.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault()?.Text);
                    window.Close();
                });
            }
        });
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (process is { IsVisible: true })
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

        FieldInfo messageBoxHostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousMessageBoxHost = messageBoxHostField.GetValue(null);
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        try
        {
            form.Show();
            BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();
            accessor.Branches.GetSelectedBranches().Should().ContainSingle()
                .Which.CompleteName.Should().Be($"refs/remotes/{selectedRemote}/feature");
            accessor.DeleteRemote.IsChecked = true;
            bool localTrackingAvailable = accessor.DeleteLocalTrackingBranch.IsEnabled;
            if (localTrackingAvailable)
            {
                accessor.DeleteLocalTrackingBranch.IsChecked = true;
            }

            accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            BranchExists(otherDirectory, otherBranch).Should().BeTrue("the other remote branch was never selected");
            BranchExists(selectedDirectory, "feature").Should().Be(overlapping);
            localTrackingAvailable.Should().Be(!overlapping);
            commands.Received(overlapping ? 0 : 1).StartDeleteBranchDialog(
                form, Arg.Is<IEnumerable<string>>(branches => branches.SequenceEqual(new[] { "local-feature" })));
            if (overlapping)
            {
                messages.Should().ContainSingle().Which.Should().Contain($"{selectedRemote}/feature");
                process.Should().BeNull();
                form.IsVisible.Should().BeTrue();
            }
            else
            {
                messages.Should().BeEmpty();
                process.Should().NotBeNull();
                process!.ErrorOccurred().Should().BeFalse("the Git output was {0}", process.GetOutputString());
            }
        }
        finally
        {
            messageBoxHostField.SetValue(null, previousMessageBoxHost);
            form.Close();
        }

        void AddRemote(string name, string directory, bool configureDirectly = false)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", "--bare", "--", module.WorkingDir, directory }).Should().BeTrue();
            if (configureDirectly)
            {
                // git remote add rejects overlapping names. A repository can still load both names from its config.
                module.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", $"remote.{name}.url", directory }).Should().BeTrue();
                module.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", $"remote.{name}.fetch", $"+refs/heads/*:refs/remotes/{name}/*" }).Should().BeTrue();
            }
            else
            {
                module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", name, directory }).Should().BeTrue();
            }
        }

        bool BranchExists(string directory, string branch)
            => module.GitExecutable.RunCommand($"--git-dir {directory.Quote()} show-ref --quiet --verify refs/heads/{branch}", throwOnErrorExit: false);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormDeleteRemoteBranch_should_delete_only_the_tip_displayed_by_the_selector(bool remoteAdvanced)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("delete-remote-reviewed-tip");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        string remoteDirectory = Path.Combine(repository.TemporaryPath, "remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", remoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", remoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("push --quiet origin HEAD:refs/heads/topic").Should().BeTrue();
        ObjectId reviewedTip = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand($"--git-dir {remoteDirectory.Quote()} update-ref refs/heads/other {reviewedTip}").Should().BeTrue();
        module.GitExecutable.RunCommand("fetch --quiet origin").Should().BeTrue();
        module.GitExecutable.RunCommand("branch local-topic").Should().BeTrue();
        module.SetSetting("branch.local-topic.remote", "origin");
        module.SetSetting("branch.local-topic.merge", "refs/heads/topic");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormDeleteRemoteBranch>()).Returns(true);
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        using FormDeleteRemoteBranch form = new(commands, "origin/other");
        FormRemoteProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormRemoteProcess remoteProcess)
            {
                process = remoteProcess;
            }
        });
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (process is { IsVisible: true })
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

        try
        {
            form.Show();
            BranchWorkflowTestSupport.DeleteRemoteAccessor accessor = form.GetTestAccessor();
            accessor.Branches.GetSelectedBranches().Should().ContainSingle().Which.Name.Should().Be("origin/other");
            accessor.DeleteLocalTrackingBranch.IsEnabled.Should().BeFalse();
            ComboBox branches = accessor.Branches.FindControl<ComboBox>("branches")!;
            form.UpdateLayout();
            if (remoteAdvanced)
            {
                Point arrow = branches.TranslatePoint(new Point(branches.Bounds.Width - 9, branches.Bounds.Height / 2), form)!.Value;
                form.MouseDown(arrow, MouseButton.Left);
                form.MouseUp(arrow, MouseButton.Left);
                branches.IsDropDownOpen.Should().BeTrue();
                IGitRef topic = branches.Items.OfType<IGitRef>().Single(reference => reference.Name == "origin/topic");
                Control item = branches.ContainerFromItem(topic)!;
                TopLevel menu = TopLevel.GetTopLevel(item)!;
                Point hit = item.TranslatePoint(new Rect(item.Bounds.Size).Center, menu)!.Value;
                menu.MouseDown(hit, MouseButton.Left);
                menu.MouseUp(hit, MouseButton.Left);
            }
            else
            {
                TextBox editor = branches.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
                form.ClickControl(editor);
                editor.IsKeyboardFocusWithin.Should().BeTrue();
                form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                form.KeyTextInput("origin/topic");
                form.PressKey(Key.Tab, PhysicalKey.Tab);
            }

            accessor.Branches.GetSelectedBranches().Should().ContainSingle().Which.ObjectId.Should().Be(reviewedTip);
            accessor.Branches.GetSelectedBranches().Should().ContainSingle().Which.Name.Should().Be("origin/topic");
            accessor.Delete.IsEnabled.Should().BeFalse();
            accessor.Delete.IsDefault.Should().BeTrue();
            if (remoteAdvanced)
            {
                module.GitExecutable.RunCommand("commit --quiet --allow-empty -m advanced").Should().BeTrue();
                module.GitExecutable.RunCommand("push --quiet origin HEAD:refs/heads/topic").Should().BeTrue();
                module.RevParse("refs/remotes/origin/topic").Should().Be(module.GetCurrentCheckout());
            }

            form.ClickControl(accessor.DeleteRemote);
            accessor.Delete.IsEnabled.Should().BeTrue();
            accessor.DeleteLocalTrackingBranch.IsEnabled.Should().BeTrue();
            form.ClickControl(accessor.DeleteLocalTrackingBranch);
            accessor.DeleteLocalTrackingBranch.IsChecked.Should().BeTrue();
            form.ClickControl(accessor.Delete);

            process.Should().NotBeNull();
            string remoteBranch = module.GitExecutable.GetOutput("ls-remote --refs origin refs/heads/topic");
            if (remoteAdvanced)
            {
                remoteBranch.Should().Contain(module.GetCurrentCheckout().ToString());
                process!.ErrorOccurred().Should().BeTrue();
                scripts.DidNotReceive().RunEventScripts(ScriptEvent.AfterPush, form);
                commands.DidNotReceive().StartDeleteBranchDialog(form, Arg.Any<IEnumerable<string>>());
            }
            else
            {
                remoteBranch.Should().BeNullOrWhiteSpace();
                process!.ErrorOccurred().Should().BeFalse();
                scripts.Received(1).RunEventScripts(ScriptEvent.AfterPush, form);
                commands.Received(1).StartDeleteBranchDialog(form, Arg.Is<IEnumerable<string>>(names => names.SequenceEqual(new[] { "local-topic" })));
            }

            using FormDeleteRemoteBranch reopened = new(commands, string.Empty);
            reopened.Show();
            try
            {
                BranchWorkflowTestSupport.DeleteRemoteAccessor restored = reopened.GetTestAccessor();
                restored.Branches.BranchesToSelect!.Any(reference => reference.Name == "origin/topic").Should().Be(remoteAdvanced);
                restored.Branches.BranchesToSelect.Should().Contain(reference => reference.Name == "origin/other");
                restored.Delete.IsEnabled.Should().BeFalse();
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            process?.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Branch_picker_input_should_round_trip_checked_refs_through_the_owned_chooser()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("branch multi-select");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        module.GitExecutable.RunCommand("branch topic").Should().BeTrue();
        module.GitExecutable.RunCommand("branch other").Should().BeTrue();
        IGitRef[] available = [.. module.GetRefs(RefsFilter.Heads).Where(reference => reference.Name is "topic" or "other")];
        BranchComboBox selector = new() { BranchesToSelect = available };
        using InitializedTestForm owner = new() { Width = 460, Height = 180, Content = selector };
        selector.SetSelectedText("topic");
        owner.Show();
        try
        {
            Button open = selector.FindControl<Button>("selectMultipleBranchesButton")!;
            VisitChooser((chooser, list) =>
            {
                chooser.GetSelectedBranches().Select(reference => reference.Name).Should().Equal("topic");
                chooser.PressKey(Key.Escape, PhysicalKey.Escape);
                chooser.IsVisible.Should().BeFalse();
            });
            selector.GetSelectedBranches().Select(reference => reference.Name).Should().Equal("topic");

            VisitChooser((chooser, list) =>
            {
                int other = Array.FindIndex(available, reference => reference.Name == "other");
                using IDisposable? frame = chooser.CaptureRenderedFrame();
                CheckBox row = list.ContainerFromIndex(other)!.GetVisualDescendants().OfType<CheckBox>().Single();
                chooser.ClickControl(row);
                chooser.GetSelectedBranches().Select(reference => reference.Name).Should().BeEquivalentTo("topic", "other");
                chooser.ClickControl(chooser.FindControl<Button>("okButton")!);
            });
            selector.GetSelectedBranches().Select(reference => reference.Name).Should().BeEquivalentTo("topic", "other");

            VisitChooser((chooser, list) =>
            {
                chooser.GetSelectedBranches().Select(reference => reference.Name).Should().BeEquivalentTo("topic", "other");
                int topic = Array.FindIndex(available, reference => reference.Name == "topic");
                using IDisposable? frame = chooser.CaptureRenderedFrame();
                CheckBox row = list.ContainerFromIndex(topic)!.GetVisualDescendants().OfType<CheckBox>().Single();
                chooser.ClickControl(row);
                chooser.PressKey(Key.Escape, PhysicalKey.Escape);
                chooser.IsVisible.Should().BeFalse();
            });
            selector.GetSelectedText().Should().Be("other");
            VisitChooser((chooser, _) =>
            {
                chooser.GetSelectedBranches().Select(reference => reference.Name).Should().Equal("other");
                chooser.PressKey(Key.Escape, PhysicalKey.Escape);
                chooser.IsVisible.Should().BeFalse();
            });
            module.GetRefs(RefsFilter.Heads).Should().Contain(reference => reference.Name == "topic")
                .And.Contain(reference => reference.Name == "other");

            void VisitChooser(Action<FormSelectMultipleBranches, ListBox> input)
            {
                Exception? failure = null;
                int opened = 0;
                using IDisposable observe = Window.WindowOpenedEvent.AddClassHandler<FormSelectMultipleBranches>((chooser, _) =>
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            opened++;
                            chooser.Owner.Should().BeSameAs(owner);
                            input(chooser, chooser.FindControl<ListBox>("Branches")!);
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                        }
                        finally
                        {
                            if (chooser.IsVisible)
                            {
                                chooser.Close();
                            }
                        }
                    }));
                owner.ClickControl(open);
                failure.Should().BeNull();
                opened.Should().Be(1);
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Unmerged_remote_branch_input_should_keep_the_remote_ref_when_the_owned_question_is_declined()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("retain-remote-unmerged");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        ObjectId initial = module.GetCurrentCheckout();
        string remote = Path.Combine(repository.TemporaryPath, "remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", remote.Quote() }).Should().BeTrue();
        ObjectId tip = ObjectId.Parse(module.GitExecutable.GetOutput($"commit-tree HEAD^{{tree}} -p {initial} -m unmerged").Trim());
        module.GitExecutable.RunCommand($"update-ref refs/heads/seed {tip}").Should().BeTrue();
        string localSource = new Uri(module.WorkingDir).AbsoluteUri;
        module.GitExecutable.RunCommand($"--git-dir {remote.Quote()} fetch --quiet {localSource.Quote()} refs/heads/seed:refs/heads/unmerged").Should().BeTrue();
        module.GitExecutable.RunCommand($"remote add origin {new Uri(remote).AbsoluteUri.Quote()}").Should().BeTrue();
        module.GitExecutable.RunCommand("fetch --quiet origin").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using InitializedTestForm owner = new() { Width = 600, Height = 480 };
        using FormDeleteRemoteBranch form = new(commands, "origin/unmerged");
        using IDisposable boxes = DialogTestSupport.UseNativeMessageBoxes();
        int questions = 0;
        WindowBase? promptOwner = null;
        using IDisposable observed = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            questions++;
            promptOwner = dialog.Owner;
            dialog.PressKey(Key.Enter, PhysicalKey.Enter);
        });
        owner.Show();
        form.Show(owner);
        try
        {
            BranchWorkflowTestSupport.DeleteRemoteAccessor controls = form.GetTestAccessor();
            form.ClickControl(controls.DeleteRemote);
            form.ClickControl(controls.Delete);
            questions.Should().Be(1);
            promptOwner.Should().BeSameAs(form);
            form.IsVisible.Should().BeTrue();
            module.GitExecutable.GetOutput("ls-remote --refs origin refs/heads/unmerged").Should().Contain(tip.ToString());
            form.PressKey(Key.Escape, PhysicalKey.Escape);
            form.IsVisible.Should().BeFalse();

            using FormDeleteRemoteBranch reopened = new(commands, "origin/unmerged");
            reopened.Show(owner);
            try
            {
                reopened.GetTestAccessor().Branches.GetSelectedBranches().Should().ContainSingle().Which.ObjectId.Should().Be(tip);
                reopened.GetTestAccessor().Delete.IsEnabled.Should().BeFalse();
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            form.Close();
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FormDeleteRemoteBranch_should_use_the_native_96_dpi_runtime_layout()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetMergedRemoteBranches().Returns([]);
        module.GetRefs(RefsFilter.Remotes).Returns([]);
        module.GetRefs(RefsFilter.Heads).Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormDeleteRemoteBranch form = new(commands, string.Empty)
        {
            Height = 167,
            SizeToContent = SizeToContent.Manual
        };

        try
        {
            form.Show();
            form.FindControl<TextBlock>("_NO_TRANSLATE_labelLocalTrackingBranches")!.Text =
                "Local tracking branche(s) candidate to deletion:\n - tracking-delete";
            Dispatcher.UIThread.RunJobs();

            Control mainPanel = form.FindControl<Grid>("MainPanel")!;
            Control controlsPanel = form.FindControl<Grid>("ControlsPanel")!;
            Control table = form.FindControl<Grid>("tlpnlMain")!;
            BranchComboBox branchComboBox = form.FindControl<BranchComboBox>("Branches")!;

            AssertBounds(mainPanel, 0, 0, 403, 126);
            AssertBounds(controlsPanel, 0, 126, 403, 41);
            AssertBoundsRelativeTo(table, mainPanel, 9, 9, 385, 108);
            AssertBoundsRelativeTo(form.FindControl<Label>("labelSelectBranches")!, table, 3, 0, 89, 28);
            AssertBoundsRelativeTo(branchComboBox, table, 95, 0, 290, 28);
            AssertBoundsRelativeTo(branchComboBox.FindControl<ComboBox>("branches")!, branchComboBox, 0, 3, 263, 23);
            AssertBoundsRelativeTo(branchComboBox.FindControl<Button>("selectMultipleBranchesButton")!, branchComboBox, 267, 1, 23, 25);
            AssertBoundsRelativeTo(form.FindControl<CheckBox>("DeleteRemote")!, table, 98, 31, 284, 19);
            AssertBoundsRelativeTo(form.FindControl<CheckBox>("DeleteLocalTrackingBranch")!, table, 98, 56, 284, 19);
            TextBlock trackingBranches = form.FindControl<TextBlock>("_NO_TRANSLATE_labelLocalTrackingBranches")!;
            Point trackingOrigin = trackingBranches.TranslatePoint(default, table)
                ?? throw new InvalidOperationException("Could not translate the tracking-branch label into tlpnlMain.");
            trackingOrigin.Should().Be(new Point(98, 78));
            trackingBranches.Bounds.Width.Should().Be(258);
            trackingBranches.Bounds.Height.Should().BeGreaterThanOrEqualTo(30);
            (trackingBranches.Bounds.Height % 15).Should().Be(0);
            // Cross-platform constraint: fallback fonts may wrap this fixed-width caption to a
            // third line; Windows must retain the captured two-line WinForms height.
            if (OperatingSystem.IsWindows())
            {
                trackingBranches.Bounds.Height.Should().Be(30);
            }

            AssertBoundsRelativeTo(form.FindControl<Button>("Delete")!, controlsPanel, 315, 8, 75, 25);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormResetAnotherBranch_should_construct_with_the_original_controls()
    {
        FormResetAnotherBranch form = new();
        ResetAnotherBranchTestSupport.Accessor accessor = form.GetTestAccessor();

        accessor.Branches.Should().NotBeNull();
        accessor.Ok.Should().NotBeNull();
        accessor.Cancel.Should().NotBeNull();
        accessor.Ok.IsDefault.Should().BeTrue();
        accessor.Cancel.IsCancel.Should().BeTrue();
        accessor.ForceReset.Should().NotBeNull();
        accessor.CheckoutBranch.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormResetAnotherBranch_should_emit_its_translation_keys()
    {
        FormResetAnotherBranch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "$this", "Text", "Reset branch");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "BranchInfo", "Text", "Reset local &branch:");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "Ok", "Text", "OK");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "Cancel", "Text", "Cancel");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "ForceReset", "Text", "&Force reset for a non-fast-forward reset");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "cbxCheckoutBranch", "Text", "Chec&kout branch after reset");
        translation.Received(1).AddTranslationItem(nameof(FormResetAnotherBranch), "_localRefInvalid", "Text", "The entered value '{0}' is not the name of an existing local branch.");
    }

    [AvaloniaTest]
    public void FormResetAnotherBranch_should_load_the_branches_and_revision_summary()
    {
        GitRevision revision = new(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSelectedBranch().Returns("main");
        module.GetRefs(RefsFilter.Heads).Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, revision);
        ResetAnotherBranchTestSupport.Accessor accessor = form.GetTestAccessor();

        accessor.Load();

        accessor.SummaryRevision.Should().BeSameAs(revision);
        accessor.Ok.IsEnabled.Should().BeFalse();

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FormResetAnotherBranch_should_allow_a_forced_reset_of_an_existing_local_branch()
    {
        GitRevision revision = new(ObjectId.Random());
        IGitRef branch = Substitute.For<IGitRef>();
        branch.IsHead.Returns(true);
        branch.Name.Returns("feature/reset-target");
        branch.LocalName.Returns("feature/reset-target");
        branch.ObjectId.Returns(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSelectedBranch().Returns("main");
        module.GetRefs(RefsFilter.Heads).Returns([branch]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, revision);
        ResetAnotherBranchTestSupport.Accessor accessor = form.GetTestAccessor();

        accessor.Load();
        accessor.Branches.Text = branch.Name;
        accessor.ForceReset.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        accessor.Ok.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormResetAnotherBranch_should_use_the_native_96_dpi_runtime_layout()
    {
        GitRevision revision = new(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSelectedBranch().Returns("main");
        module.GetRefs(RefsFilter.Heads).Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormResetAnotherBranch form = FormResetAnotherBranch.Create(commands, revision);

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            Grid table = form.FindControl<Grid>("tableLayoutPanel1")!;
            Control warning = form.FindControl<Grid>("tlpnlWarning")!;
            Control summary = form.FindControl<CommitSummaryUserControl>("commitSummaryUserControl")!;
            Control buttons = form.FindControl<Grid>("flowLayoutPanel1")!;

            AssertBounds(table, 0, 0, 529, 331);
            AssertBoundsRelativeTo(table, form, 8, 8, 529, 331);
            AssertBoundsRelativeTo(warning, table, 5, 5, 519, 30);
            AssertBoundsRelativeTo(form.FindControl<Control>("pictureBox1")!, warning, 3, 3, 16, 24);
            AssertBoundsRelativeTo(form.FindControl<TextBlock>("lblResetBranchWarning")!, warning, 25, 0, 491, 30);
            AssertBoundsRelativeTo(form.FindControl<Label>("BranchInfo")!, table, 6, 47, 517, 15);
            AssertBoundsRelativeTo(form.FindControl<ComboBox>("Branches")!, table, 11, 65, 507, 23);
            AssertBoundsRelativeTo(summary, table, 4, 92, 521, 150);
            AssertBoundsRelativeTo(form.FindControl<CheckBox>("cbxCheckoutBranch")!, table, 6, 246, 517, 19);
            AssertBoundsRelativeTo(form.FindControl<CheckBox>("ForceReset")!, table, 6, 271, 517, 19);
            AssertBoundsRelativeTo(buttons, table, 5, 295, 519, 31);
            AssertBoundsRelativeTo(form.FindControl<Button>("Ok")!, buttons, 328, 3, 91, 25);
            AssertBoundsRelativeTo(form.FindControl<Button>("Cancel")!, buttons, 425, 3, 91, 25);

            AssertBoundsRelativeTo(summary.FindControl<Grid>("tableLayoutPanel1")!, summary, 11, 27, 499, 112);
            AssertBoundsRelativeTo(summary.FindControl<TextBlock>("labelMessage")!, summary, 13, 27, 495, 15);
            AssertBoundsRelativeTo(summary.FindControl<TextBlock>("labelAuthor")!, summary, 99, 55, 409, 21);
            AssertBoundsRelativeTo(summary.FindControl<TextBlock>("labelBranches")!, summary, 99, 97, 409, 21);
            AssertBoundsRelativeTo(summary.FindControl<TextBlock>("labelTags")!, summary, 99, 118, 409, 21);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Revision_grid_should_emit_the_reset_another_branch_translation_key()
    {
        RevisionGridControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(RevisionGridControl),
            "resetAnotherBranchToHereToolStripMenuItem",
            "Text",
            "Reset an&other branch to here...");
    }

    private static void AssertBounds(Control control, double x, double y, double width, double height)
        => control.Bounds.Should().Be(new Rect(x, y, width, height));

    private static void AssertBoundsRelativeTo(
        Control control,
        Visual relativeTo,
        double x,
        double y,
        double width,
        double height)
    {
        Point origin = control.TranslatePoint(default, relativeTo)
            ?? throw new InvalidOperationException($"Could not translate {control.Name} into {relativeTo}.");
        new Rect(origin, control.Bounds.Size).Should().Be(new Rect(x, y, width, height));
    }
}
