using Avalonia;
using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Keeps the single DataGridView frame around the header and rows on device edges.
/// </summary>
internal sealed class NativeDataGridViewFrame : Border
{
    public NativeDataGridViewFrame()
    {
        // Auto-sized headings can leave a fractional height. Aligning just the origin
        // would otherwise spread the horizontal outline across adjacent device rows.
        UseLayoutRounding = true;
        Classes.Add("gitextensions-grid-frame");
        Classes.Add("gitextensions-data-grid-view");
        PixelStrokeAlignment.AlignFrame(this);
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
            BorderThickness = new Thickness(pixel);

            // A header shares one vertical rule with the preceding column.
            Resources["GitExtensionsGridHeaderFirstThickness"] = BorderThickness;
            Resources["GitExtensionsGridHeaderThickness"] = new Thickness(0, pixel, pixel, pixel);
        });
    }

    protected override Type StyleKeyOverride => typeof(Border);
}
