using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace GitUI.Compat;

/// <summary>
///  Paints a RichTextBox Fixed3D border over the editor's existing non-client inset.
/// </summary>
internal sealed class NativeRichEditFrame : Control
{
    public NativeRichEditFrame()
    {
        IsHitTestVisible = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        PixelStrokeAlignment.AlignFrame(this);
        WinFormsTextMeasurer.ObserveRenderScaling(this, InvalidateVisual);
    }

    internal static void ApplyInset(TemplatedControl editor)
        => WinFormsTextMeasurer.ObserveRenderScaling(editor, () =>
            editor.BorderThickness = new Thickness(2 / WinFormsTextMeasurer.GetRenderScaling(editor)));

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        // The system bevel is two device pixels at every DPI. The bottom and right strokes own their corners.
        double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
        Rect outer = new(Bounds.Size);
        if (outer.Width < 4 * pixel || outer.Height < 4 * pixel)
        {
            return;
        }

        DrawEdge(outer, "GitExtensionsNativeRichEditOuterShadowBrush", "GitExtensionsNativeRichEditOuterLightBrush");
        DrawEdge(outer.Deflate(pixel), "GitExtensionsNativeRichEditInnerShadowBrush", "GitExtensionsNativeRichEditInnerLightBrush");

        void DrawEdge(Rect area, string shadowKey, string lightKey)
        {
            IBrush shadow = (IBrush)this.FindResource(shadowKey)!;
            IBrush light = (IBrush)this.FindResource(lightKey)!;
            context.FillRectangle(shadow, new Rect(area.Left, area.Top, area.Width, pixel));
            context.FillRectangle(shadow, new Rect(area.Left, area.Top, pixel, area.Height));
            context.FillRectangle(light, new Rect(area.Right - pixel, area.Top, pixel, area.Height));
            context.FillRectangle(light, new Rect(area.Left, area.Bottom - pixel, area.Width, pixel));
        }
    }
}
