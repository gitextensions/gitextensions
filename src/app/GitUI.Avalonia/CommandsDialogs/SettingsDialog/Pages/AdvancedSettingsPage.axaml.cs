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
        AppSettings.AlwaysShowCheckoutBranchDlg = chkAlwaysShowCheckoutDlg.IsChecked == true;
        AppSettings.UseDefaultCheckoutBranchAction = chkUseLocalChangesAction.IsChecked == true;
        AppSettings.DontShowHelpImages = chkDontSHowHelpImages.IsChecked == true;
        AppSettings.AlwaysShowAdvOpt = chkAlwaysShowAdvOpt.IsChecked == true;
        AppSettings.CheckForUpdates = chkCheckForUpdates.IsChecked == true;
        AppSettings.CheckForReleaseCandidates = chkCheckForRCVersions.IsChecked == true;
        AppSettings.UseConsoleEmulatorForCommands.Value = chkConsoleEmulator.IsChecked == true;
        AppSettings.AutoNormaliseBranchName.Value = chkAutoNormaliseBranchName.IsChecked == true;
        string symbol = cboAutoNormaliseSymbol.SelectedItem as string ?? "_";
        AppSettings.AutoNormaliseSymbol = symbol == "(none)" ? string.Empty : symbol;
        AppSettings.CommitAndPushForcedWhenAmend = chkCommitAndPushForcedWhenAmend.IsChecked == true;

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
