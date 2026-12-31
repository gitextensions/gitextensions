using System.ComponentModel.Design;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtensions.Platform;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Terminal;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.Models;
using GitUI.UserControls;
using Iciclecreek.Terminal;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Porta.Pty;
using ResourceManager;
using SkiaSharp;
using XTerm.Common;
using XTerm.Options;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ConsoleAndOutputTests
{
    private AppSettingsTestScope _settingsScope = null!;
    private DirectoryInfo _shellHome = null!;
    private string? _originalHome;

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
        _shellHome = Directory.CreateTempSubdirectory("gitextensions-console-home-");
        File.WriteAllText(Path.Combine(_shellHome.FullName, ".bashrc"), "PS1='${PWD##*/} \\$ '\n");
        File.WriteAllText(Path.Combine(_shellHome.FullName, ".bash_profile"), ". ~/.bashrc\n");
        _originalHome = Environment.GetEnvironmentVariable("HOME");
        string shellHome = OperatingSystem.IsWindows() ? "/" + _shellHome.FullName.ToPosixPath().Remove(1, 1) : _shellHome.FullName;
        Environment.SetEnvironmentVariable("HOME", shellHome);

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
        AppSettings.SerializedHotkeys.Value = string.Empty;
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
            AppSettings.SerializedHotkeys.Value = _originalSerializedHotkeys!;
            AppSettings.ConEmuConsoleFont = _originalConsoleFont;
        }
        finally
        {
            try
            {
                Environment.SetEnvironmentVariable("HOME", _originalHome);
                _shellHome.Delete(recursive: true);
            }
            finally
            {
                _settingsScope.Dispose();
            }
        }
    }

    [AvaloniaTest]
    public void CreateCommandController_should_use_the_monospace_font_for_redirected_process_output()
    {
        AppSettings.MonospaceFont = new WinFormsShims.Font("Courier New", 14, WinFormsShims.FontStyle.Bold);
        AppSettings.ConEmuConsoleFont = new WinFormsShims.Font("Consolas", 10, WinFormsShims.FontStyle.Italic);
        IConsoleCommandRunner runner = PlainTextConsoleEmulatorsRegistry.Instance.CreateCommandController();
        using (runner.Should().BeAssignableTo<IDisposable>().Which)
        {
            TextEditor output = runner.Control.Should().BeAssignableTo<ContentControl>().Which.Content
                .Should().BeAssignableTo<TextEditor>().Which;
            output.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
            output.FontSize.Should().BeApproximately(14 * 96d / 72d, 0.001d);
            output.FontWeight.Should().Be(FontWeight.Bold);
            output.FontStyle.Should().Be(FontStyle.Normal);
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
        AppSettings.ConsoleEmulatorName.Value = "PlainText";
        registry.AvailableConsoleEmulators.Should().Contain(emulator => emulator.Name == "PlainText");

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
            output.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
            output.FontSize.Should().BeApproximately(13 * 96d / 72d, 0.001d);
            output.FontWeight.Should().Be(FontWeight.Bold);
            output.FontStyle.Should().Be(FontStyle.Italic);
            input.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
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
    [TestCase("", false)]
    [TestCase("", true)]
    [TestCase("<Solarized Light>", false)]
    public async Task StartShell_should_draw_a_blinking_palette_cursor_and_follow_the_app_theme(string palette, bool darkAtStartup)
    {
        ThemeId originalTheme = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        AppSettings.ConsoleEmulatorName.Value = "EmbeddedTerminal";
        AppSettings.ConEmuStyle.Value = palette;
        AppSettings.ConEmuTerminal.Value = "bash";
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleShellRunner shell = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control, Width = 680, Height = 260 };
        try
        {
            AppSettings.ThemeVariations = [];
            AppSettings.ThemeId = darkAtStartup ? ThemeId.DefaultDark : ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(Path.GetTempPath());
            await WaitForPromptAsync(terminal);
            int pid = terminal.Pid;
            TerminalView view = terminal.GetVisualDescendants().OfType<TerminalView>().Single();
            await WaitUntilAsync(() => view.IsFocused);

            await AssertPaletteAsync(darkAtStartup);
            await WaitUntilAsync(() => !DrawsCursor(view, terminal.CursorColor));

            AppSettings.ThemeId = darkAtStartup ? ThemeId.DefaultLight : ThemeId.DefaultDark;
            AvaloniaThemeSettings.ApplyAppSettings();
            terminal.Pid.Should().Be(pid);
            host.KeyTextInput("echo typed");
            await WaitUntilAsync(() => terminal.CurrentLineText.EndsWith("echo typed", StringComparison.Ordinal));
            await AssertPaletteAsync(!darkAtStartup);

            using Process child = Process.GetProcessById(pid);
            await terminal.SendInputAsync("\rexit\r");
            await WaitUntilAsync(() => !shell.IsShellRunning);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            async Task AssertPaletteAsync(bool dark)
            {
                (string foreground, string background, string red) = (palette.Length == 0, dark) switch
                {
                    (true, true) => ("#C5C8C6", "#1D1F21", "#663333"),
                    (true, false) => ("#4D4D4C", "#FFFFFF", "#641414"),
                    _ => ("#073642", "#EEE8D5", "#CB4B16"),
                };
                ((ISolidColorBrush)terminal.Foreground!).Color.Should().Be(Color.Parse(foreground));
                ((ISolidColorBrush)terminal.Background!).Color.Should().Be(Color.Parse(background));
                terminal.CursorColor.Should().Be(Color.Parse(foreground));
                terminal.CursorColor.Should().NotBe(Color.Parse(background));
                terminal.CursorBlink.Should().BeTrue();
                terminal.Terminal.Options.Theme.Cursor.Should().Be(foreground);
                terminal.Terminal.Options.Theme.CursorAccent.Should().Be(background);
                terminal.Terminal.Options.Theme.Red.Should().Be(red);
                await WaitUntilAsync(() => DrawsCursor(view, terminal.CursorColor),
                    () => $"the blinking cursor should be drawn at the prompt in {TerminalScreen(terminal)}");
            }
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
            AppSettings.ThemeId = originalTheme;
            AppSettings.ThemeVariations = originalVariations;
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public async Task StartShell_should_render_no_visual_bell_for_bel_or_repeated_empty_backspace()
    {
        File.AppendAllText(Path.Combine(_shellHome.FullName, ".bashrc"), "bind 'set bell-style visible'\n");
        AppSettings.ConsoleEmulatorName.Value = "EmbeddedTerminal";
        AppSettings.ConEmuTerminal.Value = "bash";
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleShellRunner shell = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control, Width = 680, Height = 260 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(Path.GetTempPath());
            await WaitForPromptAsync(terminal);
            TerminalView view = terminal.GetVisualDescendants().OfType<TerminalView>().Single();
            await WaitUntilAsync(() => view.IsFocused);

            int bells = 0;
            Color background = ((ISolidColorBrush)terminal.Background!).Color;
            List<Color> bellBackgrounds = [];
            TerminalView.AddBellRangHandler(terminal, (_, _) =>
            {
                bells++;
                bellBackgrounds.Add(GetTerminalDrawings(view)
                    .Select(drawing => drawing.Brush)
                    .OfType<ISolidColorBrush>()
                    .First().Color);
            });

            await terminal.SendInputAsync("printf '\\a\\a\\a'\r");
            await WaitUntilAsync(() => bells >= 3 && terminal.ShellState == ShellState.Input);
            int commandBells = bells;
            for (int i = 0; i < 4; i++)
            {
                host.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
                await WaitUntilAsync(() => bells > commandBells + i,
                    () => $"Backspace should ring the ordinary bell without flashing. {TerminalScreen(terminal)}");
            }

            terminal.Terminal.Options.BellStyle.Should().Be(BellStyle.None);
            terminal.Terminal.ReverseVideo.Should().BeFalse();
            bellBackgrounds.Should().OnlyContain(color => color == background);
            using Process child = Process.GetProcessById(terminal.Pid);
            await terminal.SendInputAsync("exit\r");
            await WaitUntilAsync(() => !shell.IsShellRunning);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    public async Task StartShell_should_keep_scrollback_in_place_when_ls_finishes()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-console-");
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        AppSettings.ConEmuTerminal.Value = "bash";
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleShellRunner shell = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control, Width = 700, Height = 175 };
        try
        {
            for (int index = 0; index < 50; index++)
            {
                File.WriteAllText(Path.Combine(directory.FullName, $"listing-entry-{index:D2}.txt"), "");
            }

            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            terminal.Process.Should().BeEmpty("the runner owns the PTY and starts it in the requested repository");
            terminal.SessionId.Should().Be(0);
            shell.StartShell(directory.FullName);
            await WaitForPromptAsync(terminal);
            string prompt = terminal.CurrentLineText;
            prompt.Trim().Should().NotBeEmpty();
            prompt.TrimEnd().Should().BeOneOf($"{directory.Name} $", $"{directory.Name} #");
            terminal.SessionId.Should().Be(1);
            await terminal.SendInputAsync("ls -1\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "listing-entry-49.txt")
                && terminal.ShellState == ShellState.Input && terminal.CurrentLineText == prompt && terminal.ViewportY > 0);

            // A PTY write completes before the shell consumes and echoes the command.
            await terminal.SendInputAsync("printf '\\nlisting-started\\n'; while [ ! -f continue-listing ]; do sleep 0.05; done; ls -1\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "listing-started") && terminal.CurrentLineText.Length == 0,
                () => TerminalScreen(terminal));
            Dispatcher.UIThread.RunJobs();
            terminal.ScrollToTop();
            terminal.ViewportY.Should().Be(0, "the shell is waiting for the listing to be released");
            string[] earlierLines = terminal.Terminal.GetVisibleLines();
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "new-listing-entry.txt"), "");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "continue-listing"), "");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "new-listing-entry.txt") && terminal.ShellState == ShellState.Input);

            terminal.ViewportY.Should().Be(0, "output must leave the earlier lines in view");
            terminal.Terminal.GetVisibleLines().Should().Equal(earlierLines);
            terminal.CurrentLineText.Should().Be(prompt);
            shell.Control.GetVisualDescendants().OfType<TextBox>().Should().BeEmpty();
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task StartShell_should_round_trip_screen_resize_interrupt_and_exit()
    {
        AppSettings.ConsoleEmulatorName.Value = "EmbeddedTerminal";
        AppSettings.ConEmuTerminal.Value = "bash";
        using ServiceContainer serviceContainer = CreateServiceContainer();
        IConsoleShellRunner shell = serviceContainer.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control, Width = 800, Height = 380 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(Path.GetTempPath());
            await WaitForPromptAsync(terminal);
            int pid = terminal.Pid;
            shell.StartShell(Path.GetTempPath());
            terminal.Pid.Should().Be(pid);
            terminal.IsKeyboardFocusWithin.Should().BeTrue();
            host.KeyTextInput("echo keyboard-output");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            await WaitUntilAsync(() => HasTerminalLine(terminal, "keyboard-output") && terminal.ShellState == ShellState.Input);

            await terminal.SendInputAsync("clear\r");
            await WaitUntilAsync(() => terminal.Terminal.GetVisibleLines().All(line => !line.Contains("keyboard-output", StringComparison.Ordinal))
                && terminal.ShellState == ShellState.Input);

            int previousColumns = terminal.Terminal.Cols;
            int previousRows = terminal.Terminal.Rows;
            // Observe SIGINT directly because Bash's default decision also depends on the exit status of the current stty or sleep.
            // Start the marker on its own line after the terminal's optional ^C echo.
            const string watchSize = """
                bash -c 'trap "echo; echo interrupt-received; exit 130" INT; previous=""; while :; do size=$(stty size); if [ "$size" != "$previous" ]; then echo "reported-size=$size"; previous=$size; fi; sleep 0.05; done' && echo unexpected-completion
                """;
            await terminal.SendInputAsync(watchSize + "\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, $"reported-size={previousRows} {previousColumns}"),
                () => TerminalScreen(terminal));
            host.Width = 550;
            host.Height = 290;
            await WaitUntilAsync(() => terminal.Terminal.Cols < previousColumns && terminal.Terminal.Rows < previousRows);
            string newSize = $"reported-size={terminal.Terminal.Rows} {terminal.Terminal.Cols}";
            await WaitUntilAsync(() => HasTerminalLine(terminal, newSize), () => TerminalScreen(terminal));
            terminal.IsKeyboardFocusWithin.Should().BeTrue();
            string? interrupt = null;
            terminal.InputSent += (_, data) => interrupt = data;
            host.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, keySymbol: "c");
            await WaitUntilAsync(() => terminal.ShellState == ShellState.Input,
                () => $"Ctrl+C sent [{interrupt}], {TerminalScreen(terminal)}");
            HasTerminalLine(terminal, "unexpected-completion").Should().BeFalse();
            HasTerminalLine(terminal, "interrupt-received").Should().BeTrue("{0}", TerminalScreen(terminal));
            await terminal.SendInputAsync("echo interrupt-exit=$?; echo after-interrupt\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "after-interrupt"));
            HasTerminalLine(terminal, "interrupt-exit=130").Should().BeTrue();

            ProcessExitedEventArgs? exit = null;
            terminal.ProcessExited += (_, args) => exit = args;
            await terminal.SendInputAsync("for n in {1..200}; do echo draining; done; echo final-shell-line; exit 7\r");
            await WaitUntilAsync(() => !shell.IsShellRunning && exit is not null);
            exit.Should().BeEquivalentTo(new { ExitCodeKnown = true, ExitCode = 7 });
            HasTerminalLine(terminal, "final-shell-line").Should().BeTrue();
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("PROMPT_COMMAND=update_prompt")]
    [TestCase("if (( BASH_VERSINFO[0] >= 5 )); then PROMPT_COMMAND=(update_prompt); else PROMPT_COMMAND=update_prompt; fi")]
    public async Task ChangeWorkingDirectory_should_wait_for_the_prompt_and_keep_the_running_shell(string? promptCommand)
    {
        if (promptCommand is not null)
        {
            File.WriteAllText(Path.Combine(_shellHome.FullName, ".bashrc"), $$"""
                update_prompt() { PS1='${PWD##*/} \$ '; }
                {{promptCommand}}
                """);
        }

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-console-");
        DirectoryInfo destination = directory.CreateSubdirectory("destination with 'quotes'");
        AppSettings.ConEmuTerminal.Value = "bash";
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null), PtyProvider.SpawnAsync);
        Window host = new() { Content = shell.Control, Width = 1000, Height = 380 };
        Process? child = null;
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(directory.FullName);
            await WaitUntilAsync(() => terminal.IsLive);
            child = Process.GetProcessById(terminal.Pid);
            await WaitForPromptAsync(terminal);
            int pid = terminal.Pid;
            await terminal.SendInputAsync("echo busy-at-old-directory; while [ ! -f go ]; do sleep 0.05; done; pwd\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "busy-at-old-directory"));
            shell.ChangeWorkingDirectory(destination.FullName);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "go"), "");
            await WaitUntilAsync(() => terminal.ShellState == ShellState.Input
                && terminal.CurrentLineText.Contains("destination", StringComparison.Ordinal), () => TerminalScreen(terminal));
            await terminal.SendInputAsync("pwd\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, destination.Name, partial: true));
            terminal.Pid.Should().Be(pid);
        }
        finally
        {
            host.Close();
            shell.Dispose();
            await WaitForShellExitAsync(child);
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ChangeWorkingDirectory_should_wait_for_an_unsubmitted_command_line(bool customReadlineBindings)
    {
        if (customReadlineBindings)
        {
            File.AppendAllText(Path.Combine(_shellHome.FullName, ".bashrc"), """
                bind -x '"\C-a":true'
                bind -x '"\C-k":true'

                """.ReplaceLineEndings("\n"));
        }

        DirectoryInfo directory = Directory.CreateTempSubdirectory("gitextensions-console-");
        DirectoryInfo destination = directory.CreateSubdirectory("next repository");
        AppSettings.ConEmuTerminal.Value = "bash";
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null), PtyProvider.SpawnAsync);
        Window host = new() { Content = shell.Control, Width = 900, Height = 360 };
        Process? child = null;
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(directory.FullName);
            await WaitUntilAsync(() => terminal.IsLive);
            child = Process.GetProcessById(terminal.Pid);
            await WaitForPromptAsync(terminal);
            int pid = terminal.Pid;

            int directoryWrites = 0;
            terminal.InputSent += (_, data) =>
            {
                if (data.Contains(destination.Name, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref directoryWrites);
                }
            };
            host.KeyTextInput("echo retained");
            await WaitUntilAsync(() => terminal.CurrentLineText.EndsWith("echo retained", StringComparison.Ordinal),
                () => TerminalScreen(terminal));

            shell.ChangeWorkingDirectory(destination.FullName);
            Volatile.Read(ref directoryWrites).Should().Be(0,
                "the running shell is still editing the command the user typed");

            host.KeyTextInput("-command");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            await WaitUntilAsync(() => HasTerminalLine(terminal, "retained-command")
                    && terminal.ShellState == ShellState.Input
                    && Volatile.Read(ref directoryWrites) > 0,
                () => TerminalScreen(terminal));
            await terminal.SendInputAsync("printf 'cwd=%s\\n' \"${PWD##*/}\"\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, $"cwd={destination.Name}"), () => TerminalScreen(terminal));
            Volatile.Read(ref directoryWrites).Should().Be(1);
            terminal.Pid.Should().Be(pid);

            await terminal.SendInputAsync("exit\r");
            await WaitUntilAsync(() => !terminal.IsLive);
        }
        finally
        {
            host.Close();
            shell.Dispose();
            await WaitForShellExitAsync(child);
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task Dispose_should_cancel_a_start_and_release_a_connection_that_arrives_after_close()
    {
        TaskCompletionSource<CancellationToken> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncManualResetEvent release = new();
        IPtyConnection connection = Substitute.For<IPtyConnection>();
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null),
            async (_, cancellationToken) =>
            {
                entered.TrySetResult(cancellationToken);
                await release.WaitAsync().ConfigureAwait(false);
                return connection;
            });
        Window host = new() { Content = shell.Control };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(Path.GetTempPath());
            CancellationToken token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            host.Close();
            shell.Dispose();
            token.IsCancellationRequested.Should().BeTrue();
            release.Set();
            await WaitUntilAsync(() => connection.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(IDisposable.Dispose)));
            connection.Received(1).Dispose();
            terminal.IsLive.Should().BeFalse();
        }
        finally
        {
            release.Set();
            host.Close();
        }
    }

    [AvaloniaTest]
    public void CreateShellRunner_should_use_the_existing_console_font_and_named_palette()
    {
        AppSettings.ConsoleEmulatorName.Value = "Mintty";
        AppSettings.ConEmuStyle.Value = "<Solarized Light>";
        AppSettings.ConEmuConsoleFont = new WinFormsShims.Font("Courier New", 13,
            WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
        using ServiceContainer services = CreateServiceContainer();
        IConsoleShellRunner shell = services.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            terminal.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
            terminal.FontSize.Should().BeApproximately(13 * 96d / 72d, 0.001d);
            terminal.FontWeight.Should().Be(FontWeight.Bold);
            terminal.FontStyle.Should().Be(FontStyle.Italic);
            terminal.Options!.Theme.Red.Should().Be("#CB4B16");
            ((ISolidColorBrush)terminal.Background!).Color.Should().Be(Avalonia.Media.Color.Parse("#EEE8D5"));
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    public async Task StartShell_should_use_plain_text_when_the_pty_is_unavailable()
    {
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null),
            (_, _) => Task.FromException<IPtyConnection>(new PlatformNotSupportedException()));
        Window host = new() { Content = shell.Control };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            shell.StartShell(Path.GetTempPath());
            await WaitUntilAsync(() => shell.IsShellRunning
                && shell.Control.GetVisualDescendants().OfType<TextBox>().Any(control => control.Name == "ConsoleInput" && control.IsLoaded && control.IsEffectivelyVisible)
                && shell.Control.GetVisualDescendants().OfType<TextEditor>().Any(control => control.Name == "ConsoleOutput" && control.IsLoaded && control.IsEffectivelyVisible));
            shell.Control.GetVisualDescendants().OfType<TextBlock>()
                .Should().Contain(control => control.Text == "A pseudoterminal is not available. Using the plain-text console.");
            TextBox input = shell.Control.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "ConsoleInput");
            TextEditor output = shell.Control.GetVisualDescendants().OfType<TextEditor>().Single(control => control.Name == "ConsoleOutput");
            input.IsKeyboardFocusWithin.Should().BeTrue("the attached fallback receives the Console's initial keyboard focus");
            host.KeyTextInput("echo embedded-fallback-ready");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            await WaitUntilAsync(() => output.Text.Contains("embedded-fallback-ready", StringComparison.Ordinal));
            shell.Control.GetVisualDescendants().OfType<TerminalControl>().Should().BeEmpty();

            host.KeyTextInput("exit");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            await WaitUntilAsync(() => !shell.IsShellRunning);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    public async Task Embedded_shell_should_clear_the_application_keyring_policy_from_the_interactive_session()
    {
        const string variable = GitProcessEnvironment.MayUnlockKeyring;
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "0");
        try
        {
            (EmbeddedShell shell, PtyOptions options) = await EmbeddedShell.CreateAsync(_shellHome.FullName, 80, 24, CancellationToken.None);
            using (shell)
            {
                options.Environment.Should().Contain(variable, string.Empty);
                Environment.GetEnvironmentVariable(variable).Should().Be("0");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task StartShell_should_apply_the_Flatpak_shell_setting_and_fall_back_when_denied(bool useHost, bool denied)
    {
        bool isActuallyConfined = AppPlatform.IsFlatpak;
        AppSettings.ConEmuTerminal.Value = "bash";
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        FlatpakShellSettings.UseHostShell.Value.Should().BeFalse();

        PtyOptions? hostRequest = null;
        FlatpakHostShell relay = new(async (options, startup, cancellationToken) =>
        {
            hostRequest = options;
            if (denied)
            {
                throw new IOException("The host service denied the request.");
            }

            if (isActuallyConfined)
            {
                options.Environment["HOME"] = _shellHome.FullName;
                return await FlatpakHostCommand.SpawnAsync(options, startup, cancellationToken);
            }

            string startupFile = Path.Combine(_shellHome.FullName, "bashrc");
            await File.WriteAllTextAsync(startupFile, EmbeddedShell.BashStartup.ReplaceLineEndings("\n"), cancellationToken);
            options.CommandLine = ["--rcfile", startupFile, "-i"];
            return new ConsolePtyConnection(await PtyProvider.SpawnAsync(options, cancellationToken));
        });
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null), PtyProvider.SpawnAsync, relay);
        Window host = new() { Content = shell.Control, Width = 900, Height = 320 };
        Process? child = null;
        try
        {
            if (!isActuallyConfined)
            {
                FlatpakShellSettings.TestAccessor.Available = true;
            }

            using ServiceContainer services = CreateServiceContainer();
            ConsoleStyleSettingsPage settings = new(services);
            settings.LoadSettings();
            CheckBox option = settings.GetLogicalDescendants().OfType<CheckBox>()
                .Single(checkBox => checkBox.Name == "_NO_TRANSLATE_chkHostShell");
            option.IsChecked.Should().BeFalse();
            option.IsEnabled.Should().BeTrue();
            option.IsChecked = useHost;
            settings.SaveSettings();
            FlatpakShellSettings.UseHostShell.Value.Should().Be(useHost);
            settings.LoadSettings();
            option.IsChecked.Should().Be(useHost);

            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(Path.GetTempPath());
            await WaitForPromptAsync(terminal);
            bool hostOwnsTerminal = isActuallyConfined && useHost && !denied;
            if (!hostOwnsTerminal)
            {
                child = Process.GetProcessById(terminal.Pid);
            }

            (hostRequest is not null).Should().Be(useHost);
            string expectedSize = $"{terminal.Terminal.Rows} {terminal.Terminal.Cols}";
            await terminal.SendInputAsync(hostOwnsTerminal ? "tty -s; echo tty-status=$?; stty size\r" : "tty; printf '\\n'; stty size\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, expectedSize)
                && (hostOwnsTerminal ? HasTerminalLine(terminal, "tty-status=0") : HasTerminalLine(terminal, "/dev/pts/", partial: true)),
                () => TerminalScreen(terminal));
            shell.Control.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsVisible
                && text.Text == "The host shell is unavailable. Using the Flatpak shell.").Should().Be(denied);

            // Bash writes its history while exiting. Let the shell and relay finish before deleting their fixture home.
            await WaitForPromptAsync(terminal);
            await terminal.SendInputAsync("exit\r");
            await WaitUntilAsync(() => !terminal.IsLive, () => TerminalScreen(terminal));
        }
        finally
        {
            FlatpakShellSettings.TestAccessor.Available = null;
            host.Close();
            shell.Dispose();
            await WaitForShellExitAsync(child);
        }
    }

    [AvaloniaTest]
    [Platform("Linux")]
    public async Task StartShell_should_run_host_job_control_without_python_and_fall_back_when_access_is_revoked()
    {
        string? fixture = Environment.GetEnvironmentVariable("GITEXTENSIONS_FLATPAK_PTY_TEST_ROOT");
        if (!AppPlatform.IsFlatpak || string.IsNullOrEmpty(fixture))
        {
            Assert.Ignore("The installed Flatpak PTY fixture supplies an isolated host bus and PATH.");
        }

        bool denied = Environment.GetEnvironmentVariable("GITEXTENSIONS_FLATPAK_PTY_DENIED") == "1";
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        AppSettings.ConEmuTerminal.Value = "bash";
        FlatpakShellSettings.UseHostShell.Value = true;
        using ServiceContainer services = CreateServiceContainer();
        IConsoleShellRunner shell = services.GetRequiredService<IConsoleEmulatorsRegistry>().CreateShellRunner()
            ?? throw new InvalidOperationException("The platform shell was not available.");
        Window host = new() { Content = shell.Control, Width = 900, Height = 320 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(fixture);
            await WaitForPromptAsync(terminal);
            shell.Control.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsVisible && text.Text == "The host shell is unavailable. Using the Flatpak shell.")
                .Should().Be(denied);

            await terminal.SendInputAsync("if test -e /.flatpak-info; then echo pty-zone=sandbox; else echo pty-zone=host; fi\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, denied ? "pty-zone=sandbox" : "pty-zone=host"),
                () => TerminalScreen(terminal));
            if (denied)
            {
                await terminal.SendInputAsync("exit\r");
                await WaitUntilAsync(() => !shell.IsShellRunning);
                return;
            }

            await WaitForPromptAsync(terminal);
            await terminal.SendInputAsync("if command -v python3 >/dev/null; then echo python-found; else echo python-absent; fi; tty; tty -s; echo tty-status=$?; stty size\r");
            string initialSize = $"{terminal.Terminal.Rows} {terminal.Terminal.Cols}";
            await WaitUntilAsync(() => HasTerminalLine(terminal, "python-absent")
                && HasTerminalLine(terminal, "tty-status=0")
                && HasTerminalLine(terminal, initialSize), () => TerminalScreen(terminal));

            int initialRows = terminal.Terminal.Rows;
            int initialCols = terminal.Terminal.Cols;
            host.Width = 560;
            host.Height = 235;
            await WaitUntilAsync(() => terminal.Terminal.Rows < initialRows && terminal.Terminal.Cols < initialCols);
            string resized = $"{terminal.Terminal.Rows} {terminal.Terminal.Cols}";
            await terminal.SendInputAsync("stty size\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, resized), () => TerminalScreen(terminal));

            await WaitForPromptAsync(terminal);
            await terminal.SendInputAsync("sleep 120 & fg\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "sleep 120"), () => TerminalScreen(terminal));
            host.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, keySymbol: "z");
            await WaitForPromptAsync(terminal);
            await terminal.SendInputAsync("jobs -s\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "Stopped", partial: true), () => TerminalScreen(terminal));
            await WaitForPromptAsync(terminal);
            int foregroundAnnouncements = CountForegroundAnnouncements();
            await terminal.SendInputAsync("fg\r");
            await WaitUntilAsync(() => CountForegroundAnnouncements() > foregroundAnnouncements
                && terminal.ShellState == ShellState.Running, () => TerminalScreen(terminal));
            host.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, keySymbol: "c");
            await WaitForPromptAsync(terminal);
            await terminal.SendInputAsync("echo interrupted=$?\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "interrupted=130"), () => TerminalScreen(terminal));

            ProcessExitedEventArgs? exit = null;
            terminal.ProcessExited += (_, args) => exit = args;
            await terminal.SendInputAsync("exit 7\r");
            await WaitUntilAsync(() => !shell.IsShellRunning && exit is not null, () => TerminalScreen(terminal));
            exit.Should().BeEquivalentTo(new { ExitCodeKnown = true, ExitCode = 7 });

            shell.StartShell(fixture);
            await WaitForPromptAsync(terminal);
            foregroundAnnouncements = CountForegroundAnnouncements();
            await terminal.SendInputAsync("echo $$ > host-shell.pid; sleep 120 & echo $! > foreground-job.pid; fg\r");
            await WaitUntilAsync(() => File.Exists(Path.Combine(fixture, "host-shell.pid"))
                && File.Exists(Path.Combine(fixture, "foreground-job.pid"))
                && CountForegroundAnnouncements() > foregroundAnnouncements
                && terminal.ShellState == ShellState.Running, () => TerminalScreen(terminal));
            int.Parse(File.ReadAllText(Path.Combine(fixture, "host-shell.pid")).Trim()).Should().Be(terminal.Pid);
            return;

            int CountForegroundAnnouncements() => Enumerable.Range(0, terminal.Terminal.Buffer.Length)
                .Select(terminal.Terminal.GetLine).Count(line => line == "sleep 120");
        }
        finally
        {
            host.Close();
            (shell as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    [Platform("Win")]
    public async Task StartShell_should_run_the_configured_Windows_command_prompt()
    {
        AppSettings.ConEmuTerminal.Value = "cmd";
        DirectoryInfo destination = _shellHome.CreateSubdirectory("cmd %PATH% directory");
        string initialDirectory = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        using EmbeddedConsoleShellRunner shell = new(new ConsoleEmulatorSettings(Theme: null, Font: null), PtyProvider.SpawnAsync);

        // Keep the complete temporary path and prompt on one Cascadia Mono line.
        Window host = new() { Content = shell.Control, Width = 1100, Height = 320 };
        Process? child = null;
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            TerminalControl terminal = FindTerminal(shell.Control);
            shell.StartShell(initialDirectory);
            await WaitForPromptAsync(terminal);
            child = Process.GetProcessById(terminal.Pid);
            await terminal.SendInputAsync("echo windows-command-output\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "windows-command-output"), () => TerminalScreen(terminal));
            await WaitForPromptAsync(terminal);
            shell.ChangeWorkingDirectory(destination.FullName);
            await WaitUntilAsync(() => terminal.ShellState == ShellState.Input
                && terminal.CurrentLineText.Contains(destination.Name, StringComparison.Ordinal), () => TerminalScreen(terminal));
            await terminal.SendInputAsync("cd\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, destination.FullName), () => TerminalScreen(terminal));

            // Leave the fixture directory before the pseudoconsole host closes asynchronously.
            shell.ChangeWorkingDirectory(initialDirectory);
            await WaitUntilAsync(() => terminal.ShellState == ShellState.Input
                && terminal.CurrentLineText.StartsWith(initialDirectory + ">", StringComparison.OrdinalIgnoreCase),
                () => TerminalScreen(terminal));
        }
        finally
        {
            host.Close();
            shell.Dispose();
            await WaitForShellExitAsync(child);
        }
    }

    [AvaloniaTest]
    public void Plain_text_command_output_should_use_the_monospace_font_without_a_console_override()
    {
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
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

        output.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
        output.FontSize.Should().BeApproximately(17 * 96d / 72d, 0.001d);
        output.FontWeight.Should().Be(FontWeight.Bold);
        output.FontStyle.Should().Be(FontStyle.Italic);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Plain_text_command_output_should_send_link_activations_to_the_application_shell(bool launchThrows)
    {
        AppSettings.ConsoleEmulatorName.Value = "PlainText";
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
    [TestCase(false, 1.0)]
    [TestCase(false, 1.25)]
    [TestCase(true, 1.5)]
    public void Output_history_should_keep_the_system_rich_edit_bevel_in_device_pixels(bool dark, double scale)
    {
        OutputHistoryControl output = new();
        Window window = new()
        {
            Width = 200,
            Height = 100,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = output,
        };

        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            NativeRichEditFrame frame = output.GetVisualDescendants().OfType<NativeRichEditFrame>().Single();
            frame.IsHitTestVisible.Should().BeFalse();
            frame.Bounds.Should().Be(output.TextBox.Bounds);
            output.TextBox.BorderThickness.Should().Be(new Thickness(2 / scale));
            using WriteableBitmap image = window.CaptureRenderedFrame() ?? throw new AssertionException("Missing Output frame.");
            using MemoryStream stream = new();
            image.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(stream) ?? throw new AssertionException("Invalid Output frame.");
            AssertInset(0, new SKColor(160, 160, 160), SKColors.White);
            AssertInset(1, new SKColor(105, 105, 105), new SKColor(227, 227, 227));
            Color fill = ((ISolidColorBrush)output.TextBox.Background!).Color;
            SKColor client = new(fill.R, fill.G, fill.B);
            AssertInset(2, client, client);

            void AssertInset(int offset, SKColor shadow, SKColor light)
            {
                pixels.GetPixel(offset, pixels.Height / 2).Should().Be(shadow);
                pixels.GetPixel(pixels.Width / 2, offset).Should().Be(shadow);
                pixels.GetPixel(pixels.Width - 1 - offset, pixels.Height / 2).Should().Be(light);
                pixels.GetPixel(pixels.Width / 2, pixels.Height - 1 - offset).Should().Be(light);
            }
        }
        finally
        {
            window.Close();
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
    public async Task Output_history_should_keep_the_clear_result_when_an_older_read_finishes_later()
    {
        IOutputHistoryProvider provider = Substitute.For<IOutputHistoryProvider>();
        provider.Enabled.Returns(true);
        const string earlier = "Earlier command";
        const string cleared = "###";
        string history = earlier;
        int holdNextRead = 0;
        TaskCompletionSource capturedEarlierRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseEarlierRead = new();
        provider.History.Returns(_ =>
        {
            string captured = Volatile.Read(ref history);
            if (Interlocked.Exchange(ref holdNextRead, 0) == 1)
            {
                capturedEarlierRead.TrySetResult();
                if (!releaseEarlierRead.Wait(TimeSpan.FromSeconds(15)))
                {
                    throw new TimeoutException("The earlier history read was not released.");
                }
            }

            return captured;
        });
        provider.When(output => output.ClearHistory()).Do(_ =>
        {
            Volatile.Write(ref history, cleared);
            provider.HistoryChanged += Raise.Event<EventHandler>();
        });

        OutputHistoryControl control = new();
        using OutputHistoryTabController controller = new(provider, control, new TabControl(), "Output");
        control.TextBox.Text.Should().Be(earlier);
        Volatile.Write(ref holdNextRead, 1);
        Task olderNotification = Task.Run(() => provider.HistoryChanged += Raise.Event<EventHandler>());
        try
        {
            await capturedEarlierRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            control.tsmiClear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, control.tsmiClear));
            control.TextBox.Text.Should().Be(cleared);
        }
        finally
        {
            releaseEarlierRead.Set();
            await olderNotification.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Dispatcher.UIThread.RunJobs();
        control.TextBox.Text.Should().Be(cleared);
    }

    [AvaloniaTest]
    public void Output_history_should_release_the_previous_clear_handler_on_disposal()
    {
        IOutputHistoryProvider previous = Substitute.For<IOutputHistoryProvider>();
        previous.History.Returns("Previous history");
        previous.Enabled.Returns(true);
        OutputHistoryControl control = new();
        using OutputHistoryTabController controller = new(previous, control, new TabControl(), "Output");
        control.tsmiClear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, control.tsmiClear));

        controller.Dispose();
        control.tsmiClear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, control.tsmiClear));

        previous.Received(1).ClearHistory();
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

    [Test]
    public void Output_history_should_obey_capacity_for_messages_exceptions_and_commands()
    {
        OutputHistoryModel disabled = new(historyDepth: 0);
        int disabledNotifications = 0;
        disabled.HistoryChanged += (_, _) => disabledNotifications++;
        disabled.RecordHistory("ignored");
        disabled.Enabled.Should().BeFalse();
        disabled.History.Should().Be($"###{Environment.NewLine}");
        disabledNotifications.Should().Be(0);

        OutputHistoryModel history = new(historyDepth: 2);
        int notifications = 0;
        history.HistoryChanged += (_, _) => notifications++;
        history.RecordHistory("first entry");
        history.RecordHistory(new InvalidOperationException("error entry"));
        history.RecordHistory(new RunProcessInfo(
            string.Empty,
            string.Empty,
            "\u001b[32mcommand output\u001b[0m",
            new DateTime(2026, 12, 3, 12, 0, 0)));

        history.History.Should().NotContain("first entry");
        history.History.Should().Contain("error entry").And.Contain("---").And.Contain("command output");
        history.History.Should().NotContain("\u001b[").And.EndWith($"###{Environment.NewLine}");
        notifications.Should().Be(3);
    }

    [AvaloniaTest]
    public async Task Output_history_input_should_copy_scroll_clear_and_keep_the_configured_capacity_across_reopens()
    {
        OutputHistoryModel history = new(AppSettings.OutputHistoryDepth.Value);
        history.RecordHistory("evicted record");
        history.RecordHistory("second record");
        history.RecordHistory("third record");
        history.RecordHistory(string.Join('\n', Enumerable.Range(1, 90).Select(index => $"record line {index}")));
        TabControl tabs = new();
        TabItem commit = new() { Header = "Commit", Content = new Button { Content = "Commit information" } };
        tabs.Items.Add(commit);
        OutputHistoryControl output = new();
        using OutputHistoryTabController controller = new(history, output, tabs, "Output");
        using InitializedTestForm owner = new() { Width = 540, Height = 290, Content = tabs };
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            TabItem outputTab = tabs.Items.OfType<TabItem>().Single(tab => tab.Name == "OutputHistoryTab");
            owner.ClickControl(outputTab);
            using IDisposable? frame = owner.CaptureRenderedFrame();
            TextEditor editor = output.TextBox;
            editor.IsReadOnly.Should().BeTrue();
            editor.Text.Should().Contain("second record").And.Contain("third record").And.NotContain("evicted record");
            owner.ClickControl(editor.TextArea);
            owner.PressKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            owner.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Shift);
            string selected = editor.SelectedText;
            selected.Should().NotBeEmpty();
            owner.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            (await owner.Clipboard!.TryGetTextAsync()).Should().Be(selected);
            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            ContextMenu menu = editor.ContextMenu!;
            menu.IsOpen.Should().BeTrue();
            ClickMenuItem(output.tsmiCopy);
            (await owner.Clipboard!.TryGetTextAsync()).Should().Be(selected);
            owner.ClickControl(editor.TextArea);
            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            TopLevel popup = TopLevel.GetTopLevel(output.tsmiCopy)!;
            popup.PressKey(Key.Escape, PhysicalKey.Escape);
            menu.IsOpen.Should().BeFalse();
            editor.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
            double start = editor.TextArea.TextView.ScrollOffset.Y;
            Point wheel = editor.TextArea.TranslatePoint(new Rect(editor.TextArea.Bounds.Size).Center, owner)!.Value;
            owner.MouseWheel(wheel, new Vector(0, -3));
            Dispatcher.UIThread.RunJobs();
            editor.TextArea.TextView.ScrollOffset.Y.Should().BeGreaterThan(start);
            owner.ClickControl(commit);
            owner.ClickControl(outputTab);
            editor.Text.Should().Contain("record line 90");
            owner.ClickControl(editor.TextArea);
            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            ClickMenuItem(output.tsmiClear);
            history.History.Should().Be($"###{Environment.NewLine}");
            editor.Text.Should().Be(history.History);
            owner.Close();

            TabControl newTabs = new();
            OutputHistoryControl newOutput = new();
            using OutputHistoryTabController reattached = new(history, newOutput, newTabs, "Output");
            using InitializedTestForm reopened = new() { Content = newTabs };
            reopened.Show();
            try
            {
                newOutput.TextBox.Text.Should().Be(history.History);
                AppSettings.OutputHistoryDepth.Value.Should().Be(3);
            }
            finally
            {
                reopened.Close();
            }

            static void ClickMenuItem(MenuItem item)
            {
                TopLevel menuRoot = TopLevel.GetTopLevel(item)!;
                Point hit = item.TranslatePoint(new Rect(item.Bounds.Size).Center, menuRoot)!.Value;
                menuRoot.MouseDown(hit, MouseButton.Left);
                menuRoot.MouseUp(hit, MouseButton.Left);
            }
        }
        finally
        {
            owner.Close();
        }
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

            control.TextBox.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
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
            Avalonia.Controls.Presenters.ContentPresenter pageHost = form.CommitInfoTabControl.GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_SelectedContentHost");
            pageHost.Margin.Should().Be(new Thickness(1, 0, 1, 1));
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
            outputControl.Bounds.Should().Be(new Rect(pageHost.Bounds.Size));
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
    public async Task FormBrowse_console_hotkey_should_create_the_shell_lazily_and_focus_its_input()
    {
        AppSettings.ConsoleEmulatorName.Value = "ConEmu";
        AppSettings.ConEmuTerminal.Value = "bash";
        using ServiceContainer serviceContainer = CreateServiceContainer();
        DirectoryInfo current = _shellHome.CreateSubdirectory("visible-repository");
        DirectoryInfo next = _shellHome.CreateSubdirectory("hidden-repository");
        FormBrowse form = CreateForm(serviceContainer);
        Process? child = null;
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
            TerminalControl terminal = FindTerminal((Control)consoleTab.Content!);
            await WaitForPromptAsync(terminal);
            child = Process.GetProcessById(terminal.Pid);
            terminal.IsKeyboardFocusWithin.Should().BeTrue();
            int pid = terminal.Pid;
            await terminal.SendInputAsync("PROMPT_COMMAND='printf \"cwd-marker=%s\\n\" \"${PWD##*/}\"'\r");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "cwd-marker=", partial: true) && terminal.ShellState == ShellState.Input,
                () => TerminalScreen(terminal));
            form.ChangeTerminalActiveFolder(current.FullName);
            await WaitUntilAsync(() => HasTerminalLine(terminal, $"cwd-marker={current.Name}")
                && terminal.ShellState == ShellState.Input, () => TerminalScreen(terminal));
            await terminal.SendInputAsync("while [ ! -f resume-window ]; do sleep 0.05; done; echo hidden-console-output\r");
            await WaitUntilAsync(() => terminal.ShellState == ShellState.Running, () => TerminalScreen(terminal));

            form.CommitInfoTabControl.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            form.CommitInfoTabControl.SelectedItem.Should().NotBeSameAs(consoleTab);
            form.ChangeTerminalActiveFolder(next.FullName);
            await File.WriteAllTextAsync(Path.Combine(current.FullName, "resume-window"), "");
            await WaitUntilAsync(() => HasTerminalLine(terminal, "hidden-console-output"));
            await WaitUntilAsync(() => HasTerminalLine(terminal, $"cwd-marker={next.Name}")
                && terminal.ShellState == ShellState.Input, () => TerminalScreen(terminal));
            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.D6).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();

            FindTerminal((Control)consoleTab.Content!).Should().BeSameAs(terminal);
            terminal.SessionId.Should().BeGreaterThan(0);
            terminal.Pid.Should().Be(pid);
            terminal.IsKeyboardFocusWithin.Should().BeTrue();
            form.Close();
            terminal.IsLive.Should().BeFalse();
        }
        finally
        {
            form.Close();
            await WaitForShellExitAsync(child);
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

    private static TerminalControl FindTerminal(Control host)
        => host.GetVisualDescendants().OfType<TerminalControl>().Single();

    private static bool DrawsCursor(TerminalView view, Color cursorColor)
    {
        int column = view.Terminal.Buffer.X;
        int row = view.Terminal.Buffer.YBase + view.Terminal.Buffer.Y - view.ViewportY;
        Point caret = new((column * view.CharWidth) + 1, (row + 0.5) * view.CharHeight);
        return GetTerminalDrawings(view).Any(drawing => drawing.Brush is ISolidColorBrush brush && brush.Color == cursorColor
            && drawing.Geometry?.Bounds is { Width: 2 } bounds && bounds.Contains(caret));
    }

    private static IEnumerable<GeometryDrawing> GetTerminalDrawings(TerminalView view)
    {
        DrawingGroup drawing = new();
        using (DrawingContext context = drawing.Open())
        {
            view.Render(context);
        }

        return drawing.Children.OfType<GeometryDrawing>();
    }

    private static bool HasTerminalLine(TerminalControl terminal, string expected, bool partial = false)
        => Enumerable.Range(0, terminal.Terminal.Buffer.Length)
            .Select(terminal.Terminal.GetLine)
            .Any(line => partial ? line.Contains(expected, StringComparison.Ordinal) : line == expected);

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

    private static Task WaitForPromptAsync(TerminalControl terminal)
        => WaitUntilAsync(() => terminal.IsLive && terminal.ShellState == ShellState.Input, () => TerminalScreen(terminal));

    private static async Task WaitForShellExitAsync(Process? child)
    {
        using (child)
        {
            if (child is not null)
            {
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private static string TerminalScreen(TerminalControl terminal)
        => $"live={terminal.IsLive}, state={terminal.ShellState}, line={terminal.CurrentLineText}\n{string.Join('\n', terminal.Terminal.GetVisibleLines())}";

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? describe = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        bool arrived = condition();
        if (!arrived)
        {
            arrived.Should().BeTrue(describe?.Invoke() ?? "the shell output should arrive before the timeout");
        }
    }
}
