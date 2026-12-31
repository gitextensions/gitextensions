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
    ///  Keeps a one-pixel frame on device edges without rounding the containing layout.
    /// </summary>
    internal static void AlignFrame(Control frame, bool alignBottom = false, bool trackAncestorMovement = false)
    {
        // A centered control can start on a half pixel. Aliasing alone can then discard one side of the border.
        TranslateTransform offset = new();
        frame.RenderTransform = offset;
        ObserveFrame(frame, (origin, scale) =>
        {
            offset.X = GetOffset(origin.X, frame.Bounds.Width, scale);
            offset.Y = GetOffset(origin.Y, frame.Bounds.Height, scale, alignBottom);
        }, trackAncestorMovement);
    }

    /// <summary>
    ///  Reports the untransformed frame origin when its position, size or render scale changes.
    /// </summary>
    internal static void ObserveFrame(Control frame, Action<Point, double> update, bool trackAncestorMovement = false)
    {
        if (trackAncestorMovement)
        {
            // A clipped strip can move without changing the size or effective viewport of an item within it.
            frame.LayoutUpdated += (_, _) => UpdateOffset();
        }
        else
        {
            frame.EffectiveViewportChanged += (_, _) => UpdateOffset();
            frame.SizeChanged += (_, _) => UpdateOffset();
        }

        WinFormsTextMeasurer.ObserveRenderScaling(frame, UpdateOffset);

        void UpdateOffset()
        {
            if (TopLevel.GetTopLevel(frame) is { } root
                && frame.GetVisualParent()?.TranslatePoint(frame.Bounds.Position, root) is Point origin)
            {
                update(origin, root.RenderScaling);
            }
        }
    }

    /// <summary>
    ///  Gets the offset to the nearest device edge for a final paint rectangle.
    /// </summary>
    internal static double GetOffset(double start, double length, double scale, bool alignEnd = false)
    {
        // Share the fractional size between both edges. Snapping the start alone can lose the far edge.
        double pixels = length * scale;
        double anchor = (start * scale) + ((pixels - Math.Round(pixels)) / 2);

        // A half pixel at the lower edge must round inward, away from the next row's background.
        double edge = alignEnd ? Math.Ceiling(anchor - 0.5) : Math.Round(anchor, MidpointRounding.AwayFromZero);
        return (edge - anchor) / scale;
    }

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
