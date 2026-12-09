using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitExtensions.Platform;
using GitExtensions.Platform.Terminal;
using GitUI.ConsoleEmulation.PlainText;
using Iciclecreek.Terminal;
using Porta.Pty;
using Tmds.DBus.Protocol;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed partial class EmbeddedConsoleCommandRunner : IConsoleCommandRunner, IDisposable
{
    private readonly ConsoleEmulatorSettings _settings;
    private readonly Func<PtyOptions, CancellationToken, Task<IPtyConnection>> _spawn;
    private readonly Grid _control = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    private readonly TextBlock _notice = new() { IsVisible = false, Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _host = new();
    private readonly TerminalControl _terminal;
    private IPtyConnection? _connection;
    private CommandOutput? _output;
    private ProcessOperation? _operation;
    private PlainTextConsoleCommandRunner? _fallback;

    internal EmbeddedConsoleCommandRunner(ConsoleEmulatorSettings settings, Func<PtyOptions, CancellationToken, Task<IPtyConnection>> spawn)
    {
        _settings = settings;
        _spawn = spawn;
        _terminal = EmbeddedConsoleTheme.CreateTerminal(settings);
        _terminal.OutputReceived += Terminal_OutputReceived;
        _terminal.ProcessExited += Terminal_ProcessExited;
        _terminal.WritingMessage += Terminal_WritingMessage;
        _host.Content = _terminal;
        _control.Children.Add(_notice);
        Grid.SetRow(_host, 1);
        _control.Children.Add(_host);
    }

    public Control Control => _control;

    internal Control? TerminalInput => _fallback is null ? _terminal : null;

    public event EventHandler<ConsoleOutputEventArgs>? CommandOutputReceived;
    public event EventHandler<ConsoleProcessExitEventArgs>? CommandProcessExited;

    // The terminal view has no independent window to close.
    event EventHandler? IConsoleCommandRunner.ConsoleHostTerminated
    {
        add { }
        remove { }
    }

    internal static IPlainTextConsoleCommandRunner? GetPlainTextRunner(IConsoleCommandRunner runner)
        => runner is EmbeddedConsoleCommandRunner embedded ? embedded._fallback : runner as IPlainTextConsoleCommandRunner;

    public void WriteCommandProcessInput(string text)
    {
        if (_fallback is not null)
        {
            _fallback.WriteCommandProcessInput(text);
        }
        else if (_connection is not null)
        {
            // The password control supplies a newline. The terminal submits it as the Enter key.
            _control.InvokeAndForget(() => _terminal.SendInputAsync(text.ReplaceLineEndings("\r")));
        }
    }

    public void KillCommandProcess()
    {
        if (_fallback is not null)
        {
            _fallback.KillCommandProcess();
        }
        else if (StopCommand(flushOutput: true))
        {
            CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(-1));
        }
    }

    public void ResetConsole()
    {
        if (_fallback is not null)
        {
            _fallback.ResetConsole();
            return;
        }

        bool stopped = StopCommand(flushOutput: true);
        _terminal.ClearScreen();
        if (stopped)
        {
            CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(-1));
        }
    }

    public void StartCommand(string command, string arguments, string workDir, Dictionary<string, string> envVariables)
    {
        if (_fallback is not null)
        {
            _fallback.StartCommand(command, arguments, workDir, envVariables);
            return;
        }

        StopCommand();
        EnvironmentConfiguration.SetEnvironmentVariables();
        _terminal.ApplyTemplate();
        Dictionary<string, string> environment = new(envVariables, envVariables.Comparer);
        environment.TryAdd("TERM", "xterm-256color");
        environment.TryAdd("COLORTERM", "truecolor");
        bool windows = AppPlatform.IsWindows;
        PtyOptions options = new()
        {
            App = command,
            CommandLine = windows ? [arguments] : ParseArguments(arguments),
            VerbatimCommandLine = windows,
            Cwd = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : Path.GetFullPath(workDir),
            Cols = _terminal.Terminal.Cols,
            Rows = _terminal.Terminal.Rows,
            UseAsyncIo = true,
            Environment = environment,
        };

        IPtyConnection connection;
        try
        {
            connection = ThreadHelper.JoinableTaskFactory.Run(() => SpawnAsync(options));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException
            || ex is InvalidOperationException { InnerException: Win32Exception })
        {
            Trace.TraceWarning(ex.ToString());
            using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
            _notice.Text = messages.Unavailable;
            _notice.IsVisible = true;
            _fallback = new PlainTextConsoleCommandRunner(_settings);
            _fallback.CommandOutputReceived += Fallback_CommandOutputReceived;
            _fallback.CommandProcessExited += Fallback_CommandProcessExited;
            _host.Content = _fallback.Control;
            _fallback.StartCommand(command, arguments, workDir, envVariables);
            return;
        }

        _connection = connection;
        ProcessOperation operation = CommandLog.LogProcessStart(command, arguments, workDir);
        try
        {
            _terminal.Terminal.Write($"{command.Quote()} {arguments}\r\n");
            _output = new(text => CommandOutputReceived?.Invoke(this, new ConsoleOutputEventArgs(text)));
            _operation = operation;
            operation.SetProcessId(connection.Pid);
            _terminal.AttachConnection(connection);
        }
        catch (Exception ex)
        {
            _operation = null;
            StopCommand();
            operation.LogProcessEnd(ex);
            throw;
        }
    }

    public void Dispose()
    {
        _terminal.OutputReceived -= Terminal_OutputReceived;
        _terminal.ProcessExited -= Terminal_ProcessExited;
        _terminal.WritingMessage -= Terminal_WritingMessage;
        StopCommand();
        _terminal.Dispose();
        if (_fallback is not null)
        {
            _fallback.CommandOutputReceived -= Fallback_CommandOutputReceived;
            _fallback.CommandProcessExited -= Fallback_CommandProcessExited;
            _fallback.Dispose();
        }
    }

    private async Task<IPtyConnection> SpawnAsync(PtyOptions options)
    {
        // The Git executable and the bundled Git launcher keep their existing selection and host-Git fallback.
        if (FlatpakShellSettings.IsFlatpak && FlatpakShellSettings.UseHostShell.Value
            && !options.App.StartsWith("/app/", StringComparison.Ordinal)
            && options.App != AppSettings.GitCommand && options.App != "git")
        {
            try
            {
                return await FlatpakHostCommand.SpawnAsync(options, startup: null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is DBusErrorReplyException or DBusConnectFailedException or IOException or PlatformNotSupportedException)
            {
                Trace.TraceWarning(ex.ToString());
                _notice.Text = "The host terminal is unavailable. Running the command inside Flatpak.";
                _notice.IsVisible = true;
            }
        }

        return new ConsolePtyConnection(await _spawn(options, CancellationToken.None));
    }

    private bool StopCommand(bool flushOutput = false)
    {
        if (_connection is not { } connection)
        {
            return false;
        }

        _connection = null;
        CommandOutput? output = _output;
        _output = null;
        _operation?.LogProcessEnd(new OperationCanceledException("Process killed"));
        _operation = null;
        _terminal.DetachConnection();
        using (connection)
        {
            try
            {
                ThreadHelper.JoinableTaskFactory.Run(() => connection.KillAsync(entireProcessTree: true));
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
            {
                Trace.TraceWarning(ex.ToString());
            }
        }

        if (flushOutput)
        {
            output?.Append([], flush: true);
        }

        return true;
    }

    private void Terminal_OutputReceived(object? sender, OutputReceivedEventArgs e)
    {
        if (e.SessionId == _terminal.SessionId)
        {
            _output?.Append(e.Bytes.Span);
        }
    }

    private void Terminal_WritingMessage(object? sender, TerminalMessageEventArgs e)
    {
        if (e.Kind == TerminalMessageKind.ProcessExited)
        {
            e.Text = "\r\nDone\r\n";
        }
    }

    private void Terminal_ProcessExited(object? sender, ProcessExitedEventArgs e)
    {
        // DetachConnection can join the read task that posted the ProcessExited notification.
        Dispatcher.UIThread.Post(() =>
        {
            if (e.SessionId != _terminal.SessionId || _connection is not { } connection)
            {
                return;
            }

            int exitCode = e.ExitCodeKnown ? e.ExitCode : -1;
            _connection = null;
            _terminal.DetachConnection();
            connection.Dispose();
            _operation?.LogProcessEnd(exitCode);
            _operation = null;

            CommandOutput? output = _output;
            _output = null;
            output?.Append([], flush: true);
            CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(exitCode));
        }, DispatcherPriority.Background);
    }

    private void Fallback_CommandOutputReceived(object? sender, ConsoleOutputEventArgs e)
        => CommandOutputReceived?.Invoke(this, e);

    private void Fallback_CommandProcessExited(object? sender, ConsoleProcessExitEventArgs e)
        => CommandProcessExited?.Invoke(this, e);

    // ProcessStartInfo uses Windows-style quoting on Unix, where Porta requires the separate arguments.
    private static string[] ParseArguments(string arguments)
    {
        List<string> result = [];
        StringBuilder argument = new();
        bool inQuotes = false;
        bool started = false;
        int backslashes = 0;

        for (int index = 0; index < arguments.Length; index++)
        {
            char current = arguments[index];
            if (current == '\\')
            {
                started = true;
                backslashes++;
                continue;
            }

            if (current == '"')
            {
                started = true;
                argument.Append('\\', backslashes / 2);
                if (backslashes % 2 != 0)
                {
                    argument.Append('"');
                }
                else if (inQuotes && index + 1 < arguments.Length && arguments[index + 1] == '"')
                {
                    argument.Append('"');
                    index++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                backslashes = 0;
                continue;
            }

            argument.Append('\\', backslashes);
            backslashes = 0;
            if (!inQuotes && current is ' ' or '\t')
            {
                if (started)
                {
                    result.Add(argument.ToString());
                    argument.Clear();
                    started = false;
                }
            }
            else
            {
                argument.Append(current);
                started = true;
            }
        }

        if (started)
        {
            argument.Append('\\', backslashes);
            result.Add(argument.ToString());
        }

        return [.. result];
    }

    private sealed partial class CommandOutput(Action<string> publish)
    {
        private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
        private readonly StringBuilder _line = new();
        private bool _pendingCarriageReturn;

        [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[PX^_][^\x1B]*\x1B\\|[@-_])")]
        private static partial Regex TerminalSequenceRegex();

        internal void Append(ReadOnlySpan<byte> bytes, bool flush = false)
        {
            char[] decoded = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            int count = _decoder.GetChars(bytes, decoded, flush);
            foreach (char character in decoded.AsSpan(0, count))
            {
                if (_pendingCarriageReturn && character != '\n')
                {
                    Publish("\r");
                }

                _pendingCarriageReturn = character == '\r';
                if (character == '\n')
                {
                    Publish("\n");
                }
                else if (!_pendingCarriageReturn)
                {
                    _line.Append(character);
                }
            }

            if (flush)
            {
                Publish(_pendingCarriageReturn ? "\r" : string.Empty);
            }
        }

        private void Publish(string ending)
        {
            string text = TerminalSequenceRegex().Replace(_line.ToString(), "");
            _line.Clear();
            if (text.Length > 0 || ending == "\n")
            {
                publish(text + ending);
            }
        }
    }
}
