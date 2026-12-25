using Avalonia;
using Avalonia.Media;
using GitCommands;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Bridges the point-based Git Extensions font settings to Avalonia typography resources.
/// </summary>
public static class AvaloniaFontSettings
{
    private const double DeviceIndependentPixelsPerPoint = 96d / 72d;
    private const float DefaultUiPoints = 8.5F;
    internal const double DefaultUiFontSize = DefaultUiPoints * DeviceIndependentPixelsPerPoint;
    private const string UiName = "Open Sans";
    private const string MonoName = "Cascadia Mono";
    private const string Collection = "avares://GitUI.Avalonia/Fonts#";

    internal static readonly WinFormsShims.Font DefaultUiFont = new(UiName, DefaultUiPoints);
    internal static readonly WinFormsShims.Font DefaultFixedWidthFont = new(MonoName, 10);
    internal static readonly WinFormsShims.Font DefaultMonospaceFont = new(MonoName, 9);

    /// <summary>
    ///  Gets the embedded menu and system text family.
    /// </summary>
    public static FontFamily UiFamily { get; } = new(Collection + UiName);

    /// <summary>
    ///  Gets the embedded fixed-pitch family.
    /// </summary>
    public static FontFamily MonoFamily { get; } = new(Collection + MonoName);

    // The shared getters supply Consolas even for an absent key. Only a stored value is a user choice.
    internal static WinFormsShims.Font FixedWidthFont => AppSettings.GetFont("difffont", null) ?? DefaultFixedWidthFont;

    internal static WinFormsShims.Font MonospaceFont => AppSettings.GetFont("monospacefont", null) ?? DefaultMonospaceFont;

    /// <summary>
    ///  Registers Avalonia's embedded collection for the default and for settings that store only family names.
    /// </summary>
    public static AppBuilder UseBundledFonts(this AppBuilder builder)
        => builder.With(new FontManagerOptions
        {
            DefaultFamilyName = Collection + UiName,

            // Mapping system names would also redirect fallback for characters missing from Open Sans.
            FontFamilyMappings = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase)
            {
                [UiName] = UiFamily,
                [MonoName] = MonoFamily,
            },
        });

    /// <summary>
    ///  Supplies the UI defaults before the shared settings parser reads the system font.
    /// </summary>
    public static void InstallPlatformDefaults(Application application)
    {
        application.Resources["GitExtensionsUiFontSize"] = DefaultUiFontSize;
        application.Resources["GitExtensionsCommitFontSize"] = DefaultUiFontSize;
        application.Resources["GitExtensionsUiFontFamily"] = UiFamily;
        application.Resources["GitExtensionsCommitFontFamily"] = UiFamily;
        application.Resources["GitExtensionsFixedWidthFontFamily"] = MonoFamily;
        application.Resources["GitExtensionsMonospaceFontFamily"] = MonoFamily;
        application.Resources["GitExtensionsGenericMonospaceFontFamily"] = MonoFamily;

        WinFormsShims.SystemFonts.DefaultFont = DefaultUiFont;
        WinFormsShims.SystemFonts.MessageBoxFont = DefaultUiFont;
    }

    internal static bool IsBundled(string name)
        => string.Equals(name, UiName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, MonoName, StringComparison.OrdinalIgnoreCase);

    internal static FontFamily Resolve(string name)
        => string.Equals(name, UiName, StringComparison.OrdinalIgnoreCase) ? UiFamily
            : string.Equals(name, MonoName, StringComparison.OrdinalIgnoreCase) ? MonoFamily
            : new FontFamily(name);

    /// <summary>Publishes the loaded application fonts to the shared Avalonia styles.</summary>
    public static void ApplyAppSettings()
    {
        Application application = Application.Current
            ?? throw new InvalidOperationException("The Avalonia application was not created.");

        WinFormsGraphicsTextMeasurer.ClearCache();
        ApplyFont(application, "GitExtensionsUi", AppSettings.Font);
        ApplyFont(application, "GitExtensionsCommit", AppSettings.CommitFont);
        ApplyFont(application, "GitExtensionsFixedWidth", FixedWidthFont);
        ApplyFont(application, "GitExtensionsMonospace", MonospaceFont);
    }

    private static void ApplyFont(Application application, string resourcePrefix, WinFormsShims.Font font)
    {
        application.Resources[$"{resourcePrefix}FontFamily"] = Resolve(font.Name);
        application.Resources[$"{resourcePrefix}FontSize"] = font.Size * DeviceIndependentPixelsPerPoint;
        application.Resources[$"{resourcePrefix}FontStyle"] = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        application.Resources[$"{resourcePrefix}FontWeight"] = font.Bold ? FontWeight.Bold : FontWeight.Normal;
    }

    internal static double ToDeviceIndependentPixels(float points)
        => points * DeviceIndependentPixelsPerPoint;

    internal static float ToPoints(double deviceIndependentPixels)
        => (float)(deviceIndependentPixels / DeviceIndependentPixelsPerPoint);
}
