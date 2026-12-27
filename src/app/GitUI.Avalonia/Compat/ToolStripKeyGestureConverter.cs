using System.Globalization;
using Avalonia.Controls.Converters;
using Avalonia.Data.Converters;
using Avalonia.Input;
using GitExtensions.Platform;
using ResourceManager.Hotkey;

namespace GitUI.Compat;

/// <summary>
///  Preserves the Windows ToolStrip names for OEM plus and minus without changing the gesture.
/// </summary>
internal sealed class ToolStripKeyGestureConverter : IValueConverter
{
    private readonly PlatformKeyGestureConverter _platform = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => GetWindowsShortcut(value as KeyGesture) ?? _platform.Convert(value, targetType, parameter, culture);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => _platform.ConvertBack(value, targetType, parameter, culture);

    // Avalonia abbreviates these keys to punctuation. Meta has no equivalent in the source shortcut formatter.
    internal static string? GetWindowsShortcut(KeyGesture? gesture)
        => AppPlatform.IsWindows && gesture is { Key: Key.OemPlus or Key.OemMinus } && !gesture.KeyModifiers.HasFlag(KeyModifiers.Meta)
            ? KeysMapper.ToKeys(gesture.Key, gesture.KeyModifiers).ToShortcutKeyDisplayString()
            : null;
}
