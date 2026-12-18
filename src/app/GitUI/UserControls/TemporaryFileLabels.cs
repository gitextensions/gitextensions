using System.Drawing;
using GitExtUtils.GitUI.Theming;
using GitUI.Properties;
using GitUI.Theming;

namespace GitUI.UserControls;

/// <summary>
///  Temporary per-file labels for a diff review session, as requested in
///  https://github.com/gitextensions/gitextensions/issues/13205.
/// </summary>
/// <remarks>
///  Labels live only as long as the owning <see cref="FileStatusList"/> instance
///  (for example a <c>FormDiff</c> window) and are intentionally never persisted:
///  they mark which files of the current diff have been reviewed, in which order
///  or with which outcome. A label is identified by the file path, so it survives
///  list rebuilds (refresh, filter, regrouping) within the same session.
/// </remarks>
internal sealed class TemporaryFileLabels
{
    /// <summary>
    ///  No label; also the hotkey that clears the label of the selected files.
    /// </summary>
    public const int NoLabel = 0;

    /// <summary>
    ///  The highest assignable label, following the hotkeys 1-9 from the issue.
    /// </summary>
    public const int MaxLabel = 9;

    // Base palette; GetColor adapts each color to the active theme.
    private static readonly Color[] _labelColors =
    [
        Color.FromArgb(0xD3, 0x2F, 0x2F),
        Color.FromArgb(0xF5, 0x7C, 0x00),
        Color.FromArgb(0x38, 0x8E, 0x3C),
        Color.FromArgb(0x00, 0x89, 0x7B),
        Color.FromArgb(0x19, 0x76, 0xD2),
        Color.FromArgb(0x7B, 0x1F, 0xA2),
        Color.FromArgb(0x6D, 0x4C, 0x41),
        Color.FromArgb(0xC2, 0x18, 0x5B),
        Color.FromArgb(0x54, 0x6E, 0x7A),
    ];

    // Keyed by label and adapted color: the same label is drawn against the
    // panel background, the selection highlight and the menu background.
    private static readonly Dictionary<(int Label, Color Color), Bitmap> _labelIcons = [];

    private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);

    /// <summary>
    ///  Gets the number of labelled files in this session.
    /// </summary>
    public int Count => _labels.Count;

    /// <summary>
    ///  Gets the display color of the given label, adapted to the panel
    ///  background of the active theme.
    /// </summary>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    public static Color GetColor(int label) => GetColor(label, Color.Empty);

    /// <summary>
    ///  Gets the display color of the given label, adapted for contrast
    ///  against <paramref name="backColor"/> (for example the selection
    ///  highlight of a selected row). <see cref="Color.Empty"/> means the
    ///  panel background of the active theme.
    /// </summary>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    /// <param name="backColor">The background the label is drawn on.</param>
    public static Color GetColor(int label, Color backColor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(label, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(label, MaxLabel);

        Color color = _labelColors[label - 1];
        if (backColor == Color.Empty)
        {
            backColor = AppColor.PanelBackground.GetThemeColor();
        }

        // AdaptForeColor forces a 4.5:1 text contrast ratio, which darkens
        // these saturated colours a lot in light mode and even more on the
        // selection highlight. The markers only need to stay recognisable,
        // so keep the palette as is on a light background and blend towards
        // white on a selected row / dark background instead.
        double luminance = RelativeLuminance(backColor);
        int saturation = Math.Max(backColor.R, Math.Max(backColor.G, backColor.B))
            - Math.Min(backColor.R, Math.Min(backColor.G, backColor.B));
        if (saturation > 30 && luminance is > 0.03 and < 0.75)
        {
            // Selection highlight (or inactive selection): towards white,
            // but only partway — 0.65 washed the colours out (too bright).
            return BlendTowardsWhite(color, 0.42);
        }

        return luminance < 0.1
            ? BlendTowardsWhite(color, 0.35)
            : color;

        static Color BlendTowardsWhite(Color color, double amount) => Color.FromArgb(
            color.A,
            (int)(color.R + ((255 - color.R) * amount)),
            (int)(color.G + ((255 - color.G) * amount)),
            (int)(color.B + ((255 - color.B) * amount)));

        static double RelativeLuminance(Color color)
        {
            static double Linearize(int channel)
            {
                double value = channel / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Linearize(color.R)) + (0.7152 * Linearize(color.G)) + (0.0722 * Linearize(color.B));
        }
    }

    /// <summary>
    ///  Gets the tag icon tinted in the color of the given label.
    ///  Only a few colored tag icons exist as resources, so the pale body of
    ///  the existing tag icon is recolored at runtime for all nine labels;
    ///  the dark outline is kept as is.
    /// </summary>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    public static Bitmap GetIcon(int label) => GetIcon(label, Color.Empty);

    /// <summary>
    ///  Gets the tag icon tinted in the color of the given label, adapted
    ///  for contrast against <paramref name="backColor"/>.
    /// </summary>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    /// <param name="backColor">The background the icon is drawn on;
    ///  <see cref="Color.Empty"/> means the panel background.</param>
    public static Bitmap GetIcon(int label, Color backColor)
    {
        Color color = GetColor(label, backColor);
        if (!_labelIcons.TryGetValue((label, color), out Bitmap? icon))
        {
            icon = CreateIcon(color);
            _labelIcons[(label, color)] = icon;
        }

        return icon;

        static Bitmap CreateIcon(Color color)
        {
            Bitmap icon = new(Images.Tag);
            for (int y = 0; y < icon.Height; y++)
            {
                for (int x = 0; x < icon.Width; x++)
                {
                    Color pixel = icon.GetPixel(x, y);
                    int lightest = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    int darkest = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    if (pixel.A == 0 || darkest < 170)
                    {
                        // Transparent background and the dark outline stay untouched.
                        continue;
                    }

                    // Pale body: shade the label color by the pixel brightness
                    // so the original shading of the tag survives.
                    double shade = 0.85 + (0.15 * lightest / 255.0);
                    icon.SetPixel(x, y, Color.FromArgb(
                        pixel.A,
                        (int)(color.R * shade),
                        (int)(color.G * shade),
                        (int)(color.B * shade)));
                }
            }

            return icon;
        }
    }

    /// <summary>
    ///  Formats the marker shown in front of a labelled file, for example "[1] ".
    /// </summary>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    public static string Format(int label)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(label, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(label, MaxLabel);

        return $"[{label}] ";
    }

    /// <summary>
    ///  Toggles <paramref name="label"/> for the file at <paramref name="filePath"/>:
    ///  removes it when the file already has that label, assigns it otherwise.
    /// </summary>
    /// <param name="filePath">The path of the file, as in <c>GitItemStatus.Name</c>.</param>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    /// <returns><c>true</c> if the stored label changed.</returns>
    public bool Toggle(string filePath, int label)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(label, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(label, MaxLabel);

        return GetLabel(filePath) == label ? Clear(filePath) : TryAssign(filePath, label);
    }

    /// <summary>
    ///  Assigns <paramref name="label"/> to the file at <paramref name="filePath"/>.
    /// </summary>
    /// <param name="filePath">The path of the file, as in <c>GitItemStatus.Name</c>.</param>
    /// <param name="label">The label, 1 to <see cref="MaxLabel"/>.</param>
    /// <returns><c>true</c> if the stored label changed.</returns>
    public bool TryAssign(string filePath, int label)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(label, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(label, MaxLabel);

        if (_labels.TryGetValue(filePath, out int existing) && existing == label)
        {
            return false;
        }

        _labels[filePath] = label;
        return true;
    }

    /// <summary>
    ///  Removes the label of the file at <paramref name="filePath"/>, if any.
    /// </summary>
    /// <param name="filePath">The path of the file, as in <c>GitItemStatus.Name</c>.</param>
    /// <returns><c>true</c> if a label was removed.</returns>
    public bool Clear(string filePath)
    {
        return _labels.Remove(filePath);
    }

    /// <summary>
    ///  Removes all labels of this session.
    /// </summary>
    public void ClearAll()
    {
        _labels.Clear();
    }

    /// <summary>
    ///  Gets the label of the file at <paramref name="filePath"/>, if any.
    /// </summary>
    /// <param name="filePath">The path of the file, as in <c>GitItemStatus.Name</c>.</param>
    /// <returns>The label, 1 to <see cref="MaxLabel"/>, or <c>null</c> when the file has no label.</returns>
    public int? GetLabel(string filePath)
    {
        return _labels.TryGetValue(filePath, out int label) ? label : null;
    }
}
