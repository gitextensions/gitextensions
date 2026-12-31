using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using GitExtensions.Platform;
using AvaloniaSize = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Measures text with the native WinForms GDI boundary on Windows and an Avalonia fallback elsewhere.
/// </summary>
internal static class WinFormsTextMeasurer
{
    private const uint DrawTextCalculateRectangle = 0x400;
    private const uint DrawTextBottom = 0x8;
    private const uint DrawTextSingleLine = 0x20;
    private const uint DrawTextNoPrefix = 0x800;

    /// <summary>
    ///  Gets the source text renderer's glyph-overhang insets from the current font metrics.
    /// </summary>
    public static Avalonia.Thickness GetTextRendererPadding(TextBlock owner)
        => GetTextRendererPadding(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontSize);

    internal static Avalonia.Thickness GetTextRendererPadding(TemplatedControl owner, double renderScaling = 1)
        => GetTextRendererPadding(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontSize * renderScaling);

    private static Avalonia.Thickness GetTextRendererPadding(FontFamily fontFamily, FontStyle fontStyle, FontWeight fontWeight, double fontSize)
    {
        // TextRenderer's glyph overhang margins use the current font height, not a
        // screenshot offset. Reuse the same GDI metric as native measurement on Windows.
        if (AppPlatform.IsWindows
            && TryMeasureWithGdi(fontFamily, fontStyle, fontWeight, fontSize, "0", true, true,
                out _, out Avalonia.Thickness padding, out _))
        {
            return padding;
        }

        double overhangPadding = MeasureSize(fontFamily, fontStyle, fontWeight, fontSize, "0").Height / 6;
        return new Avalonia.Thickness(Math.Ceiling(overhangPadding), 0, Math.Ceiling(overhangPadding * 1.5), 0);
    }

    // The system MessageBox dialog font is Segoe UI with an 11-pixel character height at 96 DPI.
    internal static int GetSystemDialogFontHeight(double renderScaling)
    {
        if (AppPlatform.IsWindows && TryMeasureWithGdi(new FontFamily("Segoe UI"), FontStyle.Normal, FontWeight.Normal,
            11 * renderScaling, "0", true, false, out _, out _, out TextMetric metrics))
        {
            return metrics.Height;
        }

        // Other desktops have no Win32 dialog font. Scale the source 96-DPI vertical dialog unit.
        return (int)Math.Round(13 * renderScaling, MidpointRounding.AwayFromZero);
    }

    // ToolStripManager.DefaultFont is SystemFonts.MenuFont. Measure that font for
    // the source's preferred item height even when the port renders its bundled face.
    internal static double GetSystemMenuTextHeight(double scale)
    {
        if (AppPlatform.IsWindows)
        {
            const uint getNonClientMetrics = 0x0029;
            NonClientMetrics metrics = new() { Size = (uint)Marshal.SizeOf<NonClientMetrics>() };
            if (SystemParametersInfoForDpi(getNonClientMetrics, metrics.Size, ref metrics, 0, (uint)Math.Round(96 * scale))
                && !string.IsNullOrEmpty(metrics.MenuFont.FaceName)
                && TryMeasureWithGdi(new FontFamily(metrics.MenuFont.FaceName),
                    metrics.MenuFont.Italic != 0 ? FontStyle.Italic : FontStyle.Normal,
                    (FontWeight)metrics.MenuFont.Weight, Math.Abs(metrics.MenuFont.Height), "0", true, true,
                    out AvaloniaSize measured, out _, out _))
            {
                return measured.Height / scale;
            }
        }

        // Other platforms use the port's bundled default menu font.
        double height = MeasureSize(AvaloniaFontSettings.UiFamily, FontStyle.Normal, FontWeight.Normal,
            AvaloniaFontSettings.DefaultUiFontSize * scale, "0", useTextRendererPadding: true).Height;
        return Math.Round(height) / scale;
    }

    public static double Measure(TemplatedControl owner, string value)
        => MeasureSize(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontSize, value).Width;

    public static double Measure(TextBlock owner, string value)
        => MeasureSize(owner, value).Width;

    public static AvaloniaSize MeasureSize(TextBlock owner, string value, bool singleLine = true)
        => MeasureSize(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontSize, value, singleLine);

    public static AvaloniaSize MeasureTextRenderer(TextBlock owner, string value, double renderScaling = 1)
    {
        // Measure at the native output resolution before expressing the result in DIPs.
        AvaloniaSize size = MeasureSize(
            owner.FontFamily,
            owner.FontStyle,
            owner.FontWeight,
            owner.FontSize * renderScaling,
            value,
            singleLine: true,
            useTextRendererPadding: true);
        return new AvaloniaSize(size.Width / renderScaling, size.Height / renderScaling);
    }

    public static double GetRenderScaling(Control owner) => TopLevel.GetTopLevel(owner)?.RenderScaling ?? 1;

    /// <summary>Gets the integer horizontal unit used by WinForms AutoScaleMode.Font at the output DPI.</summary>
    internal static int GetFontAutoScaleWidth(Control owner, double renderScaling)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        FontFamily family = owner.GetValue(TextElement.FontFamilyProperty);
        FontStyle style = owner.GetValue(TextElement.FontStyleProperty);
        FontWeight weight = owner.GetValue(TextElement.FontWeightProperty);
        double size = owner.GetValue(TextElement.FontSizeProperty) * renderScaling;

        // ContainerControl uses the average character width for fixed-pitch GDI fonts,
        // and the rounded alphabet extent for variable-pitch fonts.
        if (AppPlatform.IsWindows && TryMeasureWithGdi(family, style, weight, size, alphabet, true, false,
            out AvaloniaSize nativeSize, out _, out TextMetric metrics))
        {
            return Math.Max(1, (metrics.PitchAndFamily & 1) == 0
                ? metrics.AverageCharacterWidth
                : (int)Math.Round((float)nativeSize.Width / alphabet.Length));
        }

        double width = MeasureSize(family, style, weight, size, alphabet).Width;
        return Math.Max(1, (int)Math.Round((float)width / alphabet.Length));
    }

    public static void ObserveRenderScaling(Control owner, Action update)
    {
        TopLevel? root = null;
        owner.AttachedToVisualTree += (_, _) =>
        {
            root = TopLevel.GetTopLevel(owner);
            if (root is not null)
            {
                root.ScalingChanged += OnScalingChanged;
            }

            update();
        };
        owner.DetachedFromVisualTree += (_, _) =>
        {
            if (root is not null)
            {
                root.ScalingChanged -= OnScalingChanged;
                root = null;
            }
        };

        void OnScalingChanged(object? sender, EventArgs e) => update();
    }

    /// <summary>
    ///  Preserves the source TextRenderer allocation while reserving its overhang space for the actual shaped text.
    /// </summary>
    internal static double MeasureTextRendererLayoutWidth(TextBlock owner, string value)
    {
        if (value.Length == 0)
        {
            return 0;
        }

        double sourceWidth = MeasureTextRenderer(owner, value).Width;
        FormattedText text = new(value, CultureInfo.CurrentUICulture, owner.FlowDirection,
            new Typeface(owner.FontFamily, owner.FontStyle, owner.FontWeight), owner.FontSize, foreground: null);
        Avalonia.Thickness padding = GetTextRendererPadding(owner);
        return Math.Max(sourceWidth, Math.Ceiling(text.WidthIncludingTrailingWhitespace) + padding.Left + padding.Right);
    }

    /// <summary>Measures a displayed caption after its mnemonic has already been removed.</summary>
    internal static AvaloniaSize MeasureDisplayText(TemplatedControl owner, string display)
        => MeasureTextRenderer(owner, display.Replace("&", "&&", StringComparison.Ordinal));

    public static AvaloniaSize MeasureTextRenderer(TemplatedControl owner, string value, double renderScaling = 1)
        => MeasureSize(
            owner.FontFamily,
            owner.FontStyle,
            owner.FontWeight,
            owner.FontSize * renderScaling,
            value,
            singleLine: true,
            useTextRendererPadding: true) / renderScaling;

    public static AvaloniaSize MeasureSize(TemplatedControl owner, string value)
        => MeasureSize(owner.FontFamily, owner.FontStyle, owner.FontWeight, owner.FontSize, value, singleLine: true);

    /// <summary>
    ///  Measures the source renderer's NoPadding-only text without changing its literal paint caption.
    /// </summary>
    public static AvaloniaSize MeasureTextRendererNoPadding(TemplatedControl owner, string value, double renderScaling = 1)
        => MeasureTextRendererNoPadding(owner, value, renderScaling, out _);

    internal static AvaloniaSize MeasureTextRendererNoPadding(TemplatedControl owner, string value, double renderScaling, out int ascent)
    {
        ascent = 0;
        if (value.Length == 0)
        {
            return default;
        }

        // Ref labels measure with NoPadding alone but paint with NoPrefix. Keep this
        // separate from the literal single-line route used by other controls.
        if (AppPlatform.IsWindows
            && TryMeasureWithGdi(owner.FontFamily, owner.FontStyle, owner.FontWeight,
                owner.FontSize * renderScaling, value, false, false, out AvaloniaSize size, out _, out TextMetric metrics, parsePrefixes: true))
        {
            ascent = metrics.Ascent;
            return size / renderScaling;
        }

        string measuredValue = RemoveMeasurePrefixes(value);
        FormattedText text = new(measuredValue.Length == 0 ? " " : measuredValue,
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(owner.FontFamily, owner.FontStyle, owner.FontWeight), owner.FontSize, foreground: null);
        return new AvaloniaSize(measuredValue.Length == 0 ? 0 : text.WidthIncludingTrailingWhitespace, text.Height);
    }

    private static string RemoveMeasurePrefixes(string value)
    {
        StringBuilder text = new(value.Length);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (character != '&')
            {
                text.Append(character);
            }
            else if (index + 1 < value.Length && value[index + 1] == '&')
            {
                text.Append('&');
                index++;
            }
        }

        return text.ToString();
    }

    /// <summary>
    ///  Gets the common control's default image-free tab minimum, excluding its outer padding.
    /// </summary>
    public static double GetTabCaptionMinimumWidth(TextBlock owner)
    {
        // The native tab reserves six average-width characters even for an empty caption.
        if (AppPlatform.IsWindows
            && TryMeasureWithGdi(owner.FontFamily, owner.FontStyle, owner.FontWeight,
                owner.FontSize, "0", true, false, out _, out _, out TextMetric metrics)
            && metrics.AverageCharacterWidth > 0)
        {
            return 6 * metrics.AverageCharacterWidth;
        }

        return 6 * Math.Ceiling(MeasureSize(owner, "0").Width);
    }

    /// <summary>
    ///  Measures a literal caption using the current font and source text-renderer flags.
    /// </summary>
    public static AvaloniaSize MeasureSize(
        FontFamily fontFamily,
        FontStyle fontStyle,
        FontWeight fontWeight,
        double fontSize,
        string value,
        bool singleLine = true,
        bool useTextRendererPadding = false)
    {
        string measuredValue = singleLine ? value : value.TrimEnd('\r', '\n');
        if (measuredValue.Length == 0)
        {
            return default;
        }

        if (AppPlatform.IsWindows
            && TryMeasureWithGdi(
                fontFamily,
                fontStyle,
                fontWeight,
                fontSize,
                measuredValue,
                singleLine,
                useTextRendererPadding,
                out AvaloniaSize size,
                out _,
                out _))
        {
            return size;
        }

        // DrawTextEx parses mnemonic prefixes on the padded route. FormattedText treats them literally.
        if (useTextRendererPadding && measuredValue.Contains('&'))
        {
            measuredValue = RemoveMeasurePrefixes(measuredValue);
        }

        Typeface typeface = new(fontFamily, fontStyle, fontWeight);
        FormattedText formattedText = new(
            measuredValue.Length == 0 ? "0" : measuredValue,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground: null);
        double width = measuredValue.Length == 0 ? 0 : formattedText.WidthIncludingTrailingWhitespace;
        if (useTextRendererPadding)
        {
            double overhangPadding = formattedText.Height / 6;
            width += Math.Ceiling(overhangPadding) + Math.Ceiling(overhangPadding * 1.5);
        }

        return new AvaloniaSize(width, formattedText.Height);
    }

    private static bool TryMeasureWithGdi(
        FontFamily fontFamily,
        FontStyle fontStyle,
        FontWeight fontWeight,
        double fontSize,
        string value,
        bool singleLine,
        bool useTextRendererPadding,
        out AvaloniaSize size,
        out Avalonia.Thickness textPadding,
        out TextMetric fontMetrics,
        bool parsePrefixes = false)
    {
        textPadding = default;
        fontMetrics = default;

        // GDI silently substitutes a system font for embedded families. Measure with the rendering engine instead.
        if (AvaloniaFontSettings.IsBundled(fontFamily.Name))
        {
            size = default;
            return false;
        }

        const int defaultCharset = 1;
        const int outDefaultPrecision = 0;
        const int clipDefaultPrecision = 0;
        const int defaultQuality = 0;
        const int defaultPitchAndFamily = 0;

        nint deviceContext = GetDC(0);
        if (deviceContext == 0)
        {
            size = default;
            return false;
        }

        nint font = CreateFont(
            -(int)Math.Ceiling(fontSize),
            0,
            0,
            0,
            (int)fontWeight,
            fontStyle == FontStyle.Italic,
            false,
            false,
            defaultCharset,
            outDefaultPrecision,
            clipDefaultPrecision,
            defaultQuality,
            defaultPitchAndFamily,
            fontFamily.Name);
        if (font == 0)
        {
            ReleaseDC(0, deviceContext);
            size = default;
            return false;
        }

        nint previousFont = SelectObject(deviceContext, font);
        GetTextMetrics(deviceContext, out fontMetrics);

        NativeRectangle rectangle = default;
        int measuredHeight;
        if (useTextRendererPadding && GetTextMetrics(deviceContext, out TextMetric metric))
        {
            rectangle.Right = int.MaxValue;
            rectangle.Bottom = int.MaxValue;
            float overhangPadding = metric.Height / 6f;
            textPadding = new Avalonia.Thickness(Math.Ceiling(overhangPadding), 0, Math.Ceiling(overhangPadding * 1.5f), 0);
            DrawTextParameters parameters = new()
            {
                Size = (uint)Marshal.SizeOf<DrawTextParameters>(),
                LeftMargin = (int)Math.Ceiling(overhangPadding),
                RightMargin = (int)Math.Ceiling(overhangPadding * 1.5f),
            };
            measuredHeight = DrawTextEx(
                deviceContext,
                value,
                value.Length,
                ref rectangle,
                DrawTextCalculateRectangle | DrawTextBottom,
                ref parameters);
        }
        else
        {
            if (parsePrefixes)
            {
                // TextRenderer's Size.Empty proposed bounds become unconstrained.
                rectangle.Right = int.MaxValue;
                rectangle.Bottom = int.MaxValue;
            }

            measuredHeight = DrawText(
                deviceContext,
                value,
                value.Length,
                ref rectangle,
                DrawTextCalculateRectangle | (parsePrefixes ? 0 : DrawTextNoPrefix) | (singleLine ? DrawTextSingleLine : 0));
        }

        SelectObject(deviceContext, previousFont);
        DeleteObject(font);
        ReleaseDC(0, deviceContext);
        size = new AvaloniaSize(rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top);
        return measuredHeight > 0;
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoForDpi(uint action, uint parameter, ref NonClientMetrics metrics, uint flags, uint dpi);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NonClientMetrics
    {
        public uint Size;
        public int BorderWidth;
        public int ScrollWidth;
        public int ScrollHeight;
        public int CaptionWidth;
        public int CaptionHeight;
        public LogFont CaptionFont;
        public int SmallCaptionWidth;
        public int SmallCaptionHeight;
        public LogFont SmallCaptionFont;
        public int MenuWidth;
        public int MenuHeight;
        public LogFont MenuFont;
        public LogFont StatusFont;
        public LogFont MessageFont;
        public int PaddedBorderWidth;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height;
        public int Width;
        public int Escapement;
        public int Orientation;
        public int Weight;
        public byte Italic;
        public byte Underline;
        public byte StrikeOut;
        public byte CharacterSet;
        public byte OutPrecision;
        public byte ClipPrecision;
        public byte Quality;
        public byte PitchAndFamily;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FaceName;
    }

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint deviceContext);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(
        int height,
        int width,
        int escapement,
        int orientation,
        int weight,
        [MarshalAs(UnmanagedType.Bool)] bool italic,
        [MarshalAs(UnmanagedType.Bool)] bool underline,
        [MarshalAs(UnmanagedType.Bool)] bool strikeOut,
        int charSet,
        int outputPrecision,
        int clippingPrecision,
        int quality,
        int pitchAndFamily,
        string faceName);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint deviceContext, nint value);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawText(
        nint deviceContext,
        string text,
        int textLength,
        ref NativeRectangle rectangle,
        uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextEx(
        nint deviceContext,
        string text,
        int textLength,
        ref NativeRectangle rectangle,
        uint format,
        ref DrawTextParameters parameters);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextMetrics(nint deviceContext, out TextMetric metric);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrawTextParameters
    {
        public uint Size;
        public int TabLength;
        public int LeftMargin;
        public int RightMargin;
        public uint LengthDrawn;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TextMetric
    {
        public int Height;
        public int Ascent;
        public int Descent;
        public int InternalLeading;
        public int ExternalLeading;
        public int AverageCharacterWidth;
        public int MaximumCharacterWidth;
        public int Weight;
        public int Overhang;
        public int DigitizedAspectX;
        public int DigitizedAspectY;
        public char FirstCharacter;
        public char LastCharacter;
        public char DefaultCharacter;
        public char BreakCharacter;
        public byte Italic;
        public byte Underlined;
        public byte StruckOut;
        public byte PitchAndFamily;
        public byte CharacterSet;
    }
}
