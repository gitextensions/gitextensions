using GitExtensions.Extensibility.Settings;

namespace GitExtensions.Extensibility.Plugins;

/// <summary>
///  Implement this optional interface on an <see cref="IGitPlugin"/> to identify settings
///  that must come from the user, never from a checkout.
/// </summary>
public interface IUserProvidedPluginSettings
{
    /// <summary>
    ///  Settings that can only be configured locally or globally.
    /// </summary>
    IEnumerable<StringSetting> UserProvidedSettings { get; }
}
