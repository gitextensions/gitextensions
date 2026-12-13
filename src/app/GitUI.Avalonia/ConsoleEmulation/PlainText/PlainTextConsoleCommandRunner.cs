using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Git.Extensions;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Git;
using GitExtUtils;
using GitUI.Compat;
using Microsoft;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ConsoleEmulation.PlainText;

// The RichTextBox becomes a read-only AvaloniaEdit control and the WinForms timer a
// DispatcherTimer.

/// <summary>
///  Displays redirected process output in an edit box when no embedded terminal is being used.
/// </summary>
public sealed class PlainTextConsoleCommandRunner : UserControl, IPlainTextConsoleCommandRunner, IDisposable
{
    private readonly TextEditor _editbox;

    private volatile Process? _process;

    private Action? _logProcessKilled;

    private ProcessOutputThrottle? _outputThrottle;

    private StreamWriter? _input;

    private bool _isDisposed;

    public PlainTextConsoleCommandRunner()
        : this(new ConsoleEmulatorSettings(Theme: null, Font: null))
    {
    }

    internal PlainTextConsoleCommandRunner(ConsoleEmulatorSettings settings)
    {
        WinFormsShims.Font font = settings.Font ?? AppSettings.MonospaceFont;
        _editbox = new ThemeAwareTextEditor
        {
            Name = "ConsoleOutput",
            FontFamily = settings.Font is null ? AvaloniaFontSettings.GetMonospaceFontFamily(font.Name) : new FontFamily(font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size),
            FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal,
            IsReadOnly = true,
            ShowLineNumbers = false,
            WordWrap = false,
        };
        _editbox.Classes.Add("gitextensions-plain-console-output");
        _editbox.Options.EnableHyperlinks = true;
        _editbox.Options.EnableEmailHyperlinks = true;
        _editbox.Options.RequireControlModifierForHyperlinkClick = false;

        // AvaloniaEdit raises link activation from the text view and otherwise launches the shell on the window.
        _editbox.TextArea.TextView.AddHandler(VisualLineLinkText.OpenUriEvent, editbox_LinkClicked, RoutingStrategies.Bubble);
        Content = _editbox;

        _outputThrottle = new ProcessOutputThrottle(AppendMessage);

        void AppendMessage(string text)
        {
            DebugHelpers.Assert(text is not null, "text is not null");
            if (_isDisposed)
            {
                return;
            }

            DebugHelpers.Assert(Dispatcher.UIThread.CheckAccess(), "!InvokeRequired");

            _editbox.IsVisible = true;
            _editbox.Text += text;
            _editbox.CaretOffset = _editbox.Text.Length;
            _editbox.ScrollToEnd();
        }
    }

    public Control Control => this;

    // The portable plain-text control also hosts an interactive shell outside process dialogs.
    internal bool IsInteractiveShell { get; init; }

    public event EventHandler<ConsoleOutputEventArgs>? CommandOutputReceived;

    public event EventHandler<ConsoleProcessExitEventArgs>? CommandProcessExited;

    // Editbox-based output never terminates independently; event is required by the interface.
#pragma warning disable CS0067
    public event EventHandler? ConsoleHostTerminated;
#pragma warning restore CS0067

    public void WriteOutputText(string text)
    {
        _outputThrottle?.Append(text);
    }

    public void WriteCommandProcessInput(string text)
    {
        Validates.NotNull(_input);
        _input.Write(text);
        _input.Flush();
    }

    public void KillCommandProcess()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            throw new InvalidOperationException("This operation is to be executed on the home thread.");
        }

        if (_process is not { } process)
        {
            return;
        }

        // Invalidate this command before its terminating process or readers can report output.
        _process = null;
        StreamWriter? input = _input;
        _input = null;
        Action? logProcessKilled = _logProcessKilled;
        _logProcessKilled = null;
        logProcessKilled?.Invoke();

        try
        {
            process.TerminateTree();
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex);
        }

        process.Dispose();
        input?.Dispose();
        CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(-1));
    }

    public void ResetConsole()
    {
        KillCommandProcess();
        _outputThrottle?.Clear();
        _editbox.Text = "";
        _editbox.IsVisible = false;
    }

    public void StartCommand(string command, string arguments, string workDir, Dictionary<string, string> envVariables)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        ProcessOperation operation = CommandLog.LogProcessStart(command, arguments, workDir);

        WriteOutputText($"{command.Quote()} {arguments}{Environment.NewLine}");

        try
        {
            EnvironmentConfiguration.SetEnvironmentVariables();

            KillCommandProcess();

            _logProcessKilled = () => operation.LogProcessEnd(new Exception("Process killed"));

            // process used to execute external commands
            Encoding outputEncoding = GitModule.SystemEncoding;
            ProcessStartInfo startInfo = new()
            {
                UseShellExecute = false,
                ErrorDialog = false,
                CreateNoWindow = !AppSettings.ShowGitCommandLine,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = outputEncoding,
                StandardErrorEncoding = outputEncoding,
                FileName = command,
                Arguments = arguments,
                WorkingDirectory = workDir
            };

            foreach ((string name, string value) in envVariables)
            {
                startInfo.EnvironmentVariables[name] = value;
            }

            if (IsInteractiveShell)
            {
                GitProcessEnvironment.RestoreTerminalEnvironment(startInfo.Environment);
            }

            Process process = new() { StartInfo = startInfo };
            _process = process;

            process.StartInOwnProcessGroup();
            operation.SetProcessId(process.Id);
            _input = process.StandardInput;
            AsyncStreamReader outputReader = new(process.StandardOutput, output => ForwardOutput(process, output));
            AsyncStreamReader errorReader = new(process.StandardError, output => ForwardOutput(process, output));

            // Install the readers before allowing a short-lived process to dispatch its exit.
            _process.Exited += delegate
            {
                ThreadHelper.FileAndForget(async () =>
                {
                    using (outputReader)
                    using (errorReader)
                    {
                        await this.SwitchToMainThreadAsync();
                        if (!ReferenceEquals(_process, process))
                        {
                            outputReader.CancelOperation();
                            errorReader.CancelOperation();
                            return;
                        }

                        // The process is exited already, but this command waits also until all output is received.
                        // Only WaitForExit when someone is connected to the exited event. For some reason a
                        // null reference is thrown sometimes when staging/unstaging in the commit dialog when
                        // we wait for exit, probably a timing issue...
                        try
                        {
                            // WaitForExit[Async] blocks here for unknown reason if the process has already exited
                            if (!process.HasExited)
                            {
                                await process.WaitForExitAsync();
                            }
                        }
                        catch (Exception ex)
                        {
                            operation.LogProcessEnd(ex);
                        }

                        if (!ReferenceEquals(_process, process))
                        {
                            // The process has been killed meanwhile.
                            outputReader.CancelOperation();
                            errorReader.CancelOperation();
                            return;
                        }

                        int exitCode = process.ExitCode;
                        using CancellationTokenSource eofTimeoutTokenSource = new(millisecondsDelay: 5000);
                        await outputReader.WaitUntilEofAsync(eofTimeoutTokenSource.Token);
                        await errorReader.WaitUntilEofAsync(eofTimeoutTokenSource.Token);

                        await this.SwitchToMainThreadAsync();
                        if (!ReferenceEquals(_process, process))
                        {
                            return;
                        }

                        // Detach this writer before yielding so a replacement cannot dispose it again.
                        StreamWriter? input = _input;
                        _input = null;
                        if (input is not null)
                        {
                            await input.DisposeAsync();
                        }

                        await this.SwitchToMainThreadAsync();
                        if (!ReferenceEquals(_process, process))
                        {
                            return;
                        }

                        _logProcessKilled = null;
                        operation.LogProcessEnd(exitCode);
                        WriteOutputText(TranslatedStrings.Done);
                        process.Dispose();
                        _process = null;
                        _outputThrottle?.Stop(flush: true);
                        CommandProcessExited?.Invoke(this, new ConsoleProcessExitEventArgs(exitCode));
                    }
                });
            };

            process.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            operation.LogProcessEnd(ex);
            ex.Data.Add("command", command);
            ex.Data.Add("arguments", arguments);
            throw;
        }

        return;

        void ForwardOutput(Process process, string output)
        {
            output = output.Replace("\r\n", "\n");

            for (int startIndex = 0; startIndex < output.Length;)
            {
                if (!ReferenceEquals(_process, process))
                {
                    return;
                }

                int nextLineStart = output.IndexOfAny(Delimiters.LineFeedAndCarriageReturnSearchValues, startIndex) + 1;
                if (nextLineStart == 0)
                {
                    nextLineStart = output.Length;
                }

                string outputLine = output[startIndex..nextLineStart];
                CommandOutputReceived?.Invoke(this, new ConsoleOutputEventArgs(outputLine));

                startIndex = nextLineStart;
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        // AvaloniaEdit's routed link handler and dispatcher timer belong to this runner's lifetime.
        Dispatcher.UIThread.VerifyAccess();
        _isDisposed = true;
        _outputThrottle?.Dispose();
        _outputThrottle = null;
        _editbox.TextArea.TextView.RemoveHandler(VisualLineLinkText.OpenUriEvent, editbox_LinkClicked);
        KillCommandProcess();
    }

    private void editbox_LinkClicked(object? sender, OpenUriRoutedEventArgs e)
    {
        e.Handled = true;
        try
        {
            OsShellUtil.OpenUrlInDefaultBrowser(e.Uri.ToString());
        }
        catch (Exception ex)
        {
            MessageBoxes.ShowError(ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window, ex.Message);
        }
    }

    #region ProcessOutputThrottle

    private sealed class ProcessOutputThrottle : IDisposable
    {
        private readonly Lock _textToAddLock = new();
        private readonly StringBuilder _textToAdd = new();
        private readonly DispatcherTimer _timer;
        private readonly Action<string> _doOutput;

        /// <param name="doOutput">Will be called on the UI thread.</param>
        public ProcessOutputThrottle(Action<string> doOutput)
        {
            _doOutput = doOutput;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1) };
            _timer.Tick += delegate { FlushOutput(); };
            _timer.Start();
        }

        public void Stop(bool flush)
        {
            if (flush)
            {
                FlushOutput();
            }

            _timer.Stop();
        }

        /// <remarks>Can be called on any thread.</remarks>
        public void Append(string text)
        {
            lock (_textToAddLock)
            {
                _textToAdd.Append(text);
            }
        }

        public void FlushOutput()
        {
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(100);
            _timer.Start();

            string textToAdd = "";
            lock (_textToAddLock)
            {
                if (_textToAdd.Length > 0)
                {
                    textToAdd = _textToAdd.ToString();
                    _textToAdd.Clear();
                }
            }

            if (textToAdd.Length > 0)
            {
                _doOutput?.Invoke(textToAdd);
            }
        }

        public void Clear()
        {
            lock (_textToAddLock)
            {
                _textToAdd.Clear();
            }
        }

        public void Dispose()
        {
            Stop(flush: false);

            // clear will lock, to prevent outputting to disposed object
            Clear();
        }
    }

    #endregion
}
