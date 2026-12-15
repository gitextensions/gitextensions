using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using GitCommands;
using GitCommands.Git;
using Image = Avalonia.Controls.Image;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class GitConfigAdvancedSettingsPage : GitConfigBaseSettingsPage
{
    private const string _gitConfigDocsBaseUrl = "https://git-scm.com/docs/git-config#Documentation/git-config.txt-";

    private const string _unsetText = "";

    private sealed record GitSettingUiMapping(string GitSettingKey, Label DescriptionLabel, string[] Values)
    {
        public ComboBox MappedComboBox { get; } = new();
    }

    private readonly string[] _boolValues = ["false", "true"];

    private readonly List<GitSettingUiMapping> _gitSettings;

    public GitConfigAdvancedSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public GitConfigAdvancedSettingsPage(IServiceProvider serviceProvider)
       : base(serviceProvider)
    {
        InitializeComponent();
        InitializeComplete();

        _gitSettings =
        [
            new("pull.ff", lblPullFF, [.. _boolValues, "only"]),
            new("pull.rebase", lblPullRebase, [.. _boolValues, "merges", "interactive"]),
            new("fetch.prune", lblFetchPrune, _boolValues),
            new("merge.autostash", lblMergeAutoStash, _boolValues),
            new("rebase.autostash", lblRebaseAutostash, _boolValues),
            new("rebase.autosquash", lblRebaseAutosquash, _boolValues),
            new("rebase.updaterefs", lblUpdateRefs, _boolValues),
            new("rerere.enabled", lblReReReEnabled, _boolValues),
            new("rerere.autoupdate", lblReReReAutoUpdate, _boolValues),
            new("status.showuntrackedfiles", lblStatusShowUntrackedFiles, ["no", "normal", "all"]),
            new("core.untrackedcache", lblCoreUntrackedCache, [.. _boolValues, "keep"]),
            new("core.fsmonitor", lblCoreFsMonitor, _boolValues),
        ];

        lblUpdateRefs.IsVisible = GitVersion.Current.SupportUpdateRefs;

        FillColumns();

        Loaded += GitConfigAdvancedSettingsPage_Load;
    }

    private void FillColumns()
    {
        foreach (GitSettingUiMapping gitSetting in _gitSettings)
        {
            string gitSettingId = gitSetting.GitSettingKey.Replace(".", "").ToLowerInvariant();
            bool visible = gitSetting.DescriptionLabel.IsVisible;
            int row = Grid.GetRow(gitSetting.DescriptionLabel);

            ComboBox comboBox = gitSetting.MappedComboBox;
            AutomationProperties.SetName(comboBox, gitSetting.DescriptionLabel.Content?.ToString());
            comboBox.IsEditable = true;
            comboBox.Width = 121;
            comboBox.Margin = new Thickness(3);
            comboBox.Name = "_NO_TRANSLATE_cbx" + gitSettingId;
            comboBox.Items.Add(_unsetText);
            foreach (string value in gitSetting.Values)
            {
                comboBox.Items.Add(value);
            }

            comboBox.IsVisible = visible;
            Grid.SetColumn(comboBox, 1);
            Grid.SetRow(comboBox, row);
            tlpnlMain.Children.Add(comboBox);

            string url = $"{_gitConfigDocsBaseUrl}{gitSettingId}";

            // Avalonia's Image has no Click event. Keep the icon's source click boundary on a button.
            Button helpIcon = new()
            {
                BorderThickness = default,
                Content = new Image { Source = Properties.Images.Information },
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = false,
                Margin = new Thickness(3),
                Name = "pic" + gitSettingId,
                MinWidth = 0,
                MinHeight = 0,
                Width = 16,
                Height = 16,
                Padding = default,
                IsVisible = visible
            };
            helpIcon[!Button.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsTransparentBrush");
            AutomationProperties.SetName(helpIcon, gitSetting.DescriptionLabel.Content?.ToString());
            helpIcon.Click += (_, _) => OsShellUtil.OpenUrlInDefaultBrowser(url);
            Grid.SetColumn(helpIcon, 2);
            Grid.SetRow(helpIcon, row);
            tlpnlMain.Children.Add(helpIcon);
        }
    }

    private void GitConfigAdvancedSettingsPage_Load(object? sender, EventArgs e)
    {
        // Avalonia raises Loaded again when the page is reattached.
        Loaded -= GitConfigAdvancedSettingsPage_Load;
        foreach (GitSettingUiMapping gitSetting in _gitSettings)
        {
            gitSetting.DescriptionLabel.Content += $" [{gitSetting.GitSettingKey}]";
        }
    }

    protected override void SettingsToPage()
    {
        if (CurrentSettings is null)
        {
            return;
        }

        foreach (GitSettingUiMapping gitSetting in _gitSettings)
        {
            string value = CurrentSettings.GetValue(gitSetting.GitSettingKey) ?? _unsetText;
            gitSetting.MappedComboBox.Text = value;
        }

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        if (CurrentSettings is null)
        {
            return;
        }

        foreach (GitSettingUiMapping gitSetting in _gitSettings)
        {
            string value = gitSetting.MappedComboBox.Text ?? _unsetText;
            CurrentSettings.SetValue(gitSetting.GitSettingKey, value == _unsetText ? null : value);
        }

        base.PageToSettings();
    }
}
