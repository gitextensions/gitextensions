using System.ComponentModel;
using Avalonia.Controls;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;
using GitUI.HelperDialogs;

namespace GitUI.UserControls;

public partial class CommitPickerSmallControl : GitModuleControl
{
    /// <summary>
    /// Occurs whenever the selected commit hash changes.
    /// </summary>
    public event EventHandler? SelectedObjectIdChanged;

    public CommitPickerSmallControl()
    {
        InitializeComponent();
        ((Grid)Content!).Name = "tableLayoutPanel1";
        textBoxCommitHash.LostFocus += textBoxCommitHash_TextLeave;
        buttonPickCommit.Click += buttonPickCommit_Click;
        InitializeComplete();
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ObjectId SelectedObjectId { get; private set; }

    /// <summary>
    /// shows a message box if commitHash is invalid.
    /// </summary>
    public void SetSelectedCommitHash(string? commitHash)
    {
        ObjectId oldCommitHash = SelectedObjectId;
        SelectedObjectId = Module.RevParse(commitHash!);

        if (SelectedObjectId.IsZero && !string.IsNullOrWhiteSpace(commitHash))
        {
            SelectedObjectId = oldCommitHash;
            MessageBoxes.Show("The given commit hash is not valid for this repository and was therefore discarded.", TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else
        {
            SelectedObjectIdChanged?.Invoke(this, EventArgs.Empty);
        }

        bool isArtificialCommitForEmptyRepo = commitHash == "HEAD";
        lbCommits.Text = string.Empty;

        if (SelectedObjectId.IsZero || isArtificialCommitForEmptyRepo)
        {
            textBoxCommitHash.Text = string.Empty;
        }
        else
        {
            ObjectId selectedObjectId = SelectedObjectId;
            textBoxCommitHash.Text = selectedObjectId.ToShortString();
            ThreadHelper.FileAndForget(async () =>
            {
                ObjectId currentCheckout = Module.GetCurrentCheckout();
                if (currentCheckout.IsZero)
                {
                    return;
                }

                string toRef = selectedObjectId.IsArtificial ? "HEAD" : selectedObjectId.ToString();
                string text = Module.GetCommitCountString(currentCheckout, toRef);
                await this.SwitchToMainThreadAsync();
                lbCommits.Text = text;
            });
        }
    }

    private void buttonPickCommit_Click(object sender, EventArgs e)
    {
        using FormChooseCommit chooseForm = new(
            UICommands,
            SelectedObjectId.IsZero ? null : SelectedObjectId.ToString());
        if (chooseForm.ShowDialog(ApplicationForms.FindTopLevel(this) as IWin32Window) == DialogResult.OK
            && chooseForm.SelectedRevision is not null)
        {
            SetSelectedCommitHash(chooseForm.SelectedRevision.Guid);
        }
    }

    private void textBoxCommitHash_TextLeave(object sender, EventArgs e)
    {
        // Avalonia clears keyboard focus after hiding a closing top level. WinForms does not
        // run Leave validation during teardown, so do not resolve a revision from that route.
        if (TopLevel.GetTopLevel(this)?.IsVisible != true || !TryGetUICommandsDirect(out _))
        {
            return;
        }

        SetSelectedCommitHash(textBoxCommitHash.Text!.Trim());
    }
}
