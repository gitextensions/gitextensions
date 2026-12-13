using Tmds.DBus.Protocol;

namespace GitExtensions.Platform.Desktop;

internal readonly record struct LinuxWindowAppearance(string? ButtonLayout, DesktopColorScheme ColorScheme)
{
    private const string FreedesktopAppearance = "org.freedesktop.appearance";
    private const string GnomeAppearance = "org.gnome.desktop.wm.preferences";

    internal static async Task<LinuxWindowAppearance?> ReadAsync()
    {
        try
        {
            Dictionary<string, Dictionary<string, VariantValue>> settings = await XdgDesktopPortal.ReadSettingsAsync(
                [FreedesktopAppearance, GnomeAppearance]).ConfigureAwait(false);
            return Parse(settings);
        }
        catch (Exception error) when (error is DBusExceptionBase or TimeoutException or IOException or InvalidOperationException)
        {
            // A compositor can supply client decorations even when no settings portal is installed.
            return null;
        }
    }

    internal static LinuxWindowAppearance Parse(Dictionary<string, Dictionary<string, VariantValue>> settings)
        => new(GetButtonLayout(settings), GetColorScheme(settings));

    private static string? GetButtonLayout(Dictionary<string, Dictionary<string, VariantValue>> settings)
    {
        if (settings.TryGetValue(FreedesktopAppearance, out Dictionary<string, VariantValue>? appearance)
            && appearance.TryGetValue("button-placement", out VariantValue placement)
            && placement.Type == VariantValueType.Struct
            && placement.Count == 2
            && placement.GetItem(0).Type == VariantValueType.Array
            && placement.GetItem(1).Type == VariantValueType.Array)
        {
            return string.Join(',', placement.GetItem(0).GetArray<string>()) + ":" + string.Join(',', placement.GetItem(1).GetArray<string>());
        }

        return settings.TryGetValue(GnomeAppearance, out Dictionary<string, VariantValue>? gnome)
               && gnome.TryGetValue("button-layout", out VariantValue layout)
               && layout.Type == VariantValueType.String
            ? layout.GetString()
            : null;
    }

    private static DesktopColorScheme GetColorScheme(Dictionary<string, Dictionary<string, VariantValue>> settings)
    {
        if (settings.TryGetValue(FreedesktopAppearance, out Dictionary<string, VariantValue>? appearance)
            && appearance.TryGetValue("color-scheme", out VariantValue color)
            && color.Type == VariantValueType.UInt32)
        {
            return color.GetUInt32() switch
            {
                1 => DesktopColorScheme.Dark,
                2 => DesktopColorScheme.Light,
                _ => DesktopColorScheme.Default,
            };
        }

        return DesktopColorScheme.Default;
    }
}

internal enum DesktopColorScheme
{
    Default,
    Dark,
    Light,
}
