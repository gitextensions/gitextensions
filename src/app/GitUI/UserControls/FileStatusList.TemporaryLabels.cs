using GitCommands;
using GitUI.CommandsDialogs;
using GitUI.UserControls;

namespace GitUI;

partial class FileStatusList
{
    private readonly TemporaryFileLabels _temporaryLabels = new();
    private bool _temporaryLabelsEnabled = AppSettings.TemporaryLabelsEnabled;
    private ToolStripMenuItem[]? _temporaryLabelMenuItems;

    /// <summary>
    ///  Gets whether temporary labels are enabled for this list.
    ///  The state is per list, seeded from
    ///  <see cref="AppSettings.TemporaryLabelsEnabled"/> (off by default) when
    ///  the list is created; toggling it updates that setting as the default
    ///  for new lists, but does not change lists that already exist.
    ///  The label assignments themselves live only as long as this list
    ///  (for example a <c>FormDiff</c> window).
    ///  Disabling the labels hides them; the assignments are kept, so
    ///  re-enabling the labels shows them again.
    /// </summary>
    public bool TemporaryLabelsEnabled => _temporaryLabelsEnabled;

    private ToolStripMenuItem[] TemporaryLabelMenuItems => _temporaryLabelMenuItems ??=
    [
        tsmiTemporaryLabel1,
        tsmiTemporaryLabel2,
        tsmiTemporaryLabel3,
        tsmiTemporaryLabel4,
        tsmiTemporaryLabel5,
        tsmiTemporaryLabel6,
        tsmiTemporaryLabel7,
        tsmiTemporaryLabel8,
        tsmiTemporaryLabel9,
    ];

    private void TemporaryLabelsEnable_Click(object sender, EventArgs e)
    {
        SetTemporaryLabelsEnabled(tsmiEnableTemporaryLabels.Checked);
    }

    private void TemporaryLabelMenuItem_Click(object sender, EventArgs e)
    {
        if (sender is ToolStripMenuItem item && item.Tag is int label)
        {
            SetTemporaryLabelForSelectedItems(label);
        }
    }

    private void ClearTemporaryLabel_Click(object sender, EventArgs e)
    {
        SetTemporaryLabelForSelectedItems(TemporaryFileLabels.NoLabel);
    }

    private void ClearAllTemporaryLabels_Click(object sender, EventArgs e)
    {
        if (_temporaryLabels.Count == 0)
        {
            return;
        }

        _temporaryLabels.ClearAll();
        RefreshTemporaryLabels();
    }

    private void SetTemporaryLabelsEnabled(bool enabled)
    {
        if (TemporaryLabelsEnabled == enabled)
        {
            return;
        }

        _temporaryLabelsEnabled = enabled;
        AppSettings.TemporaryLabelsEnabled.Value = enabled;
        RefreshTemporaryLabels();
    }

    private void SetTemporaryLabelForSelectedItems(int label)
    {
        bool changed = false;

        foreach (FileStatusItem item in SelectedItems)
        {
            changed |= label == TemporaryFileLabels.NoLabel
                ? _temporaryLabels.Clear(item.Item.Name)
                : _temporaryLabels.Toggle(item.Item.Name, label);
        }

        if (changed)
        {
            RefreshTemporaryLabels();
        }
    }

    private static int GetTemporaryLabel(RevisionDiffControl.Command command) => command switch
    {
        RevisionDiffControl.Command.ClearTemporaryLabel => TemporaryFileLabels.NoLabel,
        >= RevisionDiffControl.Command.ToggleTemporaryLabel1 and <= RevisionDiffControl.Command.ToggleTemporaryLabel9 => (int)command - (int)RevisionDiffControl.Command.ToggleTemporaryLabel1 + 1,
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
    };

    private void RefreshTemporaryLabels()
    {
        // Rebuild the list so the label markers are applied to the nodes;
        // the selection is preserved by UpdateFileStatusListView.
        UpdateFileStatusListView(GitItemStatusesWithDescription, updateCausedByFilter: true);
    }
}
