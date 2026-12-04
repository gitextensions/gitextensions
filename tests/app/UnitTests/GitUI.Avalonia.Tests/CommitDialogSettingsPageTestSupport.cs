using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class CommitDialogSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this CommitDialogSettingsPage page) => new(page);

    internal readonly struct Accessor(CommitDialogSettingsPage page)
    {
        public CheckBox ShowErrorsWhenStagingFiles => page.FindControl<CheckBox>("chkShowErrorsWhenStagingFiles")!;

        public CheckBox EnsureSecondLineEmpty => page.FindControl<CheckBox>("chkEnsureCommitMessageSecondLineEmpty")!;

        public CheckBox WriteMessageInCommitWindow => page.FindControl<CheckBox>("chkWriteCommitMessageInCommitWindow")!;

        public NumericUpDown PreviousMessages => page.FindControl<NumericUpDown>("_NO_TRANSLATE_CommitDialogNumberOfPreviousMessages")!;

        public CheckBox ShowCommitAndPush => page.FindControl<CheckBox>("chkShowCommitAndPush")!;

        public CheckBox ShowResetWorkTreeChanges => page.FindControl<CheckBox>("chkShowResetWorkTreeChanges")!;

        public CheckBox ShowResetAllChanges => page.FindControl<CheckBox>("chkShowResetAllChanges")!;

        public CheckBox Autocomplete => page.FindControl<CheckBox>("chkAutocomplete")!;

        public CheckBox RememberAmendState => page.FindControl<CheckBox>("cbRememberAmendCommitState")!;
    }
}
