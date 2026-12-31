using GitCommands;
using GitUI.CommandsDialogs;

namespace GitUI.Infrastructure.Telemetry;

internal sealed class FormBrowseDiagnosticsReporter
{
    private readonly FormBrowse _owner;

    public FormBrowseDiagnosticsReporter(FormBrowse owner)
    {
        _owner = owner;
    }

    public void Report()
    {
        Dictionary<string, string> properties = new()
            {
                // layout
                // Avalonia collapses the first panel by hiding its child.
                { "ShowLeftPanel".FormatKey(), (!_owner.leftPanel.IsVisible).ToString() },
                { nameof(AppSettings.ShowSplitViewLayout).FormatKey(), AppSettings.ShowSplitViewLayout.ToString() },
                { nameof(AppSettings.CommitInfoPosition).FormatKey(), AppSettings.CommitInfoPosition.ToString() },

                // revision grid
                { nameof(AppSettings.ShowAuthorAvatarColumn).FormatKey(), AppSettings.ShowAuthorAvatarColumn.ToString() },
                { nameof(AppSettings.ShowAuthorNameColumn).FormatKey(), AppSettings.ShowAuthorNameColumn.ToString() },
                { nameof(AppSettings.ShowBuildStatusIconColumn).FormatKey(), AppSettings.ShowBuildStatusIconColumn.ToString() },
                { nameof(AppSettings.ShowBuildStatusTextColumn).FormatKey(), AppSettings.ShowBuildStatusTextColumn.ToString() },

                // commit info panel
                { nameof(AppSettings.ShowAuthorAvatarInCommitInfo).FormatKey(), AppSettings.ShowAuthorAvatarInCommitInfo.ToString() },
                { nameof(AppSettings.ShowGpgInformation).FormatKey(), AppSettings.ShowGpgInformation.ToString() },

                // other
                { nameof(AppSettings.ShowAheadBehindData).FormatKey(), AppSettings.ShowAheadBehindData.ToString() },
                { nameof(AppSettings.CurrentTranslation).FormatKey(), AppSettings.CurrentTranslation ?? "" },
                { nameof(AppSettings.ShowGitStatusInBrowseToolbar).FormatKey(), AppSettings.ShowGitStatusInBrowseToolbar.ToString() },
                { nameof(AppSettings.ShowGitStatusForArtificialCommits).FormatKey(), AppSettings.ShowGitStatusForArtificialCommits.ToString() },
                { nameof(AppSettings.RevisionGraphShowArtificialCommits).FormatKey(), AppSettings.RevisionGraphShowArtificialCommits.ToString() },
            };

        DiagnosticsClient.TrackEvent($"{_owner.GetType().Name}Start", properties);
    }
}
