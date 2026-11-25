using Avalonia.Controls;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using GitUI.SettingControlBindings;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class DetailedSettingsPage : DistributedSettingsPage
{
    // Avalonia constraint: use the native setting control bindings for the same settings.
    private readonly List<PluginSettingBinding> _controlBindings;

    public DetailedSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public DetailedSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        btnAiDiffPromptDefault.Click += btnAiDiffPromptDefault_Click;
        InitializeComplete();

        _controlBindings = [SettingControlBindingsProvider.CreateControlBinding(DetailedSettings.GetRemoteBranchesDirectlyFromRemote, chkRemotesFromServer),
                            SettingControlBindingsProvider.CreateControlBinding(DetailedSettings.AddMergeLogMessages, addLogMessages),
                            SettingControlBindingsProvider.CreateControlBinding(DetailedSettings.MergeLogMessagesCount, nbMessages),
                            SettingControlBindingsProvider.CreateControlBinding(DetailedSettings.AiDiffPromptPrefix, txtAiDiffPromptPrefix),
                            SettingControlBindingsProvider.CreateControlBinding(DetailedSettings.AiDiffPromptSuffix, txtAiDiffPromptSuffix)];
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(DetailedSettingsPage));

    private void btnAiDiffPromptDefault_Click(object sender, EventArgs e)
    {
        txtAiDiffPromptPrefix.Text = DetailedSettings.AiDiffPromptPrefix.DefaultValue;
        txtAiDiffPromptSuffix.Text = DetailedSettings.AiDiffPromptSuffix.DefaultValue;
    }

    protected override void SettingsToPage()
    {
        SettingsSource currentSettings = GetCurrentSettings();
        gbRevisionGraph.IsEnabled = currentSettings.SettingLevel == SettingLevel.Global;

        chkMergeGraphLanesHavingCommonParent.IsChecked = AppSettings.MergeGraphLanesHavingCommonParent;
        chkRenderGraphWithDiagonals.IsChecked = AppSettings.RenderGraphWithDiagonals;
        chkStraightenGraphDiagonals.IsChecked = AppSettings.StraightenGraphDiagonals;

        foreach (PluginSettingBinding controlBinding in _controlBindings)
        {
            controlBinding.LoadSetting(currentSettings);
        }

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        SettingsSource currentSettings = GetCurrentSettings();
        AppSettings.MergeGraphLanesHavingCommonParent.Value = chkMergeGraphLanesHavingCommonParent.IsChecked == true;
        AppSettings.RenderGraphWithDiagonals.Value = chkRenderGraphWithDiagonals.IsChecked == true;
        AppSettings.StraightenGraphDiagonals.Value = chkStraightenGraphDiagonals.IsChecked == true;

        foreach (PluginSettingBinding controlBinding in _controlBindings)
        {
            controlBinding.SaveSetting(currentSettings);
        }

        base.PageToSettings();
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(DetailedSettingsPage page)
    {
        public CheckBox MergeGraphLanesHavingCommonParent => page.chkMergeGraphLanesHavingCommonParent;

        public CheckBox RenderGraphWithDiagonals => page.chkRenderGraphWithDiagonals;

        public CheckBox StraightenGraphDiagonals => page.chkStraightenGraphDiagonals;

        public CheckBox RemotesFromServer => page.chkRemotesFromServer;

        public CheckBox AddLogMessages => page.addLogMessages;

        public TextBox NumberOfMessages => page.nbMessages;

        public void SaveSettings() => page.PageToSettings();
    }
}
