using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.HelperDialogs;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// Opening a submodule uses another in-process Avalonia browser.
public sealed partial class FormMergeSubmodule : GitModuleForm
{
    private readonly TranslationString _stageFilename = new("Stage {0}");
    private readonly TranslationString _deleted = new("deleted");

    private readonly string _filename = string.Empty;

    // The native checkout and error dialogs can dispatch another submodule action.
    private bool _submoduleOperationInProgress;

    public FormMergeSubmodule()
    {
        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
    }

    public FormMergeSubmodule(IGitUICommands commands, string filename)
        : base(commands, true)
    {
        _filename = filename;

        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
        lbSubmodule.Text = filename;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormMergeSubmodule_Load(this, e);
    }

    private void InitializeStaticContent()
    {
        btRefresh.Click += btRefresh_Click;
        btStageCurrent.Click += btStageCurrent_Click;
        btOpenSubmodule.Click += btOpenSubmodule_Click;
        btCheckoutBranch.Click += btCheckoutBranch_Click;
        AcceptButton = btOpenSubmodule;
    }

    // The portable form exposes its runtime load through an override.
    private void FormMergeSubmodule_Load(object sender, EventArgs e)
    {
        ConflictData item = ThreadHelper.JoinableTaskFactory.Run(() => Module.GetConflictAsync(_filename));

        tbBase.Text = item.Base.ObjectId.IsZero ? _deleted.Text : item.Base.ObjectId.ToString();
        tbLocal.Text = item.Local.ObjectId.IsZero ? _deleted.Text : item.Local.ObjectId.ToString();
        tbRemote.Text = item.Remote.ObjectId.IsZero ? _deleted.Text : item.Remote.ObjectId.ToString();
        RefreshCurrentRevision();

        // The checkout action requires the two revisions passed to the branch dialog.
        btCheckoutBranch.IsEnabled = !item.Local.ObjectId.IsZero && !item.Remote.ObjectId.IsZero;
    }

    private void btRefresh_Click(object? sender, EventArgs e)
        => RefreshCurrentRevision();

    private void RefreshCurrentRevision()
    {
        tbCurrent.Text = Module.GetSubmodule(_filename).GetCurrentCheckout() is { IsZero: false } id
            ? id.ToString()
            : string.Empty;
    }

    private void StageSubmodule()
    {
        // The submodule name comes from a specific conflict path.
        GitArgumentBuilder arguments = new("add", gitOptions: "--literal-pathspecs")
        {
            "--",
            _filename.QuoteNE()
        };
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        ExecutionResult result = module.GitExecutable.Execute(arguments, throwOnErrorExit: false);
        if (!result.ExitedSuccessfully || !string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            string text = string.Format(_stageFilename.Text, _filename);
            FormStatus.ShowErrorDialog(this, commands, text, text, result.AllOutput);
        }

        if (result.ExitedSuccessfully && IsVisible && ReferenceEquals(Module, module))
        {
            DialogResult = WinFormsShims.DialogResult.OK;
            Close();
        }
    }

    private void btStageCurrent_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || _submoduleOperationInProgress)
        {
            return;
        }

        _submoduleOperationInProgress = true;
        try
        {
            StageSubmodule();
        }
        finally
        {
            _submoduleOperationInProgress = false;
        }
    }

    private void btOpenSubmodule_Click(object? sender, EventArgs e)
    {
        FormBrowse form = new(UICommands.WithWorkingDirectory(Module.GetSubmoduleFullPath(_filename)), new BrowseArguments());
        form.Show();
    }

    private void btCheckoutBranch_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || _submoduleOperationInProgress || !btCheckoutBranch.IsEnabled)
        {
            return;
        }

        ObjectId[] ids = [ObjectId.Parse(tbLocal.Text!), ObjectId.Parse(tbRemote.Text!)];
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IGitUICommands submoduleCommands = commands.WithWorkingDirectory(module.GetSubmoduleFullPath(_filename));
        _submoduleOperationInProgress = true;
        try
        {
            if (submoduleCommands.StartCheckoutBranch(this, ids) && IsVisible && ReferenceEquals(Module, module))
            {
                StageSubmodule();
            }
        }
        finally
        {
            _submoduleOperationInProgress = false;
        }
    }
}
