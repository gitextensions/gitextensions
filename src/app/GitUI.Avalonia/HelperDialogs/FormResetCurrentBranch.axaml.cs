using Avalonia.Controls;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.HelperDialogs;

// Avalonia has no native title-bar Help button, so the context-sensitive git-reset action is
// kept in the dialog footer.
public partial class FormResetCurrentBranch : GitModuleForm
{
    private readonly TranslationString _branchInfo = new("Reset branch '{0}' to revision:");
    private readonly TranslationString _resetHardWarning = new("You are about to discard ALL local changes, are you sure?");
    private readonly TranslationString _resetCaption = new("Reset branch");

    private string? _displayedBranch;

    public enum ResetType
    {
        Soft,
        Mixed,
        Keep,
        Merge,
        Hard
    }

    public static FormResetCurrentBranch Create(IGitUICommands commands, GitRevision revision, ResetType resetType = ResetType.Soft)
        => new(commands, revision ?? throw new NotSupportedException(TranslatedStrings.NoRevision), resetType);

    public FormResetCurrentBranch()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private FormResetCurrentBranch(IGitUICommands commands, GitRevision revision, ResetType resetType)
        : base(commands, enablePositionRestore: false)
    {
        Revision = revision;

        InitializeComponent();
        WireControls();
        InitializeComplete();
        SelectResetType(resetType);
    }

    public GitRevision Revision { get; } = null!;

    private void WireControls()
    {
        Ok.Click += Ok_Click;
        Cancel.Click += Cancel_Click;
        _NO_TRANSLATE_Help.Click += FormResetCurrentBranch_HelpButtonClicked;
        AcceptButton = Ok;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (!TryGetUICommands(out _) || Revision is null)
        {
            return;
        }

        FormResetCurrentBranch_Load(this, e);
    }

    private void FormResetCurrentBranch_Load(object sender, EventArgs e)
    {
        UpdateDisplayedBranchIfChanged();
        commitSummaryUserControl1.Revision = Revision;
    }

    private void Ok_Click(object? sender, EventArgs e)
    {
        // Reconfirm if the checkout changed after the dialog displayed its branch.
        if (UpdateDisplayedBranchIfChanged())
        {
            return;
        }

        bool updateSubmodules = AppSettings.UpdateSubmodulesOnCheckout is true
            && Module.HasSubmodules()
            && Revision.ObjectId != Module.GetCurrentCheckout();

        bool success = false;

        if (Soft.IsChecked == true)
        {
            success = FormProcess.ShowDialog(this, UICommands, arguments: Commands.Reset(ResetMode.Soft, Revision.Guid, quiet: false), Module.WorkingDir, input: null, useDialogSettings: true);
        }
        else if (Mixed.IsChecked == true)
        {
            success = FormProcess.ShowDialog(this, UICommands, arguments: Commands.Reset(ResetMode.Mixed, Revision.Guid, quiet: false), Module.WorkingDir, input: null, useDialogSettings: true);
        }
        else if (Hard.IsChecked == true)
        {
            if (MessageBoxes.Show(
                    this,
                    _resetHardWarning.Text,
                    _resetCaption.Text,
                    WinFormsShims.MessageBoxButtons.YesNo,
                    WinFormsShims.MessageBoxIcon.Exclamation) == WinFormsShims.DialogResult.Yes)
            {
                if (UpdateDisplayedBranchIfChanged())
                {
                    return;
                }

                ObjectId currentCheckout = Module.GetCurrentCheckout();
                success = FormProcess.ShowDialog(this, UICommands, arguments: Commands.Reset(ResetMode.Hard, Revision.Guid, quiet: false), Module.WorkingDir, input: null, useDialogSettings: true);
                if (success && currentCheckout != Revision.ObjectId)
                {
                    UICommands.UpdateSubmodules(this);
                }
            }
            else
            {
                return;
            }
        }
        else if (Merge.IsChecked == true)
        {
            success = FormProcess.ShowDialog(this, UICommands, arguments: Commands.Reset(ResetMode.Merge, Revision.Guid, quiet: false), Module.WorkingDir, input: null, useDialogSettings: true);
        }
        else if (Keep.IsChecked == true)
        {
            success = FormProcess.ShowDialog(this, UICommands, arguments: Commands.Reset(ResetMode.Keep, Revision.Guid, quiet: false), Module.WorkingDir, input: null, useDialogSettings: true);
        }

        // Only a completed reset makes it safe to update submodules to the target checkout.
        if (success && updateSubmodules)
        {
            UICommands.StartUpdateSubmodulesDialog(this);
        }

        UICommands.RepoChangedNotifier.Notify();
        DialogResult = success ? WinFormsShims.DialogResult.OK : WinFormsShims.DialogResult.Cancel;
        Close();
    }

    private void Cancel_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
        Close();
    }

    private bool UpdateDisplayedBranchIfChanged()
    {
        string branch = Module.GetSelectedBranch();
        if (_displayedBranch == branch)
        {
            return false;
        }

        _displayedBranch = branch;
        _NO_TRANSLATE_BranchInfo.Text = string.Format(_branchInfo.Text, branch);
        return true;
    }

    private void FormResetCurrentBranch_HelpButtonClicked(object? sender, EventArgs e)
    {
        string? helpSection = default;
        if (Soft.IsChecked == true)
        {
            helpSection = "--soft";
        }
        else if (Mixed.IsChecked == true)
        {
            helpSection = "--mixed";
        }
        else if (Keep.IsChecked == true)
        {
            helpSection = "--keep";
        }
        else if (Merge.IsChecked == true)
        {
            helpSection = "--merge";
        }
        else if (Hard.IsChecked == true)
        {
            helpSection = "--hard";
        }

        OsShellUtil.OpenUrlInDefaultBrowser(@$"https://git-scm.com/docs/git-reset#Documentation/git-reset.txt-{helpSection}");
    }

    // parity-scaffolding: Verifies the mode and arguments through the original reset choices.
    private ArgumentString? BuildResetCommand()
    {
        if (Revision is null)
        {
            return null;
        }

        return GetResetType() switch
        {
            ResetType.Soft => Commands.Reset(ResetMode.Soft, Revision.Guid, quiet: false),
            ResetType.Mixed => Commands.Reset(ResetMode.Mixed, Revision.Guid, quiet: false),
            ResetType.Keep => Commands.Reset(ResetMode.Keep, Revision.Guid, quiet: false),
            ResetType.Merge => Commands.Reset(ResetMode.Merge, Revision.Guid, quiet: false),
            ResetType.Hard => Commands.Reset(ResetMode.Hard, Revision.Guid, quiet: false),
            _ => default(ArgumentString?),
        };
    }

    private ResetType? GetResetType()
    {
        if (Soft.IsChecked == true)
        {
            return ResetType.Soft;
        }

        if (Mixed.IsChecked == true)
        {
            return ResetType.Mixed;
        }

        if (Keep.IsChecked == true)
        {
            return ResetType.Keep;
        }

        if (Merge.IsChecked == true)
        {
            return ResetType.Merge;
        }

        if (Hard.IsChecked == true)
        {
            return ResetType.Hard;
        }

        return null;
    }

    private void SelectResetType(ResetType resetType)
    {
        switch (resetType)
        {
            case ResetType.Soft:
                Soft.IsChecked = true;
                break;
            case ResetType.Mixed:
                Mixed.IsChecked = true;
                break;
            case ResetType.Keep:
                Keep.IsChecked = true;
                break;
            case ResetType.Merge:
                Merge.IsChecked = true;
                break;
            case ResetType.Hard:
                Hard.IsChecked = true;
                break;
        }
    }
}
