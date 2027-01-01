using System.ComponentModel;
using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.Hotkey;
using GitUI.ScriptsEngine;
using GitUI.UserControls.RevisionGrid;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ScriptsEngineTests
{
    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("{gitextensions}", "browse -- \"path with spaces\"", false)]
    [TestCase("GitEx", "", false)]
    [TestCase("{gitextensions}", "browse -- \"path with spaces\"", true)]
    [TestCase("{GitExtensions}", "commit", true, TestName = "GitExtensions_script_with_one_argument_should_start_the_application")]
    public void Application_script_command_should_keep_the_managed_entry_assembly_when_needed(string command, string arguments, bool overrideApplicationPath)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.TestAccessor appSettings = AppSettings.GetTestAccessor();
        string originalPath = appSettings.ApplicationExecutablePath;
        string applicationPath = Path.Combine(Path.GetTempPath(), "Git Extensions", "GitExtensions.Avalonia.exe");
        string processPath = Environment.ProcessPath ?? throw new InvalidOperationException("The test process path is missing.");
        string configuredPath = overrideApplicationPath ? applicationPath : processPath;
        string executable = OperatingSystem.IsWindows() ? configuredPath : processPath;
        string expectedArguments = arguments;
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string entry = Assembly.GetEntryAssembly()!.Location.Quote();
            expectedArguments = arguments.Length == 0 ? entry : $"{entry} {arguments}";
        }

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        runner.Control.Returns(new Border());
        runner.WhenForAnyArgs(value => value.StartCommand(default!, default!, default!, default!))
            .Do(_ => Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0))));
        registry.CreateCommandController().Returns(runner);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);

        using InitializedTestForm owner = new();
        owner.Show();
        const string askPassMarker = "GITEXTENSIONS_ASKPASS";
        string? previousMarker = Environment.GetEnvironmentVariable(askPassMarker);
        try
        {
            Environment.SetEnvironmentVariable(askPassMarker, "1");
            appSettings.ApplicationExecutablePath = configuredPath;
            ScriptInfo script = new() { Name = "Restart Git Extensions", Command = command, Arguments = arguments };
            ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();

            runner.Received(1).StartCommand(executable, expectedArguments, module.WorkingDir, Arg.Any<Dictionary<string, string>>());
            if (arguments == "commit")
            {
                GitAskPass.TestAccessor.GetPrompt(executable, arguments).Should().BeNull();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(askPassMarker, previousMarker);
            appSettings.ApplicationExecutablePath = originalPath;
            owner.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void Script_user_input_should_run_only_while_the_native_input_owner_is_attached(bool detachOwner)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(ISimplePromptCreator)).Returns(new SimplePromptCreator());
        IConsoleCommandRunner runner = Substitute.For<IConsoleCommandRunner>();
        runner.Control.Returns(new Border());
        runner.WhenForAnyArgs(value => value.StartCommand(default!, default!, default!, default!))
            .Do(_ => Dispatcher.UIThread.Post(() => runner.CommandProcessExited += Raise.EventWith(runner, new ConsoleProcessExitEventArgs(0))));
        IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
        registry.CreateCommandController().Returns(runner);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        TestGitModuleControl owner = new(ScriptOptionsProviderBase.Default) { UICommandsSource = source };
        using InitializedTestForm window = new() { Content = owner };
        string? shownDefault = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((view, _) =>
        {
            if (view is SimplePrompt prompt)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
                    shownDefault = input.Text;
                    input.Text = "chosen";
                    if (detachOwner)
                    {
                        window.Content = null;
                    }

                    prompt.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            }
        });

        try
        {
            window.Show();
            ScriptInfo script = new() { Name = "Script", Command = "{git}", Arguments = "status {UserInput:Path=initial}" };

            bool ran = ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default);

            shownDefault.Should().Be("initial");
            ran.Should().Be(!detachOwner);
            runner.Received(detachOwner ? 0 : 1).StartCommand(AppSettings.GitCommand, "status chosen", module.WorkingDir,
                Arg.Any<Dictionary<string, string>>());
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Service_registry_should_share_one_manager_with_the_runner()
    {
        using ServiceContainer services = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
        services.AddService<IGitExecutorProvider>(Substitute.For<IGitExecutorProvider>());
        services.AddService<GitCommands.UserRepositoryHistory.IRepositoryDescriptionProvider>(new GitCommands.UserRepositoryHistory.RepositoryDescriptionProvider(new GitCommands.Git.GitDirectoryResolver(new System.IO.Abstractions.FileSystem())));

        GitUI.ServiceContainerRegistry.RegisterServices(services);

        services.GetRequiredService<IScriptsManager>()
            .Should().BeSameAs(services.GetRequiredService<IScriptsRunner>());
        services.GetRequiredService<ISimplePromptCreator>().Should().BeOfType<SimplePromptCreator>();
        services.GetRequiredService<IFilePromptCreator>().Should().BeOfType<FilePromptCreator>();
    }

    [Test]
    public void Scripts_manager_should_preserve_the_original_xml_contract()
    {
        string? originalScripts = AppSettings.OwnScripts;
        try
        {
            AppSettings.OwnScripts.Value = string.Empty;
            ScriptsManager manager = new();

            manager.GetScripts().Should().Contain(script => script.HotkeyCommandIdentifier == 9005
                && script.OnEvent == ScriptEvent.ShowInUserMenuBar
                && script.Command == "bash");
            manager.SerializeIntoXml().Should().Contain("<ScriptInfo>").And.Contain("<HotkeyCommandIdentifier>9005</HotkeyCommandIdentifier>");
        }
        finally
        {
            AppSettings.OwnScripts.Value = originalScripts;
        }
    }

    [AvaloniaTest]
    public void Script_info_should_preserve_literal_ampersands_and_invalidate_both_icon_sources()
    {
        ScriptInfo script = new() { Name = "&Fetch && &Review", Icon = "EditFile" };
        script.GetDisplayName().Should().Be("Fetch & Review");
        Bitmap embedded = script.GetIcon().Should().BeAssignableTo<Bitmap>().Which;
        script.GetIcon().Should().BeSameAs(embedded);
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        try
        {
            embedded.Save(file, PngBitmapEncoderOptions.Default);
            script.IconFilePath = file;
            using Bitmap decoded = script.GetIcon().Should().BeAssignableTo<Bitmap>().Which;
            decoded.Should().NotBeSameAs(embedded);
            decoded.PixelSize.Should().Be(embedded.PixelSize);
            script.GetIcon().Should().BeSameAs(decoded);
            script.IconFilePath = null;
            script.GetIcon().Should().BeSameAs(embedded);
            script.Icon = "Push";
            script.GetIcon().Should().NotBeNull().And.NotBeSameAs(embedded);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [AvaloniaTest]
    public void Script_info_should_resolve_packaged_icons_and_discard_invalid_names()
    {
        ScriptInfo packaged = new() { Name = "Edit", Icon = "EditFile" };
        ScriptInfo invalid = new() { Name = "Missing", Icon = "NotAnImageResource" };

        packaged.GetIcon().Should().NotBeNull();
        invalid.GetIcon().Should().BeNull();
        invalid.Icon.Should().BeNull();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("enter", "chosen value", true)]
    [TestCase("enter", "", true)]
    [TestCase("click", "second value", true)]
    [TestCase("escape", "do not write", false)]
    public void Script_prompt_input_should_pass_only_confirmed_text_to_the_local_git_command(string action, string value, bool accepted)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("script-prompt-input");
        GitModule module = repository.Module;
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(ISimplePromptCreator)).Returns(new SimplePromptCreator());
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        TestGitModuleControl control = new(ScriptOptionsProviderBase.Default) { UICommandsSource = source };
        using InitializedTestForm owner = new() { Content = control };
        using IDisposable nativeBoxes = DialogTestSupport.UseNativeMessageBoxes();
        List<(WindowBase? Owner, string? Message)> notices = [];
        using IDisposable acknowledgeCancel = DialogTestSupport.OnMessageBoxOpened(box =>
        {
            notices.Add((box.Owner, box.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text));
            Button ok = box.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"));
            box.ClickControl(ok);
        });
        Exception? failure = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<SimplePrompt>((prompt, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    prompt.Owner.Should().BeSameAs(owner);
                    TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
                    input.IsFocused.Should().BeTrue();
                    input.Text.Should().Be("initial");
                    input.SelectedText.Should().Be("initial");
                    if (action == "escape")
                    {
                        prompt.PressKey(Key.Escape, PhysicalKey.Escape);
                        input.SelectedText.Should().BeEmpty();
                        prompt.IsVisible.Should().BeTrue();
                        prompt.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    }

                    if (value.Length == 0)
                    {
                        prompt.PressKey(Key.Back, PhysicalKey.Backspace);
                    }
                    else
                    {
                        prompt.KeyTextInput(value);
                    }

                    if (action is "enter" or "escape")
                    {
                        prompt.PressKey(accepted ? Key.Enter : Key.Escape, accepted ? PhysicalKey.Enter : PhysicalKey.Escape);
                    }
                    else
                    {
                        prompt.ClickControl(prompt.FindControl<Button>("btnOk")!);
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                    prompt.Close();
                }
            }));
        owner.Show();
        try
        {
            ScriptInfo script = new() { Name = "Save &test input", Command = "{git}", Arguments = "config --local parity.input \"{UserInput:Text=initial}\"" };
            ScriptsManager.ScriptRunner.RunScript(script, control, commands, ScriptOptionsProviderBase.Default).Should().Be(accepted);
            failure.Should().BeNull();
            if (accepted)
            {
                notices.Should().BeEmpty();
                module.GitExecutable.GetOutput("config --local --get parity.input").TrimEnd().Should().Be(value);
            }
            else
            {
                notices.Should().ContainSingle();
                notices[0].Owner.Should().BeSameAs(owner);
                notices[0].Message.Should().Be(GitUI.TranslatedStrings.ScriptUserCanceledRun);
                owner.IsActive.Should().BeTrue();
                module.GitExecutable.RunCommand("config --local --get parity.input", throwOnErrorExit: false).Should().BeFalse();
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Simple_prompt_should_discard_the_draft_on_close_or_a_second_escape([Values] bool close)
    {
        using SimplePrompt prompt = new("Script input", "Branch", "main");
        using InitializedTestForm owner = new();
        owner.Show();
        Exception? failure = null;
        bool exercised = false;
        prompt.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                prompt.Owner.Should().BeSameAs(owner);
                TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
                input.IsFocused.Should().BeTrue();
                input.Text = "topic/feature";
                input.SelectAll();
                input.SelectedText.Should().Be("topic/feature");
                if (close)
                {
                    prompt.Close();
                }
                else
                {
                    prompt.PressKey(Key.Escape, PhysicalKey.Escape);
                    prompt.IsVisible.Should().BeTrue();
                    input.SelectionEnd.Should().Be(input.SelectionStart);
                    input.Text.Should().Be("topic/feature");
                    prompt.PressKey(Key.Escape, PhysicalKey.Escape);
                }

                prompt.IsVisible.Should().BeFalse();
                exercised = true;
            }
            catch (Exception ex)
            {
                failure = ex;
                prompt.Close();
            }
        });

        WinFormsShims.DialogResult result = prompt.ShowDialog(owner);
        failure.Should().BeNull();
        exercised.Should().BeTrue();
        result.Should().Be(WinFormsShims.DialogResult.Cancel);
        prompt.IsVisible.Should().BeFalse();
        prompt.UserInput.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void Simple_prompt_should_handle_Escape_only_in_the_edit()
    {
        using InitializedTestForm owner = new();
        owner.Show();
        using SimplePrompt prompt = new();
        prompt.Show(owner);
        Dispatcher.UIThread.RunJobs();
        prompt.FindControl<TextBox>("txtUserInput")!.IsFocused.Should().BeTrue();
        prompt.PressKey(Key.Tab, PhysicalKey.Tab);
        prompt.FindControl<Button>("btnOk")!.IsFocused.Should().BeTrue();
        prompt.PressKey(Key.Escape, PhysicalKey.Escape);
        prompt.IsVisible.Should().BeTrue();
        prompt.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
        prompt.ShowInTaskbar.Should().BeTrue();
        prompt.WindowStartupLocation.Should().Be(WindowStartupLocation.Manual);
        prompt.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        prompt.FindControl<TextBox>("txtUserInput")!.IsFocused.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Simple_prompt_should_collapse_either_selection_at_the_start_before_typing([Values] bool backward)
    {
        using SimplePrompt prompt = new("Script input", "Branch", "topic/branch");
        prompt.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
        input.IsFocused.Should().BeTrue();
        prompt.PressKey(backward ? Key.End : Key.Home, backward ? PhysicalKey.End : PhysicalKey.Home);
        if (!backward)
        {
            prompt.PressKey(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control);
            prompt.PressKey(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control);
        }

        prompt.PressKey(backward ? Key.Left : Key.Right, backward ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight,
            RawInputModifiers.Control | RawInputModifiers.Shift);
        input.SelectedText.Should().Be("branch");

        prompt.PressKey(Key.Escape, PhysicalKey.Escape);

        (input.CaretIndex, input.SelectionStart, input.SelectionEnd).Should().Be((6, 6, 6));
        prompt.IsVisible.Should().BeTrue();
        prompt.KeyTextInput("new-");
        prompt.PressKey(Key.Tab, PhysicalKey.Tab);
        prompt.FindControl<Button>("btnOk")!.IsFocused.Should().BeTrue();
        prompt.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        input.IsFocused.Should().BeTrue();
        prompt.PressKey(Key.O, PhysicalKey.O, RawInputModifiers.Alt, "o");
        prompt.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        prompt.UserInput.Should().Be("topic/new-branch");
    }

    [AvaloniaTest]
    public void Simple_prompt_should_keep_the_default_and_return_edited_input()
    {
        SimplePrompt prompt = new("Script input", "Branch", "main");
        TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
        input.Text.Should().Be("main");
        prompt.FindControl<TextBlock>("labelInput")!.Text.Should().Be("Branch:");

        input.Text = "feature";
        prompt.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        prompt.UserInput.Should().Be("feature");
        prompt.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    public void Simple_prompt_should_resize_and_keep_its_input_and_accept_button_anchored()
    {
        using SimplePrompt prompt = new();
        TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
        Button accept = prompt.FindControl<Button>("btnOk")!;
        prompt.Show();
        Dispatcher.UIThread.RunJobs();

        prompt.CanResize.Should().BeTrue();
        prompt.CanMaximize.Should().BeTrue();
        input.Bounds.Should().Be(new Avalonia.Rect(12, 21, 310, 23));
        accept.Bounds.Should().Be(new Avalonia.Rect(247, 50, 75, 23));

        prompt.Width = 420;
        prompt.Height = 140;
        Dispatcher.UIThread.RunJobs();

        input.Bounds.Should().Be(new Avalonia.Rect(12, 21, 396, 23));
        accept.Bounds.Should().Be(new Avalonia.Rect(333, 114, 75, 23));
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" \t ")]
    public void Simple_prompt_should_keep_the_original_captions_and_return_empty_default_input(string? caption)
    {
        using SimplePrompt prompt = new(caption, caption, defaultValue: null);
        prompt.Title.Should().Be("User input");
        prompt.FindControl<TextBlock>("labelInput")!.Text.Should().Be("Please specify your input:");
        prompt.FindControl<TextBox>("txtUserInput")!.Text.Should().BeNullOrEmpty();

        prompt.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        prompt.UserInput.Should().BeEmpty();
        prompt.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("escape")]
    [TestCase("keyboard")]
    [TestCase("pointer")]
    public void File_prompt_input_should_stage_only_the_approved_literal_path(string route)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("script file input");
        GitModule module = repository.Module;
        const string relative = "selected file.txt";
        string selected = repository.CreateRepoFile(relative, "fixture");
        repository.CreateRepoFile("other file.txt", "keep");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IFilePromptCreator)).Returns(new FilePromptCreator());
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        TestGitModuleControl control = new(ScriptOptionsProviderBase.Default) { UICommandsSource = source };
        using InitializedTestForm owner = new() { Content = control };
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(new Uri(selected));
        int requests = 0;
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
            Task.FromResult<IReadOnlyList<IStorageFile>>(++requests == 1 ? [] : [file]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable picker = FileRevealTests.InstallStorageFactory(factory);
        using IDisposable boxes = DialogTestSupport.UseNativeMessageBoxes();
        using IDisposable acknowledge = DialogTestSupport.OnMessageBoxOpened(box =>
            box.ClickControl(box.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "OK"))));
        Exception? failure = null;
        bool approve = route != "escape";
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormFilePrompt>((prompt, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    prompt.Owner.Should().BeSameAs(owner);
                    TextBox input = prompt.FindControl<TextBox>("txtFilePath")!;
                    Button browse = prompt.FindControl<Button>("btnBrowse")!;
                    Button okay = prompt.FindControl<Button>("btnOk")!;
                    input.IsFocused.Should().BeTrue();
                    okay.IsDefault.Should().BeTrue();
                    prompt.PressKey(Key.Tab, PhysicalKey.Tab);
                    browse.IsFocused.Should().BeTrue();
                    prompt.PressKey(Key.Enter, PhysicalKey.Enter);
                    input.Text.Should().BeNullOrEmpty();
                    if (approve)
                    {
                        prompt.ClickControl(browse);
                        input.Text.Should().Contain(selected);
                        prompt.ClickControl(input);
                        if (route == "keyboard")
                        {
                            prompt.PressKey(Key.Enter, PhysicalKey.Enter);
                        }
                        else
                        {
                            prompt.ClickControl(okay);
                        }
                    }
                    else
                    {
                        prompt.PressKey(Key.Escape, PhysicalKey.Escape);
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
                    prompt.Close();
                }
            }));
        owner.Show();
        try
        {
            ScriptInfo script = new() { Name = "Stage selected path", Command = "{git}", Arguments = "add -- {UserFiles}" };
            ScriptsManager.ScriptRunner.RunScript(script, control, commands, ScriptOptionsProviderBase.Default).Should().Be(approve);
            failure.Should().BeNull();
            requests.Should().Be(approve ? 2 : 1);
            string[] staged = module.GitExecutable.GetOutput("diff --cached --name-only --no-ext-diff")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            staged.Should().Equal(approve ? [relative] : []);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void File_prompt_from_the_registered_factory_should_keep_the_designer_client_height()
    {
        using AppSettingsTestScope settings = new();
        using ServiceContainer services = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
        services.AddService<IGitExecutorProvider>(Substitute.For<IGitExecutorProvider>());
        services.AddService<GitCommands.UserRepositoryHistory.IRepositoryDescriptionProvider>(new GitCommands.UserRepositoryHistory.RepositoryDescriptionProvider(new GitCommands.Git.GitDirectoryResolver(new System.IO.Abstractions.FileSystem())));
        GitUI.ServiceContainerRegistry.RegisterServices(services);
        using IUserInputPrompt input = services.GetRequiredService<IFilePromptCreator>().Create();
        FormFilePrompt prompt = input.Should().BeOfType<FormFilePrompt>().Subject;
        try
        {
            prompt.Show();
            Dispatcher.UIThread.RunJobs();

            prompt.MinWidth.Should().Be(450);
            prompt.MaxWidth.Should().Be(800);
            prompt.MinHeight.Should().Be(78);
            prompt.MaxHeight.Should().Be(78);
            prompt.Bounds.Height.Should().Be(78);
            prompt.FindControl<TextBox>("txtFilePath")!.IsFocused.Should().BeTrue();
            prompt.Width = 700;
            prompt.Height = 150;
            Dispatcher.UIThread.RunJobs();
            prompt.UpdateLayout();
            prompt.Bounds.Width.Should().Be(700);
            prompt.Bounds.Height.Should().Be(78);
        }
        finally
        {
            prompt.Close();
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(true)]
    [TestCase(false)]
    public void File_prompt_should_browse_from_the_current_directory_and_preserve_quoted_file_arguments(bool select)
    {
        using JoinableTaskContextTestScope threading = new();
        string currentPath = Environment.CurrentDirectory;
        string firstPath = Path.Combine(Path.GetTempPath(), "first script file.txt");
        string secondPath = Path.Combine(Path.GetTempPath(), "second script file.txt");
        IStorageFolder currentDirectory = Substitute.For<IStorageFolder>();
        currentDirectory.Path.Returns(new Uri(currentPath));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(path =>
            string.Equals(Path.TrimEndingDirectorySeparator(path.LocalPath), currentPath, StringComparison.OrdinalIgnoreCase)))
            .Returns(currentDirectory);
        IStorageFile firstFile = Substitute.For<IStorageFile>();
        firstFile.Path.Returns(new Uri(firstPath));
        IStorageFile secondFile = Substitute.For<IStorageFile>();
        secondFile.Path.Returns(new Uri(secondPath));
        FilePickerOpenOptions? request = null;
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(options => request = options))
            .Returns(Task.FromResult<IReadOnlyList<IStorageFile>>(select ? [firstFile, secondFile] : []));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormFilePrompt form = new();
        TextBox pathInput = form.FindControl<TextBox>("txtFilePath")!;
        const string previousInput = "previous-selection.txt";
        pathInput.Text = previousInput;
        try
        {
            form.Show();
            form.FindControl<Button>("btnBrowse")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            request.Should().NotBeNull();
            request!.SuggestedStartLocation.Should().BeSameAs(currentDirectory);
            request.AllowMultiple.Should().BeTrue();
            form.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            form.UserInput.Should().Be(select ? $"\"{firstPath}\" \"{secondPath}\"" : previousInput);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accepted")]
    [TestCase("blocked edit")]
    [TestCase("dismissed")]
    [TestCase("blocked repeat")]
    public async Task File_prompt_should_block_input_and_discard_results_after_close(string change)
    {
        using JoinableTaskContextTestScope threading = new();
        string selectedPath = Path.Combine(Path.GetTempPath(), "selected script file.txt");
        Uri selectedUri = new(selectedPath);
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int pickerCalls = 0;
        TaskCompletionSource<IReadOnlyList<IStorageFile>> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(selectedUri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFileFromPathAsync(selectedUri).Returns(file);
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(_ => MarkPickerOpened())).Returns(selection.Task);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        using FormFilePrompt form = new();
        TextBox input = form.FindControl<TextBox>("txtFilePath")!;
        input.Text = "previous input";
        try
        {
            form.Show();
            Button browse = form.FindControl<Button>("btnBrowse")!;
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (change == "blocked edit")
            {
                form.TypeText(input, "blocked");
                input.Text.Should().Be("previous input");
            }
            else if (change == "dismissed")
            {
                form.Close();
            }
            else if (change == "blocked repeat")
            {
                form.ClickControl(browse);
            }

            selection.SetResult([file]);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            pickerCalls.Should().Be(1);
            string expected = change == "dismissed" ? "previous input" : selectedPath.Quote();
            input.Text.Should().Be(expected);
            if (change != "dismissed")
            {
                form.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                form.UserInput.Should().Be(expected);
            }
            else
            {
                form.UserInput.Should().BeEmpty();
            }
        }
        finally
        {
            selection.TrySetResult([]);
            if (form.IsVisible)
            {
                form.Close();
            }
        }

        void MarkPickerOpened()
        {
            pickerCalls++;
            opened.TrySetResult();
        }
    }

    [AvaloniaTest]
    public void File_prompt_should_cancel_an_empty_value()
    {
        FormFilePrompt prompt = new();

        prompt.FindControl<Button>("btnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        prompt.UserInput.Should().BeEmpty();
        prompt.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
    }

    [AvaloniaTest]
    public void File_prompt_should_retain_the_original_translation_keys()
    {
        FormFilePrompt prompt = new();
        ITranslation translation = NSubstitute.Substitute.For<ITranslation>();

        prompt.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormFilePrompt), "$this", "Text", "Select script files");
        translation.Received(1).AddTranslationItem(nameof(FormFilePrompt), "btnBrowse", "Text", "Browse...");
        translation.Received(1).AddTranslationItem(nameof(FormFilePrompt), "btnOk", "Text", "&OK");
        translation.Received(1).AddTranslationItem(nameof(FormFilePrompt), "lblSelectFiles", "Text", "Select file(s)");
    }

    [AvaloniaTest]
    public void File_prompt_should_apply_the_current_language_during_construction()
    {
        using TranslationTestScope translation = new("Spanish");
        using FormFilePrompt prompt = new();

        prompt.Title.Should().Be("Seleccionar archivos de script");
        prompt.FindControl<Button>("btnBrowse")!.Content.Should().Be("Examinar...");
        prompt.FindControl<Button>("btnOk")!.Content.Should().Be("_Aceptar");
        prompt.FindControl<TextBlock>("lblSelectFiles")!.Text.Should().Be("Selecciona archivo(s)");
    }

    [AvaloniaTest]
    public void Quick_string_selector_should_sort_and_preselect_the_first_value()
    {
        using FormQuickItemSelector designer = new();
        ITranslation translation = Substitute.For<ITranslation>();
        designer.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(nameof(FormQuickGitRefSelector), "btnAction", "Text", "Action");
        translation.DidNotReceive().AddTranslationItem(Arg.Any<string>(), "$this", "Text", Arg.Any<string>());
        using FormQuickStringSelector selector = new();

        selector.Init(["zeta", "alpha"]);
        selector.Show();
        selector.UpdateLayout();

        selector.FindControl<Button>("btnAction")!.Content.Should().Be("Select");
        selector.SelectedString.Should().Be("alpha");
        ListBox list = selector.FindControl<ListBox>("lbxRefs")!;
        ListBoxItem[] rows = [.. list.Items.Cast<ListBoxItem>()];
        rows.Select(row => row.Content).Should().Equal("alpha", "zeta");
        rows.Should().OnlyContain(row => row.Bounds.Height > 0);
        ScrollViewer scrollViewer = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
        scrollViewer.Extent.Height.Should().BeLessThanOrEqualTo(scrollViewer.Viewport.Height);
    }

    [AvaloniaTest]
    public void Quick_string_selector_should_cancel_only_on_unmodified_escape()
    {
        using InitializedTestForm owner = new();
        using FormQuickStringSelector selector = new();
        selector.Init(["zeta", "alpha"]);
        owner.Show();
        bool survivedModifiedEscape = false;
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    selector.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, keySymbol: null);
                    survivedModifiedEscape = selector.IsVisible;
                    if (survivedModifiedEscape)
                    {
                        selector.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                    }
                }
                finally
                {
                    if (selector.IsVisible)
                    {
                        selector.Close();
                    }
                }
            }, DispatcherPriority.Loaded);

            selector.ShowDialog((WinFormsShims.IWin32Window)owner).Should().Be(WinFormsShims.DialogResult.Cancel);
            survivedModifiedEscape.Should().BeTrue();
            selector.SelectedString.Should().Be("alpha");
        }
        finally
        {
            owner.Close();
        }
    }

    [Test]
    public void PowerShell_launcher_should_select_the_native_executable_name()
    {
        PowerShellHelper.GetExecutableName().Should().Be(OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh");
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task PowerShell_launcher_should_run_in_the_fixture_with_the_requested_window_mode(bool background)
    {
        using GitModuleTestHelper repository = new("powershell-test");
        string directory = Path.TrimEndingDirectorySeparator(repository.Module.WorkingDir);
        const string marker = "GITEXTENSIONS_PARITY_POWERSHELL";
        string[] variableNames = [marker, "PATH", "HOME", "DISPLAY", "SSH_ASKPASS", "SSH_ASKPASS_REQUIRE"];
        Dictionary<string, string?> previous = variableNames.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        string output = Path.Combine(directory, "script-result.txt");
        try
        {
            Environment.SetEnvironmentVariable(marker, "fixture argument");
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(repository.Module);
            commands.GetService(typeof(ISimplePromptCreator)).Returns(new SimplePromptCreator());
            using InitializedTestForm owner = new();
            owner.Show();
            Exception? promptFailure = null;
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<SimplePrompt>((prompt, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        prompt.Owner.Should().BeSameAs(owner);
                        TextBox input = prompt.FindControl<TextBox>("txtUserInput")!;
                        input.IsFocused.Should().BeTrue();
                        prompt.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                        prompt.KeyTextInput("approved");
                        if (background)
                        {
                            prompt.ClickControl(prompt.FindControl<Button>("btnOk")!);
                        }
                        else
                        {
                            prompt.PressKey(Key.Enter, PhysicalKey.Enter);
                        }
                    }
                    catch (Exception ex)
                    {
                        promptFailure = ex;
                        prompt.Close();
                    }
                }));
            ScriptInfo script = new()
            {
                Name = "Record PowerShell invocation",
                Command = "Set-Content",
                Arguments = "-LiteralPath 'script-result.tmp' -Value @((Get-Location).Path, $env:GITEXTENSIONS_PARITY_POWERSHELL, [Environment]::CommandLine, '{UserInput:Value=initial}'); Move-Item -LiteralPath 'script-result.tmp' -Destination 'script-result.txt'; exit 0",
                IsPowerShell = true,
                RunInBackground = background
            };

            ScriptsManager.ScriptRunner.RunScript(script, owner, commands, ScriptOptionsProviderBase.Default).Should().BeTrue();
            promptFailure.Should().BeNull();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
            string[] lines = [];
            while (lines.Length != 4)
            {
                await Task.Delay(20, deadline.Token);
                if (File.Exists(output))
                {
                    lines = await File.ReadAllLinesAsync(output, deadline.Token);
                }
            }

            Path.TrimEndingDirectorySeparator(lines[0]).Should().Be(directory);
            lines[1].Should().Be("fixture argument");
            lines[2].Should().Contain("-Command").And.Contain("Set-Content");
            lines[2].Contains("-NoExit", StringComparison.OrdinalIgnoreCase).Should().Be(!background);
            lines[3].Should().Be("approved");
            owner.Close();
        }
        finally
        {
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Test]
    public void Script_options_provider_should_supply_selected_paths_and_caret_position()
    {
        ScriptOptionsProvider provider = new(
            () => ["src/file one.cs", "README.md"],
            () => 17,
            () => 4);

        provider.GetValues("SelectedRelativePaths").Should().Equal(
            "src/file one.cs".EscapeForCommandLine(),
            "README.md".EscapeForCommandLine());
        provider.GetValues("LineNumber").Should().Equal("17");
        provider.GetValues("ColumnNumber").Should().Equal("4");
    }

    [AvaloniaTest]
    [NUnit.Framework.Category("P8.6h.3b.2b.2b.2b.4")]
    public void User_script_context_menu_should_keep_direct_and_nested_scripts_separate()
    {
        ScriptInfo nested = new() { Name = "Nested_script", HotkeyCommandIdentifier = 9001 };
        ScriptInfo direct = new() { Name = "&Direct_script", HotkeyCommandIdentifier = 9002, AddToRevisionGridContextMenu = true };
        ScriptInfo disabled = new() { Name = "Disabled", HotkeyCommandIdentifier = 9003, Enabled = false };
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        scriptsManager.GetScripts().Returns(new BindingList<ScriptInfo>([nested, direct, disabled]));
        IHotkeySettingsLoader hotkeyLoader = Substitute.For<IHotkeySettingsLoader>();
        hotkeyLoader.LoadHotkeys(FormSettings.HotkeySettingsName).Returns(
            [new HotkeyCommand(9002, direct.GetDisplayName()) { KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.D }]);
        using ServiceContainer services = new();
        services.AddService(typeof(IScriptsManager), scriptsManager);
        services.AddService(typeof(IHotkeySettingsLoader), hotkeyLoader);
        MenuItem host = new() { Header = "Run script" };
        MenuItem tail = new() { Header = "Tail" };
        ContextMenu menu = new() { Items = { host, tail } };
        List<int> invoked = [];

        bool added = menu.AddUserScripts(host, Invoke, script => script.AddToRevisionGridContextMenu, services);

        added.Should().BeTrue();
        menu.Items.OfType<MenuItem>().Select(item => item.Header).Should().Equal("Run script", "_Direct__script", "Tail");
        host.Items.OfType<MenuItem>().Select(item => item.Header).Should().Equal("Nested__script");
        MenuItem directItem = menu.Items.OfType<MenuItem>().ElementAt(1);
        directItem.InputGesture.Should().BeEquivalentTo(new KeyGesture(Key.D, KeyModifiers.Control));
        directItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        invoked.Should().Equal(9002);

        menu.RemoveUserScripts(host);
        host.IsVisible.Should().BeFalse();
        host.IsEnabled.Should().BeFalse();
        menu.Items.Should().Equal(host, tail);

        bool Invoke(int id)
        {
            invoked.Add(id);
            return true;
        }
    }

    [AvaloniaTest]
    public void Git_module_form_should_dispatch_script_hotkey_commands_through_the_shared_runner()
    {
        const int scriptId = 9123;
        ScriptInfo script = new() { HotkeyCommandIdentifier = scriptId, Name = "Test script", Command = "git" };
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        IScriptsRunner scriptsRunner = Substitute.For<IScriptsRunner>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IScriptsManager)).Returns(scriptsManager);
        commands.GetService(typeof(IScriptsRunner)).Returns(scriptsRunner);
        scriptsManager.GetScript(scriptId).Returns(script);
        scriptsRunner.RunScript(script, Arg.Any<IWin32Window>(), commands, Arg.Any<IScriptOptionsProvider>()).Returns(true);
        TestGitModuleForm form = new(commands);

        form.Dispatch(scriptId).Should().BeTrue();

        scriptsRunner.Received(1).RunScript(script, form, commands, Arg.Is<IScriptOptionsProvider>(provider => provider == ScriptOptionsProviderBase.Default));
    }

    [AvaloniaTest]
    public void Git_module_control_should_dispatch_scripts_with_its_nearest_option_provider()
    {
        const int scriptId = 9125;
        ScriptInfo script = new() { HotkeyCommandIdentifier = scriptId, Name = "Control script", Command = "git" };
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        IScriptsRunner scriptsRunner = Substitute.For<IScriptsRunner>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        commands.GetService(typeof(IScriptsManager)).Returns(scriptsManager);
        commands.GetService(typeof(IScriptsRunner)).Returns(scriptsRunner);
        scriptsManager.GetScript(scriptId).Returns(script);
        scriptsRunner.RunScript(script, Arg.Any<IWin32Window>(), commands, Arg.Any<IScriptOptionsProvider>()).Returns(true);
        ScriptOptionsProvider provider = new(() => ["selected.txt"], () => 3, () => 8);
        TestGitModuleControl control = new(provider) { UICommandsSource = source };

        control.Dispatch(scriptId).Should().BeTrue();

        scriptsRunner.Received(1).RunScript(script, control, commands, provider);
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void Git_module_form_should_dispatch_configured_user_script_hotkeys(bool scriptRan)
    {
        const int scriptId = 9124;
        ScriptInfo script = new() { HotkeyCommandIdentifier = scriptId, Name = "Hotkey script", Command = "git" };
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        IScriptsRunner scriptsRunner = Substitute.For<IScriptsRunner>();
        IHotkeySettingsLoader hotkeyLoader = Substitute.For<IHotkeySettingsLoader>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IScriptsManager)).Returns(scriptsManager);
        commands.GetService(typeof(IScriptsRunner)).Returns(scriptsRunner);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(hotkeyLoader);
        scriptsManager.GetScript(scriptId).Returns(script);
        hotkeyLoader.LoadHotkeys(FormSettings.HotkeySettingsName).Returns(
            [new HotkeyCommand(scriptId, script.GetDisplayName()) { KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.D7 }]);
        scriptsRunner.RunScript(script, Arg.Any<IWin32Window>(), commands, Arg.Any<IScriptOptionsProvider>()).Returns(scriptRan);
        TestGitModuleForm form = new(commands);

        form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D7).Should().BeTrue();

        scriptsRunner.Received(1).RunScript(script, form, commands, ScriptOptionsProviderBase.Default);
    }

    private sealed class TestGitModuleForm : GitUI.GitModuleForm
    {
        public TestGitModuleForm(IGitUICommands commands)
            : base(commands, enablePositionRestore: false)
        {
            HotkeysEnabled = true;
        }

        public bool Dispatch(int command)
            => ExecuteCommand(command);
    }

    private sealed class TestGitModuleControl : GitUI.GitModuleControl
    {
        private readonly IScriptOptionsProvider _provider;

        public TestGitModuleControl(IScriptOptionsProvider provider)
        {
            _provider = provider;
            InitializeComplete();
        }

        public bool Dispatch(int command)
            => ExecuteCommand(command);

        protected override IScriptOptionsProvider GetScriptOptionsProvider()
            => _provider;
    }
}
