using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using GitExtensions.Platform.Terminal;
using GitUI.Compat;

namespace GitUI.ConsoleEmulation.PlainText;

/// <summary>
///  Hosts the platform shell using the portable redirected-process console runner.
/// </summary>
internal sealed class PlainTextConsoleShellRunner : IConsoleShellRunner, IDisposable
{
    private readonly TextBox _commandInput;
    private readonly PlainTextConsoleCommandRunner _commandRunner;
    private readonly Grid _control;
    private bool _isDisposed;

    public PlainTextConsoleShellRunner()
        : this(new ConsoleEmulatorSettings(Theme: null, Font: null))
    {
    }

    internal PlainTextConsoleShellRunner(ConsoleEmulatorSettings settings)
    {
        _commandRunner = new PlainTextConsoleCommandRunner(settings) { IsInteractiveShell = true };
        _commandRunner.CommandOutputReceived += CommandRunner_CommandOutputReceived;
        _commandRunner.CommandProcessExited += CommandRunner_CommandProcessExited;
        _commandInput = new TextBox
        {
            Name = "ConsoleInput",
            FontFamily = new FontFamily(settings.Font?.Name ?? "monospace"),
            Margin = new Avalonia.Thickness(0),
        };
        if (settings.Font is not null)
        {
            _commandInput.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(settings.Font.Size);
            _commandInput.FontStyle = settings.Font.Italic ? FontStyle.Italic : FontStyle.Normal;
            _commandInput.FontWeight = settings.Font.Bold ? FontWeight.Bold : FontWeight.Normal;
        }

        _commandInput.KeyDown += CommandInput_KeyDown;

        _control = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
        };
        _control.Children.Add(_commandRunner);
        Grid.SetRow(_commandInput, 1);
        _control.Children.Add(_commandInput);
    }

    internal static bool IsShellAvailable => ShellCatalog.IsPlainShellAvailable();

    public Control Control => _control;

    public bool IsShellRunning { get; private set; }

    public void ChangeWorkingDirectory(string path)
    {
        if (!IsShellRunning)
        {
            return;
        }

        _commandRunner.WriteCommandProcessInput(ShellCatalog.GetPlainChangeDirectoryCommand(path));
    }

    public void FocusTerminal()
    {
        _commandInput.Focus();
    }

    public void StartShell(string workDir)
    {
        if (_isDisposed || IsShellRunning)
        {
            return;
        }

        (string shell, string arguments, Dictionary<string, string> environment) = ShellCatalog.GetPlainShell();
        _commandRunner.StartCommand(shell, arguments, workDir, environment);
        IsShellRunning = true;
        FocusTerminal();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _commandInput.KeyDown -= CommandInput_KeyDown;
        _commandRunner.CommandOutputReceived -= CommandRunner_CommandOutputReceived;
        _commandRunner.CommandProcessExited -= CommandRunner_CommandProcessExited;
        _commandRunner.Dispose();
        IsShellRunning = false;
    }

    private void CommandInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !IsShellRunning)
        {
            return;
        }

        _commandRunner.WriteCommandProcessInput((_commandInput.Text ?? string.Empty) + Environment.NewLine);
        _commandInput.Text = string.Empty;
        e.Handled = true;
    }

    private void CommandRunner_CommandProcessExited(object? sender, ConsoleProcessExitEventArgs e)
    {
        IsShellRunning = false;
    }

    private void CommandRunner_CommandOutputReceived(object? sender, ConsoleOutputEventArgs e)
    {
        _commandRunner.WriteOutputText(e.Text);
    }
}
