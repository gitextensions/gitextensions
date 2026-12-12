using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Point = Avalonia.Point;

namespace GitUI.Compat;

/// <summary>
///  Places centred strokes on the device pixel grid without changing their path geometry.
/// </summary>
internal static class PixelStrokeAlignment
{
    /// <summary>
    ///  Gets the visual's origin relative to the render target, in DIPs.
    /// </summary>
    internal static Point GetRenderOrigin(Visual visual)
        => TopLevel.GetTopLevel(visual) is TopLevel topLevel
            ? visual.TranslatePoint(default, topLevel) ?? default
            : default;

    /// <summary>
    ///  Aligns the path from a grid anchor in the drawing context's units.
    /// </summary>
    internal static DrawingContext.PushedState Push(DrawingContext context, int pixelWidth, double renderScaling, Point anchor)
    {
        // Avalonia's integer device coordinates are pixel edges. An odd pen needs
        // its centre half a pixel past the edge for both sides to be fully covered.
        double phase = (pixelWidth % 2) / 2d;
        double x = anchor.X * renderScaling;
        double y = anchor.Y * renderScaling;
        return context.PushTransform(Matrix.CreateTranslation(GetOffset(x), GetOffset(y)));

        double GetOffset(double pixel) => (Math.Floor(pixel + 0.5 - phase) + phase - pixel) / renderScaling;
    }
}
