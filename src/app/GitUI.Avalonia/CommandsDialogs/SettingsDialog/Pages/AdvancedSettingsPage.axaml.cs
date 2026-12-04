using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Settings;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class AdvancedSettingsPage : SettingsPageWithHeader
{
    public AdvancedSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public AdvancedSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();

        cboAutoNormaliseSymbol.ItemsSource = new[] { "_", "-", "(none)" };
        cboAutoNormaliseSymbol.SelectedIndex = 0;
    }

    protected override void SettingsToPage()
    {
        chkAlwaysShowCheckoutDlg.IsChecked = AppSettings.AlwaysShowCheckoutBranchDlg;
        chkUseLocalChangesAction.IsChecked = AppSettings.UseDefaultCheckoutBranchAction;
        chkDontSHowHelpImages.IsChecked = AppSettings.DontShowHelpImages;
        chkAlwaysShowAdvOpt.IsChecked = AppSettings.AlwaysShowAdvOpt;
        chkCheckForUpdates.IsChecked = AppSettings.CheckForUpdates;
        chkCheckForRCVersions.IsChecked = AppSettings.CheckForReleaseCandidates;
        chkConsoleEmulator.IsChecked = AppSettings.UseConsoleEmulatorForCommands;
        chkAutoNormaliseBranchName.IsChecked = AppSettings.AutoNormaliseBranchName;
        cboAutoNormaliseSymbol.IsEnabled = chkAutoNormaliseBranchName.IsChecked == true;
        cboAutoNormaliseSymbol.SelectedItem = AppSettings.AutoNormaliseSymbol switch
        {
            "-" => "-",
            "" => "(none)",
            _ => "_",
        };
        chkCommitAndPushForcedWhenAmend.IsChecked = AppSettings.CommitAndPushForcedWhenAmend;

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.AlwaysShowCheckoutBranchDlg.Value = chkAlwaysShowCheckoutDlg.IsChecked == true;
        AppSettings.UseDefaultCheckoutBranchAction.Value = chkUseLocalChangesAction.IsChecked == true;
        AppSettings.DontShowHelpImages.Value = chkDontSHowHelpImages.IsChecked == true;
        AppSettings.AlwaysShowAdvOpt.Value = chkAlwaysShowAdvOpt.IsChecked == true;
        AppSettings.CheckForUpdates.Value = chkCheckForUpdates.IsChecked == true;
        AppSettings.CheckForReleaseCandidates.Value = chkCheckForRCVersions.IsChecked == true;
        AppSettings.UseConsoleEmulatorForCommands.Value = chkConsoleEmulator.IsChecked == true;
        AppSettings.AutoNormaliseBranchName.Value = chkAutoNormaliseBranchName.IsChecked == true;
        string symbol = cboAutoNormaliseSymbol.SelectedItem as string ?? "_";
        AppSettings.AutoNormaliseSymbol = symbol == "(none)" ? string.Empty : symbol;
        AppSettings.CommitAndPushForcedWhenAmend.Value = chkCommitAndPushForcedWhenAmend.IsChecked == true;

        base.PageToSettings();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(AdvancedSettingsPage));

    private void WireEvents()
    {
        chkAutoNormaliseBranchName.CheckedChanged += chkAutoNormaliseBranchName_CheckedChanged;
    }

    private void chkAutoNormaliseBranchName_CheckedChanged(object? sender, EventArgs e)
        => cboAutoNormaliseSymbol.IsEnabled = chkAutoNormaliseBranchName.IsChecked == true;
}
