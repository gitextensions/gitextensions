using GitCommands;
using GitCommands.Utils;
using GitExtUtils.GitUI;
using GitUIPluginInterfaces;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class SortingSettingsPage : SettingsPageWithHeader
{
    private readonly TranslationString _revisionSortWarningTooltip = new("Sorting revisions may delay rendering of the revision graph.");
    private readonly TranslationString _prioBranchNamesTooltip = new("Regex to prioritize branch names in the left panel and commit info.\n" +
        "The branches matching the pattern will be shown before the others.\n" +
        "Separate the priorities with ';'.");
    private readonly TranslationString _prioRemoteNamesTooltip = new("Regex to prioritize remote names in the left panel and commit info.\n" +
        "The remotes matching the pattern will be shown before the others.\n" +
        "Separate the priorities with ';'.");
    private readonly TranslationString _reservedLanesBranchNamesTooltip = new("""
        Regex for branch names that get reserved lanes in the revision graph.
        The first lane is reserved for a branch matching the priority 1 pattern if there is one,
        the next lane for a priority 2 pattern branch and so on.
        Separate the priorities with ';'.
        E.g. "dev[^/]*;main|master;release/.*"
        """);

    public SortingSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        InitializeComplete();

        FillComboBoxWithEnumValues<RevisionSortOrder>(_NO_TRANSLATE_cmbRevisionsSortBy);
        FillComboBoxWithEnumValues<GitRefsSortOrder>(_NO_TRANSLATE_cmbBranchesOrder);
        FillComboBoxWithEnumValues<GitRefsSortBy>(_NO_TRANSLATE_cmbBranchesSortBy);
    }

    private static void FillComboBoxWithEnumValues<T>(ComboBox comboBox) where T : Enum
    {
        comboBox.DisplayMember = nameof(ComboBoxItem<>.Text);
        comboBox.ValueMember = nameof(ComboBoxItem<>.Value);
        comboBox.DataSource = EnumHelper.GetValues<T>()
            .Select(e => new ComboBoxItem<T>(e.GetDescription(), e))
            .ToArray();
    }

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        ToolTip.SetToolTip(RevisionSortOrderHelp, _revisionSortWarningTooltip.Text);
        ToolTip.SetToolTip(PrioBranchNamesHelp, _prioBranchNamesTooltip.Text);
        ToolTip.SetToolTip(PrioRemoteNamesHelp, _prioRemoteNamesTooltip.Text);
        ToolTip.SetToolTip(ReservedLanesBranchNamesHelp, _reservedLanesBranchNamesTooltip.Text);
        RevisionSortOrderHelp.Size = DpiUtil.Scale(RevisionSortOrderHelp.Size);
        PrioBranchNamesHelp.Size = DpiUtil.Scale(PrioBranchNamesHelp.Size);
        PrioRemoteNamesHelp.Size = DpiUtil.Scale(PrioRemoteNamesHelp.Size);
        ReservedLanesBranchNamesHelp.Size = DpiUtil.Scale(ReservedLanesBranchNamesHelp.Size);

        if (!IsSettingsLoaded)
        {
            SettingsToPage();
        }
    }

    protected override void SettingsToPage()
    {
        _NO_TRANSLATE_cmbRevisionsSortBy.SelectedIndex = (int)AppSettings.RevisionSortOrder.Value;
        _NO_TRANSLATE_cmbBranchesOrder.SelectedIndex = (int)AppSettings.RefsSortOrder.Value;
        _NO_TRANSLATE_cmbBranchesSortBy.SelectedIndex = (int)AppSettings.RefsSortBy.Value;
        txtPrioBranchNames.Text = AppSettings.PrioritizedBranchNames;
        txtPrioRemoteNames.Text = AppSettings.PrioritizedRemoteNames;
        txtReservedLanesBranchNames.Text = AppSettings.ReservedLanesBranchNames;

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.RevisionSortOrder.Value = (RevisionSortOrder)_NO_TRANSLATE_cmbRevisionsSortBy.SelectedIndex;
        AppSettings.RevisionSortOrder.Save();
        AppSettings.RefsSortOrder.Value = (GitRefsSortOrder)_NO_TRANSLATE_cmbBranchesOrder.SelectedIndex;
        AppSettings.RefsSortBy.Value = (GitRefsSortBy)_NO_TRANSLATE_cmbBranchesSortBy.SelectedIndex;
        AppSettings.PrioritizedBranchNames.Value = txtPrioBranchNames.Text;
        AppSettings.PrioritizedRemoteNames.Value = txtPrioRemoteNames.Text;
        AppSettings.ReservedLanesBranchNames.Value = txtReservedLanesBranchNames.Text;

        ResourceManager.TranslatedStrings.Reinitialize();
        TranslatedStrings.Reinitialize();

        base.PageToSettings();
    }

    private void RevisionSortOrderHelp_Click(object sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "sorting-sort-author-date"));
    private void PrioBranchNamesHelp_Click(object sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "sorting-sort-prioritized-branches"));
    private void PrioRemoteNamesHelp_Click(object sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "sorting-sort-prioritized-remotes"));
    private void ReservedLanesBranchNamesHelp_Click(object sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser(UserManual.UserManual.UrlFor("settings", "sorting-sort-reserved-lanes-branches"));

    private sealed class ComboBoxItem<T>
    {
        public string Text { get; }
        public T Value { get; }

        public ComboBoxItem(string text, T value)
        {
            Text = text;
            Value = value;
        }
    }
}
