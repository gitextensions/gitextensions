using GitCommands;
using GitUI.CommandsDialogs;
using GitUI.UserControls;

namespace GitUI;

partial class FileStatusList
{
    private readonly TemporaryFileLabels _temporaryLabels = new();
    private ToolStripMenuItem[]? _temporaryLabelMenuItems;

    /// <summary>
    ///  Gets whether temporary labels are enabled. This is the global
    ///  <see cref="AppSettings.TemporaryLabelsEnabled"/> setting (on by
    ///  default, configurable in Settings on the Diff Viewer page), read
    ///  live so changing it applies to lists that already exist too.
    ///  There is no per-list toggle: when the setting is off, the labels
    ///  drop-down is hidden and the label hotkeys do nothing.
    ///  The label assignments themselves live only as long as this list
    ///  (for example a <c>FormDiff</c> window) and are kept while the
    ///  setting is off, so turning it back on shows them again.
    /// </summary>
    public bool TemporaryLabelsEnabled => AppSettings.TemporaryLabelsEnabled;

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
