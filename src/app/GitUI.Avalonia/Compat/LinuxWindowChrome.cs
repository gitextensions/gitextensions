using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;
using Tmds.DBus.Protocol;

namespace GitUI.Compat;

/// <summary>
///  Installs the desktop appearance for Linux windows with framework-drawn decorations.
/// </summary>
public static class LinuxWindowChrome
{
    private const string FreedesktopAppearance = "org.freedesktop.appearance";
    private const string GnomeAppearance = "org.gnome.desktop.wm.preferences";

    public static void Install(Application application)
    {
        if (!AppPlatform.IsLinux)
        {
            return;
        }

        application.Styles.Add(new StyleInclude(baseUri: null)
        {
            Source = new Uri("avares://GitUI.Avalonia/Styles/LinuxWindowChrome.axaml"),
        });
        _ = ApplyDesktopSettingsAsync(application);
    }

    private static async Task ApplyDesktopSettingsAsync(Application application)
    {
        try
        {
            Dictionary<string, Dictionary<string, VariantValue>> settings = await XdgDesktopPortal.ReadSettingsAsync(
                [FreedesktopAppearance, GnomeAppearance]);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                application.Resources["LinuxCaptionButtonLayout"] = GetButtonLayout(settings);
                application.Resources["LinuxCaptionThemeVariant"] = GetThemeVariant(settings);
            });
        }
        catch (Exception error) when (error is DBusExceptionBase or TimeoutException or IOException or InvalidOperationException)
        {
            // A compositor can supply client decorations even when no settings portal is installed.
        }
    }

    internal static string GetButtonLayout(Dictionary<string, Dictionary<string, VariantValue>> settings)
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
            : LinuxCaptionPanel.DefaultButtonLayout;
    }

    internal static ThemeVariant GetThemeVariant(Dictionary<string, Dictionary<string, VariantValue>> settings)
    {
        if (settings.TryGetValue(FreedesktopAppearance, out Dictionary<string, VariantValue>? appearance)
            && appearance.TryGetValue("color-scheme", out VariantValue color)
            && color.Type == VariantValueType.UInt32)
        {
            return color.GetUInt32() switch
            {
                1 => ThemeVariant.Dark,
                2 => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }

        return ThemeVariant.Default;
    }
}
