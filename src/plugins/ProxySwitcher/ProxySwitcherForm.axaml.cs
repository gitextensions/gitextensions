using System.Text;
using System.Text.RegularExpressions;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtUtils;
using ResourceManager;

namespace GitExtensions.Plugins.ProxySwitcher;

public partial class ProxySwitcherForm : GitExtensionsFormBase
{
    private readonly ProxySwitcherPlugin _plugin;
    private readonly SettingsSource _settings;
    private readonly IGitModule _gitCommands;

    #region Translation
    private readonly TranslationString _pluginDescription = new("Proxy Switcher");
    private readonly TranslationString _pleaseSetProxy = new("There is no proxy configured. Please set the proxy host in the plugin settings.");
    #endregion

    [GeneratedRegex(@":(.*)@", RegexOptions.ExplicitCapture)]
    private static partial Regex PasswordRegex { get; }

    /// <summary>
    /// Default constructor added to register all strings to be translated
    /// Use the other constructor:
    /// ProxySwitcherForm(ProxySwitcherPlugin plugin, SettingsSource settings, GitUIEventArgs gitUiCommands)
    /// </summary>
    public ProxySwitcherForm()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();

        _plugin = null!;
        _settings = null!;
        _gitCommands = null!;
    }

    public ProxySwitcherForm(ProxySwitcherPlugin plugin, SettingsSource settings, GitUIEventArgs gitUiCommands)
    {
        _plugin = plugin;
        _settings = settings;
        _gitCommands = gitUiCommands.GitModule;

        InitializeComponent();
        WireControls();
        InitializeComplete();

        Text = _pluginDescription.Text;
    }

    private void WireControls()
    {
        SetProxy_Button.Click += SetProxy_Button_Click;
        UnsetProxy_Button.Click += UnsetProxy_Button_Click;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        ProxySwitcherForm_Load(this, e);
    }

    private void ProxySwitcherForm_Load(object sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(_plugin.HttpProxy.ValueOrDefault(_settings)))
        {
            MessageBoxes.ShowError(this, _pleaseSetProxy.Text, Text);
            Close();
        }
        else
        {
            RefreshProxy();
        }
    }

    private void RefreshProxy()
    {
        LocalHttpProxy_TextBox.Text = HidePassword(_gitCommands.GetEffectiveSetting("http.proxy"));
        GlobalHttpProxy_TextBox.Text = HidePassword(
            new GitConfigSettings(_gitCommands.GitExecutable, GitSettingLevel.Global).GetValue("http.proxy") ?? string.Empty);
        ApplyGlobally_CheckBox.IsChecked = string.Equals(LocalHttpProxy_TextBox.Text, GlobalHttpProxy_TextBox.Text);
    }

    private static string HidePassword(string httpProxy)
    {
        return PasswordRegex.Replace(httpProxy, ":****@");
    }

    private string BuildHttpProxy()
    {
        StringBuilder sb = new();
        string username = _plugin.Username.ValueOrDefault(_settings);
        if (!string.IsNullOrEmpty(username))
        {
            string password = _plugin.Password.ValueOrDefault(_settings);
            sb.Append(username);
            if (!string.IsNullOrEmpty(password))
            {
                sb.Append(':');
                sb.Append(password);
            }

            sb.Append('@');
        }

        sb.Append(_plugin.HttpProxy.ValueOrDefault(_settings));
        string port = _plugin.HttpProxyPort.ValueOrDefault(_settings);
        if (!string.IsNullOrEmpty(port))
        {
            sb.Append(':');
            sb.Append(port);
        }

        // Not quoted: SetGitSetting quotes the value.
        return sb.ToString();
    }

    private void SetProxy_Button_Click(object? sender, EventArgs e)
    {
        _gitCommands.SetGitSetting(SelectedSettingLevel, "http.proxy", BuildHttpProxy());
        _gitCommands.InvalidateGitSettings();
        RefreshProxy();
    }

    private void UnsetProxy_Button_Click(object? sender, EventArgs e)
    {
        // Git exits with code 5 when the setting does not exist at the level it is unset at, which
        // SetGitSetting tolerates - unlike a bare "git config --unset".
        _gitCommands.SetGitSetting(SelectedSettingLevel, "http.proxy", value: null);
        _gitCommands.InvalidateGitSettings();
        RefreshProxy();
    }

    private GitSettingLevel SelectedSettingLevel => ApplyGlobally_CheckBox.IsChecked == true ? GitSettingLevel.Global : GitSettingLevel.Local;
}
