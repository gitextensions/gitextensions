using Avalonia.Controls;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.BrowseDialog;

public sealed partial class FormBisect : GitModuleForm
{
    // TODO: Improve me
    private readonly TranslationString _bisectStart =
        new("Mark selected revisions as start bisect range?");

    private readonly IRevisionGridInfo _revisionGridInfo = null!;

    // The native process and range prompt can dispatch other commands while one is active.
    private bool _bisectCommandInProgress;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormBisect()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormBisect(RevisionGridControl revisionGrid)
        : base(revisionGrid.UICommands, enablePositionRestore: true)
    {
        _revisionGridInfo = revisionGrid;
        InitializeComponent();
        Start.Click += Start_Click;
        Good.Click += Good_Click;
        Bad.Click += Bad_Click;
        Stop.Click += Stop_Click;
        btnSkip.Click += btnSkip_Click;
        InitializeComplete();
        UpdateButtonsState();
    }

    private void UpdateButtonsState()
    {
        bool inTheMiddleOfBisect = Module.InTheMiddleOfBisect();
        Start.IsEnabled = !inTheMiddleOfBisect;
        Good.IsEnabled = inTheMiddleOfBisect;
        Bad.IsEnabled = inTheMiddleOfBisect;
        Stop.IsEnabled = inTheMiddleOfBisect;
        btnSkip.IsEnabled = inTheMiddleOfBisect;
    }

    private void Start_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || _bisectCommandInProgress)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IReadOnlyList<GitRevision> revisions = _revisionGridInfo.GetSelectedRevisions().ToArray();
        _bisectCommandInProgress = true;
        try
        {
            bool success = FormProcess.ShowDialog(this, commands, arguments: Commands.StartBisect(), module.WorkingDir, input: null, useDialogSettings: true);
            if (!OwnsBisect())
            {
                return;
            }

            UpdateButtonsState();

            // A rejected Git command leaves the native dialog available for recovery.
            if (!success)
            {
                return;
            }

            if (revisions.Count > 1
                && MessageBoxes.Show(this, _bisectStart.Text, Text ?? string.Empty, WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes
                && OwnsBisect()
                && BisectRange(revisions[0].ObjectId, revisions[^1].ObjectId)
                && OwnsBisect())
            {
                Close();
            }
        }
        finally
        {
            _bisectCommandInProgress = false;
        }

        bool OwnsBisect() => IsVisible && ReferenceEquals(Module, module);

        bool BisectRange(ObjectId startObjectId, ObjectId endObjectId)
        {
            ArgumentString command = Commands.ContinueBisect(GitBisectOption.Good, startObjectId);
            bool markedGood = FormProcess.ShowDialog(this, commands, arguments: command, module.WorkingDir, input: null, useDialogSettings: true);
            if (!markedGood || !OwnsBisect())
            {
                return false;
            }

            command = Commands.ContinueBisect(GitBisectOption.Bad, endObjectId);
            return FormProcess.ShowDialog(this, commands, arguments: command, module.WorkingDir, input: null, useDialogSettings: true);
        }
    }

    private void Good_Click(object? sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Good);
    }

    private void Bad_Click(object? sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Bad);
    }

    private void Stop_Click(object? sender, EventArgs e)
    {
        RunBisectCommand(Commands.StopBisect());
    }

    private void btnSkip_Click(object? sender, EventArgs e)
    {
        ContinueBisect(GitBisectOption.Skip);
    }

    private void ContinueBisect(GitBisectOption bisectOption)
    {
        RunBisectCommand(Commands.ContinueBisect(bisectOption));
    }

    private void RunBisectCommand(ArgumentString arguments)
    {
        if (!IsVisible || _bisectCommandInProgress)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        _bisectCommandInProgress = true;
        try
        {
            bool success = FormProcess.ShowDialog(this, commands, arguments, module.WorkingDir, input: null, useDialogSettings: false);
            if (!IsVisible || !ReferenceEquals(Module, module))
            {
                return;
            }

            if (success)
            {
                Close();
            }
            else
            {
                UpdateButtonsState();
            }
        }
        finally
        {
            _bisectCommandInProgress = false;
        }
    }
}
