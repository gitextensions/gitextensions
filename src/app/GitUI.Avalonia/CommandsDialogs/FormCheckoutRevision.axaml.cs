using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public partial class FormCheckoutRevision : GitExtensionsDialog
{
    private readonly TranslationString _noRevisionSelectedMsgBox = new("Select 1 revision to checkout.");
    private readonly TranslationString _noRevisionSelectedMsgBoxCaption = new("Checkout");

    public FormCheckoutRevision()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    public FormCheckoutRevision(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireEvents();
        commitPickerSmallControl1.UICommandsSource = this;
        AcceptButton = OkCheckout;
        InitializeComplete();
    }

    public void SetRevision(string? commitHash)
    {
        commitPickerSmallControl1.SetSelectedCommitHash(commitHash);
    }

    private void OkClick(object? sender, EventArgs e)
    {
        try
        {
            IGitUICommands commands = UICommands;
            IGitModule module = commands.Module;

            ObjectId selectedObjectId = commitPickerSmallControl1.SelectedObjectId;

            if (selectedObjectId.IsZero)
            {
                MessageBoxes.Show(this, _noRevisionSelectedMsgBox.Text, _noRevisionSelectedMsgBoxCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            LocalChangesAction localChanges = Force.IsChecked == true ? LocalChangesAction.Reset : 0;
            ObjectId checkedOutObjectId = module.GetCurrentCheckout();

            DebugHelpers.Assert(!checkedOutObjectId.IsZero, "checkedOutObjectId is not zero");

            // Checkout scripts can change the repository or close the dialog.
            bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforeCheckout, this);
            if (!success || !IsCurrent())
            {
                return;
            }

            string command = Commands.Checkout(selectedObjectId.ToString(), localChanges);
            success = FormProcess.ShowDialog(this, commands, arguments: command, module.WorkingDir, input: null, useDialogSettings: true);

            // Preserve the selected revision when the native Git process rejects the checkout. Close all can also arrive during Git.
            if (!success || !IsCurrent())
            {
                return;
            }

            if (selectedObjectId != checkedOutObjectId)
            {
                commands.UpdateSubmodules(this);
            }

            // Submodule processing can dispatch the Close all command.
            if (!IsCurrent())
            {
                return;
            }

            ScriptsRunner.RunEventScripts(ScriptEvent.AfterCheckout, this);

            if (IsCurrent())
            {
                DialogResult = DialogResult.OK;
                Close();
            }

            bool IsCurrent() => HasRepositoryContext(commands, module);
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
        }
    }

    private void WireEvents()
    {
        OkCheckout.Click += OkClick;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        if (TryGetUICommands(out _))
        {
            commitPickerSmallControl1.GetLogicalDescendants()
                .OfType<Avalonia.Controls.TextBox>()
                .Single(control => control.Name == "textBoxCommitHash")
                .Focus();
        }
    }
}
