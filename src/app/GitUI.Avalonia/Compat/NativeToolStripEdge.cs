using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GitUI.Compat;

/// <summary>
///  Paints the native bottom line over a ToolStrip without taking space from its items.
/// </summary>
internal sealed class NativeToolStripEdge : Border
{
    public NativeToolStripEdge()
    {
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Bottom;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        PixelStrokeAlignment.AlignFrame(this, alignBottom: true);
        WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateThickness);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NativeToolStripDropDownMenuItem.UseSystemVisualStyleProperty)
        {
            UpdateThickness();
        }
    }

    private void UpdateThickness()
    {
        // ToolStripSystemRenderer adds a ButtonHighlight pen below InactiveBorder.
        // ToolStripProfessionalRenderer uses a single pen. Both paint in device pixels.
        double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
        double highlight = NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(this) ? pixel : 0;
        Height = pixel + highlight;
        BorderThickness = new Thickness(0, 0, 0, highlight);
    }
}
