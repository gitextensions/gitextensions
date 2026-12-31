using Avalonia;
using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Preserves the native tooltip's fixed horizontal margins and single-pixel outline at the popup's scale.
/// </summary>
internal sealed class NativeToolTipFrame : Border
{
    public NativeToolTipFrame()
    {
        WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateMetrics);
    }

    private void UpdateMetrics()
    {
        // The native outline and left/right content margins use physical pixels. The line height follows the font.
        double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
        BorderThickness = new Thickness(pixel);
        Padding = new Thickness(5 * pixel, 1);
    }
}
