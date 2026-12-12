using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Settings;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class CommitDialogSettingsPage : SettingsPageWithHeader
{
    public CommitDialogSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public CommitDialogSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        InitializeComplete();
    }

    protected override void SettingsToPage()
    {
        chkShowErrorsWhenStagingFiles.IsChecked = AppSettings.ShowErrorsWhenStagingFiles;
        chkEnsureCommitMessageSecondLineEmpty.IsChecked = AppSettings.EnsureCommitMessageSecondLineEmpty;
        chkWriteCommitMessageInCommitWindow.IsChecked = AppSettings.UseFormCommitMessage;
        _NO_TRANSLATE_CommitDialogNumberOfPreviousMessages.Value = AppSettings.CommitDialogNumberOfPreviousMessages;
        chkShowCommitAndPush.IsChecked = AppSettings.ShowCommitAndPush;
        chkShowResetWorkTreeChanges.IsChecked = AppSettings.ShowResetWorkTreeChanges;
        chkShowResetAllChanges.IsChecked = AppSettings.ShowResetAllChanges;
        chkAutocomplete.IsChecked = AppSettings.ProvideAutocompletion;
        cbRememberAmendCommitState.IsChecked = AppSettings.RememberAmendCommitState;

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.ShowErrorsWhenStagingFiles.Value = chkShowErrorsWhenStagingFiles.IsChecked == true;
        AppSettings.EnsureCommitMessageSecondLineEmpty.Value = chkEnsureCommitMessageSecondLineEmpty.IsChecked == true;
        AppSettings.UseFormCommitMessage.Value = chkWriteCommitMessageInCommitWindow.IsChecked == true;
        AppSettings.CommitDialogNumberOfPreviousMessages.Value = (int)(_NO_TRANSLATE_CommitDialogNumberOfPreviousMessages.Value ?? 1);
        AppSettings.ShowCommitAndPush.Value = chkShowCommitAndPush.IsChecked == true;
        AppSettings.ShowResetWorkTreeChanges.Value = chkShowResetWorkTreeChanges.IsChecked == true;
        AppSettings.ShowResetAllChanges.Value = chkShowResetAllChanges.IsChecked == true;
        AppSettings.ProvideAutocompletion.Value = chkAutocomplete.IsChecked == true;
        AppSettings.RememberAmendCommitState.Value = cbRememberAmendCommitState.IsChecked == true;

        base.PageToSettings();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(CommitDialogSettingsPage));
}
