using GitExtensions.Extensibility.Git;
using GitUI.HelperDialogs;

namespace GitUI.CommandsDialogs;

public sealed partial class FormAddFiles : GitModuleForm
{
    // A native Git progress dialog dispatches both buttons while its operation is active.
    private bool _processInProgress;

    public FormAddFiles()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormAddFiles(IGitUICommands commands, string? addFile = null)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();

        ShowFiles.Click += ShowFilesClick;
        AddFiles.Click += AddFilesClick;
        Filter.Text = addFile ?? ".";
        AcceptButton = AddFiles;

        InitializeComplete();
    }

    private void ShowFilesClick(object? sender, EventArgs e)
    {
        string arguments = string.Format("add --dry-run{0} {1}", force.IsChecked == true ? " -f" : string.Empty, Filter.Text);
        RunGitAdd(arguments);
    }

    private void AddFilesClick(object? sender, EventArgs e)
    {
        string arguments = string.Format("add{0} {1}", force.IsChecked == true ? " -f" : string.Empty, Filter.Text);
        if (RunGitAdd(arguments))
        {
            Close();
        }
    }

    // The native process keeps the same repository and window while it pumps the dispatcher.
    private bool RunGitAdd(string arguments)
    {
        if (!IsVisible || _processInProgress)
        {
            return false;
        }

        _processInProgress = true;
        try
        {
            IGitModule module = Module;
            return FormProcess.ShowDialog(this, UICommands, arguments, module.WorkingDir, input: null, useDialogSettings: false)
                && IsVisible && ReferenceEquals(Module, module);
        }
        finally
        {
            _processInProgress = false;
        }
    }
}
