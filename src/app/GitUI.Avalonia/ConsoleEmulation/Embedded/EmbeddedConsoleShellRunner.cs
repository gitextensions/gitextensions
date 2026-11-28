using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GitCommands;
using GitUI.Compat;
using GitUI.ConsoleEmulation.PlainText;
using Iciclecreek.Terminal;
using Porta.Pty;
using XTerm.Common;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedConsoleShellRunner : IConsoleShellRunner, IDisposable
{
    private readonly ConsoleEmulatorSettings _settings;
    private readonly Func<PtyOptions, CancellationToken, Task<IPtyConnection>> _spawn;
    private readonly FlatpakHostShell? _hostShell;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Grid _control = new() { RowDefinitions = new RowDefinitions("Auto,*") };
    private readonly TextBlock _notice = new() { IsVisible = false, Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private readonly ContentControl _host = new();
    private readonly TerminalControl _terminal;
    private PlainTextConsoleShellRunner? _fallback;
    private EmbeddedShell? _shell;
    private IPtyConnection? _connection;
    private string? _startupDirectory;
    private string? _pendingDirectory;
    private bool _starting;
    private volatile bool _atPrompt;
    private bool _disposed;

    internal EmbeddedConsoleShellRunner(
        ConsoleEmulatorSettings settings,
        Func<PtyOptions, CancellationToken, Task<IPtyConnection>> spawn,
        FlatpakHostShell? hostShell = null)
    {
        _settings = settings;
        _spawn = spawn;
        _hostShell = hostShell;
        WinFormsShims.Font font = settings.Font ?? AppSettings.MonospaceFont;
        _terminal = new TerminalControl
        {
            Name = "ConsoleTerminal",
            FontFamily = settings.Font is null ? AvaloniaFontSettings.GetMonospaceFontFamily(font.Name) : new FontFamily(font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size),
            FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal,
            AllowWindowOps = false,
        };
        using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
        AutomationProperties.SetName(_terminal, messages.Name);
        EmbeddedConsoleTheme.Apply(_terminal, settings.Theme);
        _terminal.Loaded += Terminal_Loaded;
        _terminal.ProcessExited += Terminal_ProcessExited;
        _terminal.ShellStateChanged += Terminal_ShellStateChanged;
        _terminal.InputSent += Terminal_InputSent;
        _terminal.AddHandler(InputElement.KeyDownEvent, Terminal_KeyDown, RoutingStrategies.Tunnel);
        _host.Content = _terminal;
        _control.Children.Add(_notice);
        Grid.SetRow(_host, 1);
        _control.Children.Add(_host);
    }

    public Control Control => _control;

    public bool IsShellRunning => _fallback?.IsShellRunning ?? _connection is not null;

    public void ChangeWorkingDirectory(string path)
    {
        if (_disposed || string.IsNullOrWhiteSpace(path) || (!_starting && _startupDirectory is null && !IsShellRunning))
        {
            return;
        }

        if (_fallback is not null)
        {
            _fallback.ChangeWorkingDirectory(path);
            return;
        }

        _pendingDirectory = path;
        ApplyPendingDirectory();
    }

    public void FocusTerminal()
    {
        if (_fallback is not null)
        {
            _fallback.FocusTerminal();
        }
        else
        {
            _terminal.Focus();
        }
    }

    public void StartShell(string workDir)
    {
        if (_disposed || _starting || IsShellRunning)
        {
            return;
        }

        if (_fallback is not null)
        {
            _fallback.StartShell(workDir);
            return;
        }

        _startupDirectory = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : workDir;
        if (_terminal.IsLoaded)
        {
            BeginStartup();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _terminal.Loaded -= Terminal_Loaded;
        _terminal.ProcessExited -= Terminal_ProcessExited;
        _terminal.ShellStateChanged -= Terminal_ShellStateChanged;
        _terminal.InputSent -= Terminal_InputSent;
        _terminal.RemoveHandler(InputElement.KeyDownEvent, Terminal_KeyDown);
        _terminal.EndReparent();
        _terminal.Dispose();
        ReleaseConnection();
        _fallback?.Dispose();
        if (!_starting)
        {
            _lifetime.Dispose();
        }
    }

    private void Terminal_Loaded(object? sender, RoutedEventArgs e) => BeginStartup();

    private void BeginStartup()
    {
        if (_startupDirectory is not { } workDir)
        {
            return;
        }

        _startupDirectory = null;
        _starting = true;
        _control.InvokeAndForget(() => StartShellAsync(workDir));
    }

    private async Task StartShellAsync(string workDir)
    {
        EmbeddedShell? shell = null;
        IPtyConnection? connection = null;
        try
        {
            int cols = _terminal.Terminal.Cols;
            int rows = _terminal.Terminal.Rows;
            if (_hostShell is not null && FlatpakShellSettings.IsFlatpak() && FlatpakShellSettings.UseHostShell.Value)
            {
                try
                {
                    string selectedShell = AppSettings.ConEmuTerminal.Value.ToLowerInvariant();
                    (IPtyConnection hostConnection, string hostShell) = await _hostShell.SpawnAsync(workDir, cols, rows, selectedShell, _spawn, _lifetime.Token);
                    connection = hostConnection;
                    shell = new EmbeddedShell(hostShell);
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or NotSupportedException or TimeoutException)
                {
                    Trace.TraceWarning(ex.ToString());
                    using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
                    _notice.Text = messages.HostUnavailable;
                    _notice.IsVisible = true;
                }
            }

            if (connection is null)
            {
                (EmbeddedShell localShell, PtyOptions options) = await EmbeddedShell.CreateAsync(workDir, cols, rows, _lifetime.Token);
                shell = localShell;
                connection = new ConsolePtyConnection(await _spawn(options, _lifetime.Token));
            }

            if (_disposed)
            {
                return;
            }

            _terminal.AttachConnection(connection);

            // Selecting another tab can detach its logical view while Browse still owns the session.
            _terminal.BeginReparent();
            _shell = shell;
            _connection = connection;
            shell = null;
            connection = null;
            _connection.Resize(_terminal.Terminal.Cols, _terminal.Terminal.Rows);
            if (_terminal.IsEffectivelyVisible)
            {
                FocusTerminal();
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException
            || ex is InvalidOperationException { InnerException: Win32Exception })
        {
            Trace.TraceWarning(ex.ToString());
            if (!_disposed)
            {
                using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
                _notice.Text = messages.Unavailable;
                _notice.IsVisible = true;
                _fallback = new PlainTextConsoleShellRunner(_settings);
                _host.Content = _fallback.Control;
                _fallback.StartShell(_pendingDirectory ?? workDir);
            }
        }
        finally
        {
            connection?.Dispose();
            shell?.Dispose();
            _starting = false;
            if (_disposed)
            {
                _lifetime.Dispose();
            }
        }
    }

    private void Terminal_ProcessExited(object? sender, ProcessExitedEventArgs e)
    {
        // The view can raise this event from its EOF continuation, which DetachConnection joins.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && e.SessionId == _terminal.SessionId)
            {
                _terminal.DetachConnection();
                ReleaseConnection();
            }
        }, DispatcherPriority.Background);
    }

    private void ReleaseConnection()
    {
        _atPrompt = false;
        _pendingDirectory = null;
        _connection?.Dispose();
        _connection = null;
        _shell?.Dispose();
        _shell = null;
    }

    private void Terminal_ShellStateChanged(object? sender, ShellStateChangedEventArgs e)
    {
        _atPrompt = e.NewState == ShellState.Input && _terminal.ShellState == ShellState.Input;
        ApplyPendingDirectory();
    }

    private void Terminal_InputSent(object? sender, string input)
    {
        // Input can leave a partial command in the shell before Enter reaches it.
        if (input.Length > 0)
        {
            _atPrompt = false;
        }
    }

    private void Terminal_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _atPrompt = false;
        }

        if (OperatingSystem.IsWindows() && _shell?.IsBash == true && e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control
            && _terminal.Terminal.Win32InputMode && !_terminal.Terminal.Selection.HasSelection)
        {
            // Git Bash foreground jobs receive ETX, including when ConPTY advertises Win32 key records.
            e.Handled = true;
            _terminal.FollowTail();
            _control.InvokeAndForget(() => _terminal.SendInputAsync("\u0003"));
        }
    }

    private void ApplyPendingDirectory()
    {
        if (!_atPrompt || _pendingDirectory is not { } path || _shell is null)
        {
            return;
        }

        _pendingDirectory = null;
        if (_shell.GetChangeDirCommand(path) is { } command)
        {
            _atPrompt = false;
            _control.InvokeAndForget(() => _terminal.SendInputAsync(command));
        }
    }
}
