using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

/// <summary>
///  Installs the desktop appearance for Linux windows with framework-drawn decorations.
/// </summary>
public static class LinuxWindowChrome
{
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
        if (await LinuxWindowAppearance.ReadAsync() is not { } appearance)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            application.Resources["LinuxCaptionButtonLayout"] = appearance.ButtonLayout ?? LinuxCaptionPanel.DefaultButtonLayout;
            application.Resources["LinuxCaptionThemeVariant"] = GetThemeVariant(appearance.ColorScheme);
        });
    }

    internal static ThemeVariant GetThemeVariant(DesktopColorScheme scheme)
        => scheme switch
        {
            DesktopColorScheme.Dark => ThemeVariant.Dark,
            DesktopColorScheme.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
}
