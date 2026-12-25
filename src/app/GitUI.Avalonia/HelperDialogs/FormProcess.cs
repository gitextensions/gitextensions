using Avalonia.Input;
using Avalonia.Interactivity;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Terminal;
using GitExtensions.Shims.WinForms;
using GitExtUtils;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.Embedded;

namespace GitUI.HelperDialogs;

/// <param name="isError">if command finished with error.</param>
/// <param name="form">this form.</param>
/// <returns>if handled.</returns>
public delegate bool HandleOnExit(ref bool isError, FormProcess form);

public class FormProcess : FormStatus
{
    public string Remote { get; set; }
    public string? ProcessInput { get; }
    public readonly string WorkingDirectory;
    public HandleOnExit? HandleOnExitCallback { get; set; }
    public readonly Dictionary<string, string> ProcessEnvVariables = [];

    private FormProcess(IGitUICommands commands, IConsoleEmulatorsRegistry consoleEmulatorsRegistry, ArgumentString arguments, string workingDirectory, string? input, bool useDialogSettings, string? process)
        : base(commands, consoleEmulatorsRegistry, useDialogSettings)
    {
        ProcessCallback = ProcessStart;
        AbortCallback = ProcessAbort;
        Remote = "";
        ProcessInput = input;
        WorkingDirectory = workingDirectory;

        if (process is null)
        {
            string wslDistro = AppSettings.WslGitEnabled ? PathUtil.GetWslDistro(workingDirectory) : "";
            if (!string.IsNullOrEmpty(wslDistro))
            {
                process = AppSettings.WslCommand;

                // In some WSL environments the current working directory is not passed along to the git command without using the `--cd` argument. Adding it to
                // the command line is required for these environments. For those that do not need it using the argument is just redundant.
                // `--exec` bypasses the distro's default login shell. Without it, wsl.exe re-parses the git command line through that shell
                // (e.g. zsh), which glob-expands patterns like "--exclude=refs/sessions/**" before git ever sees them. zsh's default
                // "nomatch" behaviour then aborts the whole command with a non-zero exit and no output when the pattern matches nothing,
                // which silently empties revision/diff output for any repo whose distro defaults to zsh (or any shell) with that setting.
                arguments = $"-d {wslDistro} --cd {WorkingDirectory.RemoveTrailingPathSeparator().Quote()} --exec {AppSettings.WslGitCommand} {arguments}";
            }
        }

        ProcessString = process ?? AppSettings.GitCommand;
        ProcessArguments = arguments;

        string displayPath = PathUtil.GetDisplayPath(WorkingDirectory);
        if (!string.IsNullOrWhiteSpace(displayPath))
        {
            Text += $" ({displayPath})";
        }

        ConsoleCommandRunner.CommandProcessExited += (_, args) => OnExit(args.ExitCode);
        ConsoleCommandRunner.CommandOutputReceived += DataReceivedCore;

        // Avalonia routes Escape through the terminal before it reaches the window's bubbling handler.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = ProcessCmdKey(e.Key, e.KeyModifiers);
            }
        }, RoutingStrategies.Tunnel);
    }

    public FormProcess(IGitUICommands commands, ArgumentString arguments, string workingDirectory, string? input, bool useDialogSettings, string? process = null)
        : this(commands, consoleEmulatorsRegistry: commands.GetRequiredService<IConsoleEmulatorsRegistry>(), arguments, workingDirectory, input, useDialogSettings, process)
    {
    }

    // Keep the selected script route through both the PTY and the redirected console.
    internal static bool ShowScript(IWin32Window? owner, IGitUICommands commands, ScriptLaunch script, string workingDirectory)
    {
        using FormProcess dialog = new(commands, script.Arguments, workingDirectory, null, !script.KeepOpen, script.Command);
        if (dialog.ConsoleCommandRunner is EmbeddedConsoleCommandRunner terminal)
        {
            terminal.IsScript = true;
        }

        dialog.ShowDialog(owner);
        return !dialog.ErrorOccurred();
    }

    // Note that "DialogResult FormProcess.ShowDialog(owner)" may exit when the process (command) finishes,
    // so that result is other than OK or Cancel.

    public static bool ShowDialog(IWin32Window? owner, IGitUICommands commands, ArgumentString arguments, string workingDirectory, string? input, bool useDialogSettings, string? process = null)
        => ShowDialog(owner, commands, arguments, workingDirectory, input, useDialogSettings, out string _, process);

    public static bool ShowDialog(IWin32Window? owner, IGitUICommands commands, ArgumentString arguments, string workingDirectory, string? input, bool useDialogSettings, out string output, string? process = null)
    {
        DebugHelpers.Assert(owner is not null, "Progress window must be owned by another window! This is a bug, please correct and send a pull request with a fix.");

        using FormProcess formProcess = new(commands, arguments, workingDirectory, input, useDialogSettings, process);
        formProcess.ShowDialog(owner);
        output = formProcess.GetOutputString();

        return !formProcess.ErrorOccurred();
    }

    public static string ReadDialog(IWin32Window? owner, IGitUICommands commands, ArgumentString arguments, string workingDirectory, string? input, bool useDialogSettings)
    {
        DebugHelpers.Assert(owner is not null, "Progress window must be owned by another window! This is a bug, please correct and send a pull request with a fix.");

        using FormProcess formProcess = new(commands, arguments, workingDirectory, input, useDialogSettings);
        formProcess.ShowDialog(owner);
        return formProcess.GetOutputString();
    }

    protected virtual void BeforeProcessStart()
    {
    }

    // The portable form translates Avalonia key input into the original command boundary.
    protected override bool ProcessCmdKey(Key key, KeyModifiers keyModifiers)
    {
        if (key == Key.Escape && keyModifiers == KeyModifiers.None)
        {
            Close();
            return true;
        }

        return base.ProcessCmdKey(key, keyModifiers);
    }

    private void ProcessStart(FormStatus form)
    {
        BeforeProcessStart();

        try
        {
            ConsoleCommandRunner.StartCommand(ProcessString!, ProcessArguments!, WorkingDirectory, ProcessEnvVariables);

            if (!string.IsNullOrEmpty(ProcessInput))
            {
                throw new NotSupportedException("No non-NULL usages of ProcessInput are currently expected.");  // Not implemented with all terminal variations, so let's postpone until there's at least one non-null case
/*
                Thread.Sleep(500);
                Process.StandardInput.Write(ProcessInput);
                AddMessageLine(string.Format(":: Wrote [{0}] to process!\r\n", ProcessInput));
*/
            }
        }
        catch (Exception e)
        {
            MessageBoxes.ShowError(this, e.ToStringWithData(), "Failed to run command");
            OnExit(1);
        }
    }

    private void ProcessAbort(FormStatus form)
    {
        KillProcess();
    }

    protected void KillProcess()
    {
        try
        {
            ConsoleCommandRunner.KillCommandProcess();

            GitModule module = new(UICommands.GetRequiredService<IGitExecutorProvider>(), WorkingDirectory);
            module.UnlockIndex(includeSubmodules: true);
        }
        catch
        {
            // no-op
        }
    }

    /// <param name="isError">if command finished with error.</param>
    /// <returns>if handled.</returns>
    protected virtual bool HandleOnExit(ref bool isError)
    {
        return HandleOnExitCallback is not null && HandleOnExitCallback(ref isError, this);
    }

    private void OnExit(int exitcode)
    {
        this.InvokeAndForget(() =>
        {
            bool isError;
            try
            {
                isError = exitcode != 0;

                if (HandleOnExit(ref isError))
                {
                    return;
                }
            }
            catch
            {
                isError = true;
            }

            Done(!isError);
        });
    }

    protected virtual void DataReceived(object sender, ConsoleOutputEventArgs e)
    {
    }

    private void DataReceivedCore(object? sender, ConsoleOutputEventArgs e)
    {
        // CarriageReturn has its literal meaning here, i.e. it is not a line end, but terminates transient progress information
        if (e.Text.EndsWith(Delimiters.CarriageReturn))
        {
            this.InvokeAndForget(() => SetProgressAsync(e.Text.TrimEnd()));
        }
        else
        {
            const string ansiSuffix = "\u001B[K";
            string line = e.Text.Replace(ansiSuffix, "");

            // To the internal log (which can be then retrieved as full text from this form)
            OutputLog.Append(line);

            if (EmbeddedConsoleCommandRunner.GetPlainTextRunner(ConsoleCommandRunner) is { } plainTextRunner)
            {
                // Plain text emulator is not emitting process output, so do it manually
                plainTextRunner.WriteOutputText(line);

                if (!line.EndsWith(Delimiters.LineFeed))
                {
                    this.InvokeAndForget(() =>
                    {
                        if (ShowPassword.IsChecked == false)
                        {
                            ShowPassword.IsChecked = null;
                            PasswordInput.Focus();
                        }
                    });
                }
            }
        }

        DataReceived(sender!, e);
    }

    public static bool IsOperationAborted(string dialogResult)
        => dialogResult.Trim(Delimiters.LineFeedAndCarriageReturn) == "Aborted";
}
