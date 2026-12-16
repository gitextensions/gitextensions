using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
using GitUI.ConsoleEmulation;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DeleteTagTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormDeleteTag_should_construct_with_local_and_remote_controls()
    {
        FormDeleteTag form = new();

        form.FindControl<ComboBox>("Tags").Should().NotBeNull();
        form.FindControl<RemotesComboboxControl>("remotesComboboxControl1").Should().NotBeNull();
        form.FindControl<GotoUserManualControl>("gotoUserManualControl1").Should().NotBeNull();
        Button delete = form.FindControl<Button>("Ok")
            ?? throw new InvalidOperationException("Delete button was not created.");
        delete.IsDefault.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormDeleteTag_should_use_existing_translation_keys_once()
    {
        FormDeleteTag form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormDeleteTag), "$this", "Text", "Delete tag");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteTag), "Ok", "Text", "Delete");
        translation.Received(1).AddTranslationItem(
            nameof(FormDeleteTag),
            "deleteTag",
            "Text",
            "Delete tag also from the following remote(s):");
        translation.Received(1).AddTranslationItem(nameof(FormDeleteTag), "label1", "Text", "Select tag");
        translation.Received(1).AddTranslationItem(
            nameof(FormDeleteTag),
            "label2",
            "Text",
            "This will delete the selected tag from the (local) repository.");
        translation.Received(1).AddTranslationItem(
            nameof(FormDeleteTag),
            "label3",
            "Text",
            "(includes information about deleting tags which are already pushed)");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void GotoUserManualControl_should_use_existing_translation_keys_once()
    {
        GotoUserManualControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);
        control.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(GotoUserManualControl),
            "_gotoUserManualControlTooltip",
            "Text",
            "Read more about this feature at {0}");
        translation.Received(1).AddTranslationItem(
            nameof(GotoUserManualControl),
            "linkLabelHelp",
            "Text",
            "Help");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void GotoUserManualControl_should_initialise_the_tooltip_on_load_and_refresh_it_afterwards()
    {
        System.Reflection.FieldInfo urlField = typeof(AppSettings).GetField(
            "_documentationBaseUrl", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? priorUrl = urlField.GetValue(null);
        urlField.SetValue(null, "https://example.invalid/docs/");
        WinFormsShims.IOsShell originalShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        const string targetUrl = "https://example.invalid/docs/tags.html#create";
        shell.TryLaunch(targetUrl, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        Window? window = null;
        try
        {
            GotoUserManualControl control = new()
            {
                ManualSectionSubfolder = "tags",
                ManualSectionAnchorName = "delete",
            };
            Button help = control.FindControl<Button>("linkLabelHelp")!;
            ToolTip.GetTip(help).Should().BeNull();

            window = new Window { Content = control };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            ToolTip.GetTip(help).Should().Be("Read more about this feature at https://example.invalid/docs/tags.html#delete");
            control.ManualSectionAnchorName = "create";
            ToolTip.GetTip(help).Should().Be($"Read more about this feature at {targetUrl}");

            window.ClickControl(help);

            shell.Received(1).TryLaunch(targetUrl, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            window?.Close();
            WinFormsShims.ShimHost.OsShell = originalShell;
            urlField.SetValue(null, priorUrl);
        }
    }

    [AvaloniaTest]
    public void FormDeleteTag_should_list_remote_names_in_the_source_order()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("v1");
        module.GetRemoteNames().Returns(["zeta", "   ", "alpha"]);
        using FormDeleteTag form = new(commands, "v1");

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            RemotesComboboxControl remotes = form.FindControl<RemotesComboboxControl>("remotesComboboxControl1")!;
            ComboBox combo = remotes.FindControl<ComboBox>("comboBoxRemotes")!;
            combo.Items.Cast<string>().Should().Equal("alpha", "zeta");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormDeleteTag_should_load_defaults_and_render_at_its_minimum_size()
    {
        (IGitUICommands commands, _) = CreateCommands("v1.0");
        FormDeleteTag form = new(commands, "v1.0");
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            ComboBox tags = form.FindControl<ComboBox>("Tags")
                ?? throw new InvalidOperationException("Tag selector was not created.");
            CheckBox deleteRemote = form.FindControl<CheckBox>("deleteTag")
                ?? throw new InvalidOperationException("Remote-delete option was not created.");
            RemotesComboboxControl remotes = form.FindControl<RemotesComboboxControl>("remotesComboboxControl1")
                ?? throw new InvalidOperationException("Remote selector was not created.");
            TextBlock help = form.FindControl<TextBlock>("label3")!;

            tags.Text.Should().Be("v1.0");
            form.Width.Should().BeInRange(454, 984);
            form.MaxWidth.Should().Be(984);
            form.MaxHeight.Should().Be(172);
            tags.IsKeyboardFocusWithin.Should().BeTrue();
            tags.Bounds.Width.Should().BeGreaterThan(0);
            Button action = form.FindControl<Button>("Ok")!;
            tags.Bounds.Bottom.Should().BeApproximately(action.Bounds.Bottom, 1);
            (action.Bounds.Left - tags.Bounds.Right).Should().Be(6);
            help.Bounds.Left.Should().Be(76);
            help.TextLayout.TextLines.Should().ContainSingle();
            help.Bounds.Height.Should().BeGreaterThanOrEqualTo(help.TextLayout.Height);
            help.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed && !line.HasOverflowed);
            remotes.SelectedRemote.Should().Be("origin");
            remotes.IsEnabled.Should().BeFalse();
            deleteRemote.IsChecked = true;
            remotes.IsEnabled.Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            form.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Delete_click_should_delete_local_and_selected_remote_tag()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("v1.0");
        TestScriptEventRecorder scriptEvents = (TestScriptEventRecorder)commands.GetRequiredService<IScriptsRunner>();
        IConsoleCommandRunner runner = ConfigureRemoteDeleteProcess(commands, exitCode: 0);
        using FormDeleteTag form = new(commands, "v1.0");
        form.Show();
        Dispatcher.UIThread.RunJobs();

        CheckBox deleteRemote = form.FindControl<CheckBox>("deleteTag")
            ?? throw new InvalidOperationException("Remote-delete option was not created.");
        Button delete = form.FindControl<Button>("Ok")
            ?? throw new InvalidOperationException("Delete button was not created.");
        deleteRemote.IsChecked = true;
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        module.Received(1).DeleteTag("v1.0");
        runner.Received(1).StartCommand(
            Arg.Any<string>(), "push \"origin\" :refs/tags/v1.0", module.WorkingDir, Arg.Any<Dictionary<string, string>>());
        scriptEvents.Events.Should().Equal(ScriptEvent.BeforePush, ScriptEvent.AfterPush);
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Delete_click_should_own_the_approved_tag_and_remote_across_the_push_script(bool closeDuringScript)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("tag-delete-script");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        module.GitExecutable.RunCommand("tag --no-sign approved").Should().BeTrue();
        module.GitExecutable.RunCommand("tag --no-sign later").Should().BeTrue();
        string unusedRemote = Path.Join(repository.TemporaryPath, "unused.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", unusedRemote.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "later-remote", unusedRemote.Quote() }).Should().BeTrue();

        (IGitUICommands commands, _) = CreateCommands("approved");
        commands.Module.Returns(module);
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        commands.GetService(typeof(IScriptsRunner)).Returns(scripts);
        IConsoleCommandRunner runner = ConfigureRemoteDeleteProcess(commands, exitCode: 0);
        using FormDeleteTag form = new(commands, "approved");
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Button delete = form.FindControl<Button>("Ok")!;
        CheckBox deleteRemote = form.FindControl<CheckBox>("deleteTag")!;
        ComboBox tags = form.FindControl<ComboBox>("Tags")!;
        RemotesComboboxControl remotes = form.FindControl<RemotesComboboxControl>("remotesComboboxControl1")!;
        deleteRemote.IsChecked = true;
        remotes.SelectedRemote = "origin";
        int attempts = 0;
        scripts.RunEventScripts(ScriptEvent.BeforePush, form).Returns(_ =>
        {
            if (++attempts != 1)
            {
                return false;
            }

            using InitializedTestForm script = new() { Title = "Before pushing the approved tag" };
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    tags.Text = "later";
                    remotes.SelectedRemote = "later-remote";
                    form.ClickControl(delete);
                }
                finally
                {
                    script.Close();
                    if (closeDuringScript)
                    {
                        form.Close();
                    }
                }
            }, DispatcherPriority.ApplicationIdle);
            script.ShowDialog(form);

            return true;
        });

        Dispatcher.UIThread.RunJobs();
        form.ClickControl(delete);

        module.GetRefs(RefsFilter.Tags).Select(reference => reference.LocalName).Should().Equal("later");
        attempts.Should().Be(1);
        runner.Received(closeDuringScript ? 0 : 1).StartCommand(
            Arg.Any<string>(), "push \"origin\" :refs/tags/approved", module.WorkingDir, Arg.Any<Dictionary<string, string>>());
        runner.DidNotReceive().StartCommand(
            Arg.Any<string>(), Arg.Is<string>(command => command.Contains("later")), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>());
        scripts.Received(closeDuringScript ? 0 : 1).RunEventScripts(ScriptEvent.AfterPush, form);
    }

    [AvaloniaTest]
    public void Delete_click_should_not_run_after_push_when_the_remote_process_fails()
    {
        (IGitUICommands commands, _) = CreateCommands("v1.0");
        TestScriptEventRecorder scriptEvents = (TestScriptEventRecorder)commands.GetRequiredService<IScriptsRunner>();
        ConfigureRemoteDeleteProcess(commands, exitCode: 1);
        using FormDeleteTag form = new(commands, "v1.0");
        form.Show();
        try
        {
            form.FindControl<CheckBox>("deleteTag")!.IsChecked = true;
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            scriptEvents.Events.Should().Equal(ScriptEvent.BeforePush);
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
    [TestCase(false, null)]
    [TestCase(true, null)]
    [TestCase(true, 0)]
    [TestCase(true, 1)]
    public void Tag_workflows_should_wait_for_a_successful_push_before_running_after_push_scripts(bool createTag, int? exitCode)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("tag-cancelled-push");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        const string tag = "release";
        if (!createTag)
        {
            module.GitExecutable.RunCommand($"tag {tag}").Should().BeTrue();
        }

        string remoteDirectory = Path.Join(repository.TemporaryPath, "unused.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", remoteDirectory }).Should().BeTrue();
        module.SetSetting($"branch.{module.GetSelectedBranch()}.remote", "origin");
        (IGitUICommands commands, _) = CreateCommands(tag);
        commands.Module.Returns(module);
        commands.StartCommandLineProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<IGitCommand>())
            .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<IGitCommand>(1).Arguments));
        TestScriptEventRecorder scripts = (TestScriptEventRecorder)commands.GetRequiredService<IScriptsRunner>();
        bool closedByEscape = false;
        IConsoleCommandRunner runner = ConfigureRemoteDeleteProcess(commands, exitCode, escaped => closedByEscape = escaped);

        using GitModuleForm form = createTag ? new FormCreateTag(commands, module.GetCurrentCheckout()) : new FormDeleteTag(commands, tag);
        form.Show();
        try
        {
            if (createTag)
            {
                form.FindControl<TextBox>("textBoxTagName")!.Text = tag;
                form.FindControl<CheckBox>("pushTag")!.IsChecked = true;
            }
            else
            {
                form.FindControl<CheckBox>("deleteTag")!.IsChecked = true;
            }

            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            closedByEscape.Should().Be(exitCode is null);
            runner.Received(1).StartCommand(Arg.Any<string>(), Arg.Is<string>(args => args.StartsWith("push ", StringComparison.Ordinal)),
                module.WorkingDir, Arg.Any<Dictionary<string, string>>());
            module.GetRefs(RefsFilter.Tags).Any(reference => reference.Name == tag).Should().Be(createTag);
            ScriptEvent[] expected = exitCode == 0 ? [ScriptEvent.BeforePush, ScriptEvent.AfterPush] : [ScriptEvent.BeforePush];
            scripts.Events.Should().Equal(expected);
        }
        finally
        {
            form.Close();
        }
    }

    private static IConsoleCommandRunner ConfigureRemoteDeleteProcess(IGitUICommands commands, int? exitCode, Action<bool>? captureEscapeClosed = null)
    {
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        Border console = new();
        runner.Control.Returns(console);
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);
        runner.When(value => value.StartCommand(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, string>>()))
            .Do(_ => Dispatcher.UIThread.Post(() =>
            {
                FormRemoteProcess process = (FormRemoteProcess)TopLevel.GetTopLevel(console)!;
                if (exitCode is int completedExitCode)
                {
                    runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(completedExitCode));
                }
                else
                {
                    process.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    captureEscapeClosed?.Invoke(!process.IsVisible);
                }

                if (process.IsVisible)
                {
                    process.Close();
                }
            }));
        return runner;
    }

    [AvaloniaTest]
    public void Delete_click_should_delete_a_tag_in_a_real_repository()
    {
        string workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.DeleteTag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            using ServiceContainer services = CreateServiceContainer();
            GitModule module = CreateRepositoryWithTag(services, workingDirectory, "avalonia-delete");

            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);

            FormDeleteTag form = new(commands, "avalonia-delete");
            form.Show();
            Dispatcher.UIThread.RunJobs();

            Button delete = form.FindControl<Button>("Ok")
                ?? throw new InvalidOperationException("Delete button was not created.");
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetRefs(RefsFilter.Tags).Select(gitRef => gitRef.LocalName).Should().NotContain("avalonia-delete");
        }
        finally
        {
            TestDirectory.Delete(workingDirectory);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void Delete_click_should_delete_the_tag_named_in_the_selected_row(bool annotated)
    {
        using GitModuleTestHelper repository = new("delete-tag-selected-row");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();

        const string selectedName = "releases/selected";
        const string otherName = $"refs/tags/{selectedName}";
        GitArgumentBuilder tag = new("tag") { "--no-sign" };
        if (annotated)
        {
            tag.Add("-a");
            tag.Add("-m");
            tag.Add("Annotated");
        }

        tag.Add(selectedName);
        module.GitExecutable.RunCommand(tag).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "--no-sign", otherName }).Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormDeleteTag form = new(commands, tag: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        ComboBox tags = form.FindControl<ComboBox>("Tags")!;
        tags.SelectedItem = tags.Items.Cast<object>().Single(item => item switch
        {
            IGitRef reference => reference.LocalName == selectedName,
            string name => name == selectedName,
            _ => false,
        });

        Dispatcher.UIThread.RunJobs();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        WinFormsShims.IMessageBoxHost? previousHost = (WinFormsShims.IMessageBoxHost?)hostField.GetValue(null);
        WinFormsShims.ShimHost.MessageBoxHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
        try
        {
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetRefs(RefsFilter.Tags).Select(reference => reference.LocalName)
                .Should().ContainSingle().Which.Should().Be(otherName);
            tags.Text.Should().Be(selectedName);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("Origin")]
    [TestCase("origin")]
    public void Delete_click_should_use_the_exact_configured_remote(string remoteName)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("delete-tag-exact-remote");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        const string tag = "release";
        module.GitExecutable.RunCommand($"tag --no-sign {tag}").Should().BeTrue();

        string upperRemote = Path.Combine(repository.TemporaryPath, "upper.git");
        string lowerRemote = Path.Combine(repository.TemporaryPath, "lower.git");
        AddRemote("Origin", upperRemote);
        AddRemote("origin", lowerRemote);
        module.SetSetting($"branch.{module.GetSelectedBranch()}.remote", remoteName);
        module.GetCurrentRemote().Should().Be(remoteName);

        using ServiceContainer services = CreateServiceContainer();
        services.AddService<IRepositoryDescriptionProvider>(
            new RepositoryDescriptionProvider(services.GetRequiredService<IGitDirectoryResolver>()));
        GitUI.ServiceContainerRegistry.RegisterServices(services);
        TestScriptEventRecorder scripts = TestScriptEventRecorder.Install(services);
        using FormDeleteTag form = new(new GitUICommands(services, module), tag);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        RemotesComboboxControl remotes = form.FindControl<RemotesComboboxControl>("remotesComboboxControl1")!;
        ComboBox combo = remotes.FindControl<ComboBox>("comboBoxRemotes")!;
        combo.Items.Cast<string>().Should().Contain(["Origin", "origin"]);
        combo.SelectedItem.Should().Be(remoteName);
        remotes.SelectedRemote.Should().Be(remoteName);

        const string customRemote = "https://example.invalid/other.git";
        remotes.SelectedRemote = customRemote;
        combo.SelectedItem.Should().BeNull();
        remotes.SelectedRemote.Should().Be(customRemote);
        remotes.SelectedRemote = remoteName;
        combo.SelectedItem.Should().Be(remoteName);

        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormRemoteProcess process)
            {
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
        form.FindControl<CheckBox>("deleteTag")!.IsChecked = true;
        form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        module.GetRefs(RefsFilter.Tags).Should().BeEmpty();
        string removed = remoteName == "Origin" ? upperRemote : lowerRemote;
        string preserved = remoteName == "Origin" ? lowerRemote : upperRemote;
        module.GitExecutable.GetOutput($"-C {removed.Quote()} tag --list").Should().BeEmpty();
        module.GitExecutable.GetOutput($"-C {preserved.Quote()} tag --list").Trim().Should().Be(tag);
        scripts.Events.Should().Equal(ScriptEvent.BeforePush, ScriptEvent.AfterPush);

        void AddRemote(string name, string path)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", path.Quote() }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", name, path.Quote() }).Should().BeTrue();
            module.GitExecutable.RunCommand($"push --quiet {name} refs/tags/{tag}").Should().BeTrue();
        }
    }

    [AvaloniaTest]
    public void Delete_click_should_report_a_tag_removed_after_the_dialog_opened()
    {
        const string tag = "avalonia-stale-tag";
        string workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.DeleteTag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        WinFormsShims.IMessageBoxHost? previousHost = (WinFormsShims.IMessageBoxHost?)hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            using ServiceContainer services = CreateServiceContainer();
            GitModule module = CreateRepositoryWithTag(services, workingDirectory, tag);
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            TestScriptEventRecorder scriptEvents = new();
            commands.GetService(typeof(IScriptsRunner)).Returns(scriptEvents);
            using FormDeleteTag form = new(commands, tag);
            try
            {
                form.Show();
                Dispatcher.UIThread.RunJobs();
                form.FindControl<ComboBox>("Tags")!.Text.Should().Be(tag);
                form.FindControl<CheckBox>("deleteTag")!.IsChecked = true;
                module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "-d", tag }).Should().BeTrue();

                form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                form.IsVisible.Should().BeTrue();
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
                scriptEvents.Events.Should().BeEmpty("the local Git failure prevents the remote push");
                messages.Received(1).Show(form, Arg.Is<string>(message => message.Contains(tag)),
                    GitUI.TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
            TestDirectory.Delete(workingDirectory);
        }
    }

    private static GitModule CreateRepositoryWithTag(ServiceContainer services, string workingDirectory, string tag)
    {
        GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(workingDirectory, "tracked.txt"), "content");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { tag }).Should().BeTrue();
        return module;
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands(string tagName)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.IsValidGitWorkingDir().Returns(true);
        module.GetCurrentRemote().Returns("origin");
        module.GetRemoteNames().Returns(["origin", "upstream"]);
        module.GetRefs(RefsFilter.Tags).Returns(
        [
            new GitRef(module, ObjectId.Random(), $"refs/tags/{tagName}"),
        ]);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IScriptsRunner)).Returns(new TestScriptEventRecorder());
        return (commands, module);
    }

    private static ServiceContainer CreateServiceContainer()
    {
        ServiceContainer services = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        services.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        GitCommands.ServiceContainerRegistry.RegisterServices(services);
        return services;
    }
}
