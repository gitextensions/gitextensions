using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class GeneralSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this GeneralSettingsPage page) => new(page);

    internal readonly struct Accessor(GeneralSettingsPage page)
    {
        public CheckBox ShowGitStatusInToolbar => page.FindControl<CheckBox>("chkShowGitStatusInToolbar")!;

        public CheckBox ShowGitStatusForArtificialCommits => page.FindControl<CheckBox>("chkShowGitStatusForArtificialCommits")!;

        public CheckBox ShowSubmoduleStatusInBrowse => page.FindControl<CheckBox>("chkShowSubmoduleStatusInBrowse")!;

        public CheckBox LimitCommits => page.FindControl<CheckBox>("lblCommitsLimit")!;

        public NumericUpDown MaxCommits => page.FindControl<NumericUpDown>("_NO_TRANSLATE_MaxCommits")!;

        public CheckBox UpdateModules => page.FindControl<CheckBox>("chkUpdateModules")!;

        public ComboBox DefaultPullAction => page.FindControl<ComboBox>("cboDefaultPullAction")!;

        public ComboBox DefaultCloneDestination => page.FindControl<ComboBox>("cbDefaultCloneDestination")!;
    }
}
