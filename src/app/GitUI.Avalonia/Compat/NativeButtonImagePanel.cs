using Avalonia;
using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Keeps a standard button's left image inside the native content field at each scale.
/// </summary>
internal sealed class NativeButtonImagePanel : Grid
{
    public NativeButtonImagePanel()
    {
        Margin = GetImageMargin(1);
        WinFormsTextMeasurer.ObserveRenderScaling(this, () => Margin = GetImageMargin(WinFormsTextMeasurer.GetRenderScaling(this)));
    }

    private static Thickness GetImageMargin(double scale)
    {
        // ButtonBaseAdapter reserves two pixels each for the border and TextImageInset.
        // ControlDpiExtensions adds scaled padding only at nonstandard DPI. The template already draws a one-DIP border.
        int padding = scale == 1 ? 0 : (int)(4 * scale);
        return new Thickness(((4 + padding) / scale) - 1, 0);
    }
}
