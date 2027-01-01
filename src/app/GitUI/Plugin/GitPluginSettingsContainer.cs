using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;

namespace GitUI;

public class GitPluginSettingsContainer : SettingsSource, IGitPluginSettingsContainer
{
    private readonly string _pluginOldCompatibilityPrefix;
    private readonly string _pluginPrefix;
    private readonly HashSet<string> _userProvidedSettings = new(StringComparer.OrdinalIgnoreCase);
    private SettingsSource? _settingsSource;

    /// <summary>
    ///  Applies the plugin's distribution policy before resolving either storage prefix.
    /// </summary>
    internal GitPluginSettingsContainer(IGitPlugin plugin)
        : this(plugin.Id, plugin.Description ?? throw new ArgumentException(nameof(plugin)))
    {
        if (plugin is IUserProvidedPluginSettings policy)
        {
            _userProvidedSettings.UnionWith(policy.UserProvidedSettings.Select(setting => setting.Name));
        }
    }

    public GitPluginSettingsContainer(Guid pluginId, string pluginName)
    {
        _pluginPrefix = pluginId == Guid.Empty ? pluginName : $"{pluginId}.";
        _pluginOldCompatibilityPrefix = pluginName;
    }

    /// <summary>
    ///  Indicates whether the repository can supply this value.
    /// </summary>
    internal bool CanUseDistributedSetting(string name) => !_userProvidedSettings.Contains(name);

    public SettingsSource GetSettingsSource() => this;

    public void SetSettingsSource(SettingsSource? settingsSource)
    {
        _settingsSource = settingsSource;
    }

    private SettingsSource ExternalSettings => _settingsSource ?? AppSettings.SettingsContainer;

    public override SettingLevel SettingLevel
    {
        get => ExternalSettings.SettingLevel;
        init => throw new InvalidOperationException(nameof(SettingLevel));
    }

    public override string? GetValue(string name)
    {
        SettingsSource source = ExternalSettings;
        string key = $"{_pluginPrefix}{name}";
        string legacyKey = $"{_pluginOldCompatibilityPrefix}{name}";
        if (!CanUseDistributedSetting(name) && source is DistributedSettings { SettingLevel: SettingLevel.Effective } effective)
        {
            if (effective.LowerPriority?.LowerPriority is not { SettingLevel: SettingLevel.Global } global)
            {
                throw new InvalidOperationException("Effective plugin settings require a global settings layer.");
            }

            GitExtSettingsCache local = effective.SettingsCache;
            return GetUserValue(key) ?? GetUserValue(legacyKey);

            string? GetUserValue(string setting)
                => local.TryGetValue(setting, out string? value) ? value : global.GetValue(setting);
        }

        return source.GetValue(key) ?? source.GetValue(legacyKey);
    }

    public override void SetValue(string name, string? value)
    {
        string key = $"{_pluginPrefix}{name}";
        if (!CanUseDistributedSetting(name) && ExternalSettings is DistributedSettings { SettingLevel: SettingLevel.Effective } effective)
        {
            if (value != GetValue(name))
            {
                GitExtSettingsCache local = effective.SettingsCache;
                local.SetValue(key, value);
            }

            return;
        }

        ExternalSettings.SetValue(key, value);
    }
}
