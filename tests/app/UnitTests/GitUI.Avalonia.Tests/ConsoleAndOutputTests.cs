using System.ComponentModel.Design;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.Models;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ConsoleAndOutputTests
{
    private AppSettingsTestScope _settingsScope = null!;

    private int _originalOutputHistoryDepth;
    private bool _originalOutputHistoryPanelVisible;
    private bool _originalShowConsoleTab;
    private bool _originalShowOutputHistoryAsTab;
    private string? _originalSerializedHotkeys;
    private WinFormsShims.Font? _originalConsoleFont;

    [SetUp]
    public void SetUp()
    {
        _settingsScope = new AppSettingsTestScope();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _originalOutputHistoryDepth = AppSettings.OutputHistoryDepth.Value;
        _originalOutputHistoryPanelVisible = AppSettings.OutputHistoryPanelVisible.Value;
        _originalShowConsoleTab = AppSettings.ShowConEmuTab.Value;
        _originalShowOutputHistoryAsTab = AppSettings.ShowOutputHistoryAsTab.Value;
        _originalSerializedHotkeys = AppSettings.SerializedHotkeys;
        _originalConsoleFont = AppSettings.ConEmuConsoleFont;

        AppSettings.OutputHistoryDepth.Value = 3;
        AppSettings.OutputHistoryPanelVisible.Value = false;
        AppSettings.ShowConEmuTab.Value = true;
        AppSettings.ShowOutputHistoryAsTab.Value = true;
        AppSettings.SerializedHotkeys = string.Empty;
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            AppSettings.OutputHistoryDepth.Value = _originalOutputHistoryDepth;
            AppSettings.OutputHistoryPanelVisible.Value = _originalOutputHistoryPanelVisible;
            AppSettings.ShowConEmuTab.Value = _originalShowConsoleTab;
            AppSettings.ShowOutputHistoryAsTab.Value = _originalShowOutputHistoryAsTab;
            AppSettings.SerializedHotkeys = _originalSerializedHotkeys!;
            AppSettings.ConEmuConsoleFont = _originalConsoleFont;
        }
        finally
        {
            _settingsScope.Dispose();
        }
    }

    [AvaloniaTest]
    public async Task Plain_text_console_should_run_the_platform_shell_and_accept_input()
    {
        AppSettings.ConEmuConsoleFont = new WinFormsShims.Font(
            "Courier New",
            13,
            WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleEmulatorsRegistry registry = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>();
        registry.AvailableConsoleEmulators.Should().ContainSingle();

        IConsoleShellRunner shell = registry.CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            shell.StartShell(Path.GetTempPath());
            TextBox input = shell.Control.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "ConsoleInput");
            TextEditor output = shell.Control.GetVisualDescendants().OfType<TextEditor>().Single(control => control.Name == "ConsoleOutput");
            output.Options.EnableHyperlinks.Should().BeTrue();
            output.Options.EnableEmailHyperlinks.Should().BeTrue();
            output.Options.RequireControlModifierForHyperlinkClick.Should().BeFalse();
            output.FontFamily.Name.Should().Be("Courier New");
            output.FontSize.Should().BeApproximately(13 * 96d / 72d, 0.001d);
            output.FontWeight.Should().Be(FontWeight.Bold);
            output.FontStyle.Should().Be(FontStyle.Italic);
            input.FontFamily.Name.Should().Be("Courier New");
            input.FontSize.Should().BeApproximately(13 * 96d / 72d, 0.001d);
            input.FontWeight.Should().Be(FontWeight.Bold);
            input.FontStyle.Should().Be(FontStyle.Italic);
            input.Text = "echo gitextensions-console-ready";
            input.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
            });

            await WaitUntilAsync(() => output.Text?.Contains("gitextensions-console-ready", StringComparison.Ordinal) is true);
            shell.IsShellRunning.Should().BeTrue();
            input.Text.Should().BeEmpty();
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    public void Plain_text_command_output_should_use_the_monospace_font_without_a_console_override()
    {
        AppSettings.ConEmuConsoleFont = null;
        AppSettings.MonospaceFont = new WinFormsShims.Font(
            "Courier New",
            17,
            WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleEmulatorsRegistry registry = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>();
        IConsoleCommandRunner runner = registry.CreateCommandController();
        using IDisposable lifetime = (IDisposable)runner;
        TextEditor output = (TextEditor)((ContentControl)runner.Control).Content!;

        output.FontFamily.Name.Should().Be("Courier New");
        output.FontSize.Should().BeApproximately(17 * 96d / 72d, 0.001d);
        output.FontWeight.Should().Be(FontWeight.Bold);
        output.FontStyle.Should().Be(FontStyle.Italic);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Plain_text_command_output_should_send_link_activations_to_the_application_shell(bool launchThrows)
    {
        System.Reflection.FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField(
            "_osShell", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        System.Reflection.FieldInfo messageBoxField = typeof(WinFormsShims.ShimHost).GetField(
            "_messageBoxHost", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        object? previousMessageBox = messageBoxField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        const string link = "https://example.invalid/path?q=value";
        const string error = "The desktop shell failed.";
        if (launchThrows)
        {
            shell.TryLaunch(link, WinFormsShims.OsShellLaunchKind.OpenUri).Throws(new InvalidOperationException(error));
        }
        else
        {
            shell.TryLaunch(link, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        }

        WinFormsShims.ShimHost.OsShell = shell;
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            using ServiceContainer serviceContainer = CreateServiceContainer();
            IConsoleEmulatorsRegistry registry = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>();
            IConsoleCommandRunner runner = registry.CreateCommandController();
            using IDisposable lifetime = (IDisposable)runner;
            TextEditor output = (TextEditor)((ContentControl)runner.Control).Content!;
            OpenUriRoutedEventArgs args = new(new Uri(link)) { RoutedEvent = VisualLineLinkText.OpenUriEvent };

            output.TextArea.TextView.RaiseEvent(args);

            shell.Received(1).TryLaunch(link, WinFormsShims.OsShellLaunchKind.OpenUri);
            args.Handled.Should().BeTrue("the native link has already been forwarded to the application launcher");
            if (launchThrows)
            {
                messages.Received(1).Show(
                    Arg.Any<WinFormsShims.IWin32Window?>(),
                    error,
                    Arg.Any<string>(),
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error,
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
            }
            else
            {
                messages.ReceivedCalls().Should().BeEmpty();
            }
        }
        finally
        {
            shellField.SetValue(null, previousShell);
            messageBoxField.SetValue(null, previousMessageBox);
        }
    }

    [AvaloniaTest]
    public void Output_history_should_send_link_activations_to_the_application_shell()
    {
        System.Reflection.FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField(
            "_osShell", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        const string link = "https://example.invalid/history";
        shell.TryLaunch(link, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        try
        {
            IOutputHistoryProvider provider = Substitute.For<IOutputHistoryProvider>();
            provider.History.Returns(link);
            provider.Enabled.Returns(true);
            OutputHistoryControl control = new();
            using OutputHistoryTabController controller = new(provider, control, new TabControl(), "Output");

            OpenUriRoutedEventArgs args = new(new Uri(link)) { RoutedEvent = VisualLineLinkText.OpenUriEvent };
            control.TextBox.TextArea.TextView.RaiseEvent(args);

            shell.Received(1).TryLaunch(link, WinFormsShims.OsShellLaunchKind.OpenUri);
            args.Handled.Should().BeTrue();
        }
        finally
        {
            shellField.SetValue(null, previousShell);
        }
    }

    [AvaloniaTest]
    public void Output_history_service_should_format_notify_and_clear_history()
    {
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IOutputHistoryProvider provider = serviceContainer.GetRequiredService<IOutputHistoryProvider>();
        IOutputHistoryRecorder recorder = serviceContainer.GetRequiredService<IOutputHistoryRecorder>();
        int notifications = 0;
        provider.HistoryChanged += (_, _) => notifications++;

        recorder.RecordHistory(new RunProcessInfo(
            "git",
            "status",
            "\u001b[31mfailed\u001b[0m",
            new DateTime(2026, 7, 18, 12, 34, 0)));

        provider.Enabled.Should().BeTrue();
        provider.History.Should().Contain("git status").And.Contain("failed").And.NotContain("\u001b[");
        notifications.Should().Be(1);

        provider.ClearHistory();
        provider.History.Should().Be($"###{Environment.NewLine}");
        notifications.Should().Be(2);
    }

    [AvaloniaTest]
    public void Output_history_control_should_reuse_the_existing_translation_keys()
    {
        OutputHistoryControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem(
                nameof(OutputHistoryControl),
                "tsmiCopy",
                "Text",
                Arg.Any<Func<string?>>())
            .Returns("&Copy translated");

        control.AddTranslationItems(translation);
        control.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(OutputHistoryControl), "tsmiCopy", "Text", "&Copy");
        translation.Received(1).AddTranslationItem(nameof(OutputHistoryControl), "tsmiClear", "Text", "C&lear");
        control.tsmiCopy.Header.Should().Be("_Copy translated");
        control.TextBox.Options.EnableHyperlinks.Should().BeTrue();
        control.TextBox.Options.EnableEmailHyperlinks.Should().BeTrue();
        control.TextBox.Options.RequireControlModifierForHyperlinkClick.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Output_history_should_use_the_configured_fixed_width_font()
    {
        WinFormsShims.Font fixedWidth = AppSettings.FixedWidthFont;
        WinFormsShims.Font monospace = AppSettings.MonospaceFont;
        try
        {
            AppSettings.FixedWidthFont = new WinFormsShims.Font(
                "Courier New",
                16,
                WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
            AppSettings.MonospaceFont = new WinFormsShims.Font("Cascadia Mono", 10);
            OutputHistoryControl control = new();

            control.TextBox.FontFamily.Name.Should().Be("Courier New");
            control.TextBox.FontSize.Should().BeApproximately(16 * 96d / 72d, 0.001d);
            control.TextBox.FontWeight.Should().Be(FontWeight.Bold);
            control.TextBox.FontStyle.Should().Be(FontStyle.Italic);
        }
        finally
        {
            AppSettings.FixedWidthFont = fixedWidth;
            AppSettings.MonospaceFont = monospace;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Output_history_panel_should_restore_its_visible_height_without_revealing_a_hidden_panel()
    {
        AppSettings.ShowOutputHistoryAsTab.Value = false;
        AppSettingsPath settings = new("FormBrowse.Avalonia");
        string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
        Dictionary<string, string?> previousInput = suffixes.ToDictionary(suffix => "LeftSplitContainer_" + suffix, suffix => settings.GetValue("LeftSplitContainer_" + suffix));
        try
        {
            settings.SetValue("LeftSplitContainer_Size", "6");
            settings.SetValue("LeftSplitContainer_Distance", "225");
            settings.SetValue("LeftSplitContainer_Dpi", null);
            settings.SetValue("LeftSplitContainer_Panel1Collapsed", "false");
            settings.SetValue("LeftSplitContainer_Panel2Collapsed", "true");
            using ServiceContainer serviceContainer = CreateServiceContainer();
            using FormBrowse form = CreateForm(serviceContainer);
            Dictionary<string, string?> previous = form.GetTestAccessor().SplitterManager.GetTestAccessor().Splitters
                .SelectMany(splitter => suffixes.Select(suffix => splitter.DistanceSettingsKey[..^"Distance".Length] + suffix))
                .ToDictionary(key => key, settings.GetValue);
            foreach ((string key, string? value) in previousInput)
            {
                previous[key] = value;
            }

            try
            {
                form.Show();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                OutputHistoryPanelController controller = (OutputHistoryPanelController)typeof(FormBrowse)
                    .GetField("_outputHistoryController", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(form)!;
                Border host = form.outputHistoryPanelHost;
                Grid parent = form.mainContentGrid;
                host.IsVisible.Should().BeFalse();
                parent.RowDefinitions[2].Height.Value.Should().Be(0);
                controller.FocusAndToggleIfPanel().Should().BeTrue();
                host.IsVisible.Should().BeTrue();
                parent.RowDefinitions[2].Height.Value.Should().Be(225);
            }
            finally
            {
                form.Close();
                foreach ((string key, string? value) in previous)
                {
                    settings.SetValue(key, value);
                }
            }
        }
        finally
        {
            foreach ((string key, string? value) in previousInput)
            {
                settings.SetValue(key, value);
            }
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void FormBrowse_should_host_console_and_output_tabs_and_refresh_output()
    {
        using ServiceContainer serviceContainer = CreateServiceContainer();
        FormBrowse form = CreateForm(serviceContainer);
        try
        {
            form.Show();
            TabItem consoleTab = form.CommitInfoTabControl.Items
                .OfType<TabItem>()
                .Single(tab => Equals(tab.Header, "Console"));
            TabItem outputTab = form.CommitInfoTabControl.Items
                .OfType<TabItem>()
                .Single(tab => tab.Name == "OutputHistoryTab");
            OutputHistoryControl outputControl = (OutputHistoryControl)outputTab.Content!;
            outputControl.Margin.Should().Be(new Thickness(1, 0, 1, 1));
            outputControl.TextBox.BorderThickness.Should().Be(new Thickness(2));

            consoleTab.Content.Should().BeNull("the shell is created only when its tab is selected");
            outputTab.Header.Should().Be("Output");

            serviceContainer.GetRequiredService<IOutputHistoryRecorder>().RecordHistory("recorded output");
            Dispatcher.UIThread.RunJobs();
            outputControl.TextBox.Text.Should().Contain("recorded output");
            outputControl.TextBox.CaretOffset.Should().Be(outputControl.TextBox.Text.Length);

            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D9).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(outputTab);
            outputControl.TextBox.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
            CaptureSurface surface = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize((int)form.Bounds.Width, (int)form.Bounds.Height));
            Descendants(surface.Root).Should().Contain(node => node.Name == "OutputHistoryControl");
            CaptureNode editor = Descendants(surface.Root)
                .Single(node => node.FieldName == "TextBox" && node.Type == "RichTextBox");
            editor.ClientSizeDip.Width.Should().Be(editor.BoundsDip.Width - 4);
            editor.ClientSizeDip.Height.Should().Be(editor.BoundsDip.Height - 4);

            outputControl.tsmiClear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            outputControl.TextBox.Text.Should().Be($"###{Environment.NewLine}");
        }
        finally
        {
            form.Close();
        }

        static IEnumerable<CaptureNode> Descendants(CaptureNode node)
        {
            yield return node;
            foreach (CaptureNode child in node.Children)
            {
                foreach (CaptureNode descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    public void FormBrowse_console_hotkey_should_create_the_shell_lazily_and_focus_its_input()
    {
        using ServiceContainer serviceContainer = CreateServiceContainer();
        FormBrowse form = CreateForm(serviceContainer);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            TabItem consoleTab = form.CommitInfoTabControl.Items
                .OfType<TabItem>()
                .Single(tab => Equals(tab.Header, "Console"));
            consoleTab.Content.Should().BeNull();

            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D6).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();

            form.CommitInfoTabControl.SelectedItem.Should().BeSameAs(consoleTab);
            TextBox input = ((Control)consoleTab.Content!).GetVisualDescendants()
                .OfType<TextBox>()
                .Single(control => control.Name == "ConsoleInput");
            input.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormBrowse_should_toggle_output_panel_when_tab_mode_is_disabled()
    {
        AppSettings.ShowOutputHistoryAsTab.Value = false;
        using ServiceContainer serviceContainer = CreateServiceContainer();
        FormBrowse form = CreateForm(serviceContainer);
        try
        {
            form.Show();
            form.CommitInfoTabControl.Items
                .OfType<TabItem>()
                .Should().NotContain(tab => tab.Name == "OutputHistoryTab");
            form.outputHistoryPanelHost.IsVisible.Should().BeFalse();

            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D9).Should().BeTrue();
            AppSettings.OutputHistoryPanelVisible.Value.Should().BeTrue();
            form.outputHistoryPanelHost.IsVisible.Should().BeTrue();
            form.mainContentGrid.RowDefinitions[2].Height.Value.Should().BeGreaterThan(0);

            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D9).Should().BeTrue();
            AppSettings.OutputHistoryPanelVisible.Value.Should().BeFalse();
            form.outputHistoryPanelHost.IsVisible.Should().BeFalse();
            form.mainContentGrid.RowDefinitions[2].Height.Value.Should().Be(0);
        }
        finally
        {
            form.Close();
        }
    }

    private static ServiceContainer CreateServiceContainer()
    {
        ServiceContainer serviceContainer = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(serviceContainer);
        serviceContainer.AddService<IGitExecutorProvider>(Substitute.For<IGitExecutorProvider>());
        serviceContainer.AddService<ILinkFactory>(Substitute.For<ILinkFactory>());
        serviceContainer.AddService<GitCommands.UserRepositoryHistory.IRepositoryDescriptionProvider>(new GitCommands.UserRepositoryHistory.RepositoryDescriptionProvider(new GitCommands.Git.GitDirectoryResolver(new System.IO.Abstractions.FileSystem())));
        GitUI.ServiceContainerRegistry.RegisterServices(serviceContainer);
        return serviceContainer;
    }

    private static FormBrowse CreateForm(ServiceContainer serviceContainer)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.IsValidGitWorkingDir().Returns(true);
        GitModuleTestStub.ConfigureEmptyRepositoryReads(module);

        IAppTitleGenerator appTitleGenerator = Substitute.For<IAppTitleGenerator>();
        appTitleGenerator.Generate(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>()).Returns("Git Extensions");
        serviceContainer.AddService<IAppTitleGenerator>(appTitleGenerator);

        ILockableNotifier notifier = Substitute.For<ILockableNotifier>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(notifier);
        commands.GetService(Arg.Any<Type>()).Returns(call => serviceContainer.GetService(call.Arg<Type>()));
        return new FormBrowse(commands, new BrowseArguments());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the shell output should arrive before the timeout");
    }
}
