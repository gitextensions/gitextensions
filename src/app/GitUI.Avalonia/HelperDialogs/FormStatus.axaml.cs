using System.Diagnostics;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Desktop;
using GitExtensions.Shims.WinForms;
using GitExtUtils;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.Models;
using GitUI.Properties;
using GitUI.UserControls;

namespace GitUI.HelperDialogs;

// Status badge window icons replace the WinForms form icon.
public partial class FormStatus : GitExtensionsDialog
{
    private static readonly Lazy<IReadOnlyDictionary<Avalonia.Media.Imaging.Bitmap, Avalonia.Controls.WindowIcon>> _statusIcons = new(
        () => new Dictionary<Avalonia.Media.Imaging.Bitmap, Avalonia.Controls.WindowIcon>(ReferenceEqualityComparer.Instance)
        {
            [Images.StatusBadgeWaiting] = new(Images.StatusBadgeWaiting),
            [Images.StatusBadgeSuccess] = new(Images.StatusBadgeSuccess),
            [Images.StatusBadgeError] = new(Images.StatusBadgeError),
        });

    private readonly bool _useDialogSettings;

    // Avalonia can close the dialog while a command is still waiting for its exit callback.
    private bool? _errorOccurred;
    private bool _consoleClosed;

    private protected Action<FormStatus>? ProcessCallback;
    private protected Action<FormStatus>? AbortCallback;

    /// <summary>For the visual designer and the XAML loader only, like WinForms.</summary>
    /// <remarks>
    ///  The dialog is built the same way as at run time, but without commands: starting an
    ///  operation from it is an error, which <see cref="GitModuleForm.UICommands"/> reports.
    /// </remarks>
    public FormStatus()
        : this(commands: null, PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: false)
    {
    }

    /// <param name="commands">The commands, or <see langword="null"/> for the designer.</param>
    public FormStatus(IGitUICommands? commands, IConsoleEmulatorsRegistry consoleEmulatorsRegistry, bool useDialogSettings)
        : base(commands, enablePositionRestore: true)
    {
        _useDialogSettings = useDialogSettings;

        ConsoleCommandRunner = consoleEmulatorsRegistry.CreateCommandController();

        ConsoleCommandRunner.ConsoleHostTerminated += (s, e) =>
        {
            // This means the control is not visible anymore, no use in keeping.
            // Expected scenario: user hits ESC in the prompt after the git process exits
            Close();
        };

        InitializeComponent();
        SetIcon(Images.StatusBadgeWaiting);

        // Event hookups, like the Designer file does in WinForms (Avalonia's compiled XAML
        // requires exact RoutedEventArgs handler signatures, which the ported handlers keep
        // from upstream as EventArgs).
        ShowPassword.IsCheckedChanged += ShowPassword_CheckedChanged;
        KeepDialogOpen.IsCheckedChanged += KeepDialogOpen_CheckedChanged;
        Ok.Click += Ok_Click;
        Abort.Click += Abort_Click;
        PasswordInput.PasswordEntered += PasswordInput_PasswordEntered;

        pnlOutput.Children.Add(ConsoleCommandRunner.Control);

        ShowPassword.IsChecked = AppSettings.ShowProcessDialogPasswordInput;

        if (_useDialogSettings)
        {
            KeepDialogOpen.IsChecked = !AppSettings.CloseProcessDialog;
        }
        else
        {
            KeepDialogOpen.IsVisible = false;
        }

        InitializeComplete();
    }

    public string? ProcessString { get; protected init; }
    public string? ProcessArguments { get; set; }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <remarks>Avalonia closes the window before releasing its managed console runner.</remarks>
    protected void Dispose()
    {
        (ConsoleCommandRunner as IDisposable)?.Dispose();
    }

    private protected IConsoleCommandRunner ConsoleCommandRunner { get; }

    /// <summary>
    /// Gets the logged output text. Note that this is a separate string from what you see in the console output control.
    /// For instance, progress messages might be skipped; other messages might be added manually.
    /// </summary>
    private protected FormStatusOutputLog OutputLog { get; } = new();

    public bool ErrorOccurred()
    {
        return _errorOccurred == true;
    }

    public string GetOutputString()
    {
        return OutputLog.GetString();
    }

    public void Retry()
    {
        if (_consoleClosed)
        {
            return;
        }

        Reset();
        if (!_consoleClosed)
        {
            ProcessCallback?.Invoke(this);
        }
    }

    public static void ShowErrorDialog(IWin32Window? owner, IGitUICommands commands, string text, params string[] output)
    {
        using FormStatus form = new(commands, consoleEmulatorsRegistry: PlainTextConsoleEmulatorsRegistry.Instance, useDialogSettings: true);
        form.Text = text;
        if (output?.Length > 0)
        {
            IPlainTextConsoleCommandRunner commandRunner = (IPlainTextConsoleCommandRunner)form.ConsoleCommandRunner;
            foreach (string line in output)
            {
                commandRunner.WriteOutputText(line);
            }
        }

        form.ProgressBar.IsVisible = false;
        form.KeepDialogOpen.IsVisible = false;
        form.ShowPassword.IsVisible = false;
        form.PasswordInput.IsVisible = false;
        form.Abort.IsVisible = false;

        // We know that an operation (whatever it may have been) has failed, so set the error state.
        form.Done(isSuccess: false);

        form.ShowDialog(owner);
    }

    protected override void OnFormClosed(EventArgs e)
    {
        // Avalonia funnels native window closure through the original form hook.
        _consoleClosed = true;
        _errorOccurred ??= true;
        TaskbarProgress.Clear();
        Dispose();
        base.OnFormClosed(e);
    }

    // Framework constraint: Avalonia supplies a closing veto rather than CP_NOCLOSE_BUTTON.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // disable the control box close action
        if (e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        // If the dialog was invoked via ShowErrorDialog, there is no operation to invoke
        // it has already failed (i.e. completed).
        if (!ErrorOccurred())
        {
            Start();
        }
    }

    private protected void Done(bool isSuccess)
    {
        if (_consoleClosed)
        {
            return;
        }

        _errorOccurred = !isSuccess;

        try
        {
            RunProcessInfo runProcessInfo = new(ProcessString!, ProcessArguments!, GetOutputString(), DateTime.Now);
            UICommands.GetRequiredService<IOutputHistoryRecorder>().RecordHistory(runProcessInfo);
        }
        catch (Exception exception)
        {
            // Do nothing
            Trace.WriteLine(exception);
        }

        ShowPassword.IsVisible = false;
        PasswordInput.IsVisible = false;
        ProgressBar.IsVisible = false;
        Ok.IsEnabled = true;
        Ok.Focus();
        AcceptButton = Ok;
        Abort.IsEnabled = false;
        TaskbarProgress.SetProgress(isSuccess ? TaskbarProgressBarState.Normal : TaskbarProgressBarState.Error, 100, 100);
        SetIcon(isSuccess ? Images.StatusBadgeSuccess : Images.StatusBadgeError);

        if (isSuccess && (_useDialogSettings && AppSettings.CloseProcessDialog))
        {
            Close();
        }
    }

    private protected void Reset()
    {
        SetIcon(Images.StatusBadgeWaiting);
        _errorOccurred = null;
        ConsoleCommandRunner.ResetConsole();
        OutputLog.Clear();
        ShowPassword.IsVisible = true;
        PasswordInput.IsVisible = ShowPassword.IsChecked != false;
        ProgressBar.IsVisible = true;
        Ok.IsEnabled = false;
        ActiveControl = PasswordInput.IsVisible ? PasswordInput : (ConsoleCommandRunner as EmbeddedConsoleCommandRunner)?.TerminalInput;
    }

    private void SetIcon(Avalonia.Media.Imaging.Bitmap image)
    {
        Icon = _statusIcons.Value[image];
    }

    private protected async Task SetProgressAsync(string text)
    {
        // This has to happen on the UI thread
        await this.SwitchToMainThreadAsync();

        int index = text.LastIndexOf('%');
        if (index > 4 && int.TryParse(text.AsSpan(index - 3, 3), out int progressValue) && progressValue >= 0)
        {
            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = Math.Min(100, progressValue);
            TaskbarProgress.SetProgress(TaskbarProgressBarState.Normal, progressValue, 100);
        }

        // Show last progress message in the title, unless it's showing in the control body already
        if (EmbeddedConsoleCommandRunner.GetPlainTextRunner(ConsoleCommandRunner) is not null)
        {
            Text = text;
        }
    }

    private void Start()
    {
        if (ProcessCallback is null)
        {
            throw new InvalidOperationException("You can't load the form without a ProcessCallback");
        }

        if (AbortCallback is null)
        {
            Abort.IsVisible = false;
        }

        TaskbarProgress.SetState(TaskbarProgressBarState.Indeterminate);

        Reset();

        // Avalonia can close the window while the console is resetting on the dispatcher.
        if (!_consoleClosed)
        {
            ProcessCallback(this);
        }
    }

    private void Abort_Click(object sender, EventArgs e)
    {
        try
        {
            AbortCallback?.Invoke(this);
            OutputLog.Append(Environment.NewLine + "Aborted");  // TODO: write to display control also, if we pull the function up to this base class
            Done(isSuccess: false);
            DialogResult = DialogResult.Abort;
        }
        catch
        {
        }
    }

    private void KeepDialogOpen_CheckedChanged(object sender, EventArgs e)
    {
        AppSettings.CloseProcessDialog.Value = KeepDialogOpen.IsChecked != true;

        // Maintain the invariant: if changing to "don't keep" and conditions are such that the dialog would have closed in dont-keep mode, then close it
        // Not checking for UseDialogSettings because checkbox is only visible with True
        if ((KeepDialogOpen.IsChecked != true /* keep off */) && Ok.IsEnabled /* done */ && (_errorOccurred == false /* and successful */))
        {
            Close();
        }
    }

    private void ShowPassword_CheckedChanged(object sender, EventArgs e)
    {
        AppSettings.ShowProcessDialogPasswordInput.Value = ShowPassword.IsChecked == true;
        PasswordInput.IsVisible = ShowPassword.IsChecked != false;
    }

    private void PasswordInput_PasswordEntered(object sender, TextEventArgs e)
    {
        ConsoleCommandRunner.WriteCommandProcessInput($"{e.Text}\n");
    }

    private void Ok_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.OK;
        Close();
    }
}
