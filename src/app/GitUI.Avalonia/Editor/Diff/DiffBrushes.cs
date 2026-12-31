using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Theming;
using MediaColor = Avalonia.Media.Color;

namespace GitUI.Editor.Diff;

internal static class DiffBrushes
{
    // Both ICSharpCode margins use the same LineNumbers and LineNumberSelected theme roles.
    public static (IBrush Background, IBrush Number, IBrush Selected) GetLineNumbers(Control owner)
    {
        IBrush background = owner.IsEffectivelyEnabled
            ? Get(owner, "GitExtensionsDiffLineNumberBackgroundBrush", AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, AppColor.LineNumberBackground)))
            : Get(owner, "GitExtensionsNativeDisabledGutterBackgroundBrush", AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveNativeSystemColor(
                    ThemeModule.Settings.Theme.SystemColorMode == GitExtensions.Shims.WinForms.SystemColorMode.Dark,
                    System.Drawing.KnownColor.InactiveBorder)));
        return (background,
            Get(owner, "GitExtensionsDiffLineNumberBrush", GetSystemColor(System.Drawing.KnownColor.GrayText)),
            Get(owner, "GitExtensionsDiffLineNumberSelectedBrush", GetSystemColor(System.Drawing.KnownColor.WindowText)));

        static MediaColor GetSystemColor(System.Drawing.KnownColor name)
            => AvaloniaThemeResources.ToMediaColor(AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, name));
    }

    public static IBrush Get(Control owner, string key, MediaColor fallback)
        => Application.Current?.TryGetResource(key, owner.ActualThemeVariant, out object? resource) == true
            && resource is IBrush brush
                ? brush
                : new SolidColorBrush(fallback).ToImmutable();
}
