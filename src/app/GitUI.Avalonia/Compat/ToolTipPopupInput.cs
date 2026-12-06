using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace GitUI.Compat;

/// <summary>
///  Preserves pointer input to controls underneath a tooltip.
/// </summary>
internal static class ToolTipPopupInput
{
    // A ToolTip can reject hits in its own tree while its native window still intercepts them.
    // Popup forwards this property to the native or overlay host.
    // An open ToolStrip overflow still needs its hint-covered click to dismiss the menus.
    public static IMultiValueConverter IsHitTestVisible { get; } =
        new FuncMultiValueConverter<Control, bool>(controls =>
            controls.FirstOrDefault() is not ToolTip
            || (controls.Skip(1).FirstOrDefault() is { } target && NativeToolStrip.GetOpenOverflowOwner(target) is not null));
}
