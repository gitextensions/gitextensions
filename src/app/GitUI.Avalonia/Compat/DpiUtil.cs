using Avalonia.Controls.ApplicationLifetimes;
using Application = Avalonia.Application;

namespace GitExtUtils.GitUI;

/// <summary>
/// Utility class related to DPI settings, primarily used for device-independent dimensions on high-DPI displays.
/// </summary>
public static class DpiUtil
{
    public static int DpiX => (int)Math.Round(96 * ScaleX);

    public static int DpiY => (int)Math.Round(96 * ScaleY);

    public static float ScaleX => (float)GetDesktopScale();

    public static float ScaleY => (float)GetDesktopScale();

    /// <summary>
    /// Gets whether the current scaling factor is not integer.
    /// </summary>
    public static bool IsFractional => Math.Floor(ScaleX) != ScaleX || Math.Floor(ScaleY) != ScaleY;

    /// <summary>
    /// Gets whether the current pixel density is not 96 DPI.
    /// </summary>
    public static bool IsNonStandard => DpiX != 96 || DpiY != 96;

    /// <summary>
    /// Returns a scaled copy of <paramref name="size"/> which takes equivalent
    /// screen space at the current DPI as the original would at 96 DPI.
    /// </summary>
    public static Size Scale(Size size)
    {
        Scale(ref size);
        return size;
    }

    /// <summary>
    /// Returns a scaled copy of <paramref name="size"/> which takes equivalent
    /// screen space at the current DPI as the original would at <paramref name="originalDpi"/>.
    /// </summary>
    public static Size Scale(Size size, int originalDpi)
    {
        if (originalDpi == 96)
        {
            return size;
        }

        // Avalonia renders device-independent lengths at the target screen scale.
        float scale = 96F / originalDpi;

        return new Size(
            (int)(size.Width * scale),
            (int)(size.Height * scale));
    }

    /// <summary>
    /// Modifies <paramref name="size"/> in place so that it takes equivalent screen
    /// space at the current DPI as the original value would at 96 DPI.
    /// </summary>
    public static void Scale(ref Size size)
    {
        size = Scale(size, originalDpi: 96);
    }

    /// <summary>
    /// Returns a scaled copy of measurement <paramref name="i"/> which has
    /// equivalent length on screen at the current DPI as the original would
    /// at 96 DPI.
    /// </summary>
    /// <param name="i">The value to scale.</param>
    /// <param name="ceiling">If <see langword="true" />, uses ceiling rounding to ensure the result is never smaller than the scaled value.</param>
    public static int Scale(int i, bool ceiling)
    {
        // At 96 DPI an integral logical value needs no rounding before Avalonia renders it.
        return i;
    }

    /// <summary>
    /// Returns a scaled copy of measurement <paramref name="i"/> which has
    /// equivalent length on screen at the current DPI as the original would
    /// at 96 DPI.
    /// </summary>
    /// <param name="i">The value to scale.</param>
    public static int Scale(int i) => Scale(i, ceiling: false);

    /// <summary>
    /// Returns a scaled copy of <paramref name="i"/> which has equivalent
    /// length on screen at the current DPI as the original would at
    /// <paramref name="originalDpi"/>.
    /// </summary>
    public static int Scale(int i, int originalDpi)
    {
        // Avalonia renders device-independent lengths at the target screen scale.
        float scale = 96F / originalDpi;

        return (int)(i * scale);
    }

    /// <summary>
    /// Returns a scaled copy of measurement <paramref name="i"/> which has
    /// equivalent length on screen at the current DPI at the original would
    /// at 96 DPI.
    /// </summary>
    public static float Scale(float i)
    {
        return MathF.Round(i);
    }

    /// <summary>
    /// Returns a scaled copy of <paramref name="f"/> which has equivalent
    /// length on screen at the current DPI as the original would at
    /// <paramref name="originalDpi"/>.
    /// </summary>
    public static float Scale(float f, int originalDpi)
    {
        // Avalonia renders device-independent lengths at the target screen scale.
        float scale = 96F / originalDpi;

        return f * scale;
    }

    /// <summary>
    /// Modifies <paramref name="point"/> in place so that it has equivalent physical
    /// screen position at the current DPI as the original value would at 96 DPI.
    /// </summary>
    public static Point Scale(Point point)
    {
        return point;
    }

    /// <summary>
    /// Modifies <paramref name="point"/> in place so that it has equivalent physical
    /// screen position at the current DPI as the original value would at <paramref name="originalDpi"/>.
    /// </summary>
    public static Point Scale(Point point, int originalDpi)
    {
        // Avalonia renders device-independent lengths at the target screen scale.
        float scale = 96F / originalDpi;

        return new Point(
            (int)(point.X * scale),
            (int)(point.Y * scale));
    }

    private static double GetDesktopScale()
    {
        // A command-line dialog can be the only realized window without being assigned as MainWindow.
        IClassicDesktopStyleApplicationLifetime? desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        return (desktop?.MainWindow ?? desktop?.Windows.LastOrDefault())?.RenderScaling ?? 1;
    }
}
