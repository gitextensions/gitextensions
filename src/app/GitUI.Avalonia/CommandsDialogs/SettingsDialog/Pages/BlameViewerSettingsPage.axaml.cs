using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class BlameViewerSettingsPage : SettingsPageWithHeader
{
    private readonly TranslationString _blameWarningTooltip = new("Could prevent blame to calculate the accurate line number when blaming previous revisions.");

    public BlameViewerSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public BlameViewerSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        InitializeComplete();
        cbDetectMoveAndCopyInThisFile.ToolTipText = _blameWarningTooltip.Text;
        cbDetectMoveAndCopyInAllFiles.ToolTipText = _blameWarningTooltip.Text;
    }

    protected override void SettingsToPage()
    {
        cbIgnoreWhitespace.IsChecked = AppSettings.IgnoreWhitespaceOnBlame;
        cbDetectMoveAndCopyInThisFile.Checked = AppSettings.DetectCopyInFileOnBlame;
        cbDetectMoveAndCopyInAllFiles.Checked = AppSettings.DetectCopyInAllOnBlame;

        cbDisplayAuthorFirst.IsChecked = AppSettings.BlameDisplayAuthorFirst;
        cbShowAuthor.IsChecked = AppSettings.BlameShowAuthor;
        cbShowAuthorDate.IsChecked = AppSettings.BlameShowAuthorDate;
        cbShowAuthorTime.IsChecked = AppSettings.BlameShowAuthorTime;
        cbShowLineNumbers.IsChecked = AppSettings.BlameShowLineNumbers;
        cbShowOriginalFilePath.IsChecked = AppSettings.BlameShowOriginalFilePath;
        cbShowAuthorAvatar.IsChecked = AppSettings.BlameShowAuthorAvatar;

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.IgnoreWhitespaceOnBlame.Value = cbIgnoreWhitespace.IsChecked == true;
        AppSettings.DetectCopyInAllOnBlame.Value = cbDetectMoveAndCopyInAllFiles.Checked;
        AppSettings.DetectCopyInFileOnBlame.Value = cbDetectMoveAndCopyInThisFile.Checked;

        AppSettings.BlameDisplayAuthorFirst.Value = cbDisplayAuthorFirst.IsChecked == true;
        AppSettings.BlameShowAuthor.Value = cbShowAuthor.IsChecked == true;
        AppSettings.BlameShowAuthorDate.Value = cbShowAuthorDate.IsChecked == true;
        AppSettings.BlameShowAuthorTime.Value = cbShowAuthorTime.IsChecked == true;
        AppSettings.BlameShowLineNumbers.Value = cbShowLineNumbers.IsChecked == true;
        AppSettings.BlameShowOriginalFilePath.Value = cbShowOriginalFilePath.IsChecked == true;
        AppSettings.BlameShowAuthorAvatar.Value = cbShowAuthorAvatar.IsChecked == true;

        base.PageToSettings();
    }

    public static SettingsPageReference GetPageReference()
    {
        return new SettingsPageReferenceByType(typeof(BlameViewerSettingsPage));
    }
}
