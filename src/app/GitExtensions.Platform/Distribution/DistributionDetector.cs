using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Produces the <see cref="DistributionProfile"/> of the running installation.
/// </summary>
/// <remarks>
///  Detection runs first. A packager's <c>packaging.json</c> next to the application then may name the kind and
///  override single answers; an invalid declaration is logged and the detected profile is kept.
/// </remarks>
public static class DistributionDetector
{
    public const string PackagingFileName = "packaging.json";

    internal const string FlatpakInfoPath = "/.flatpak-info";

    public static DistributionProfile Detect(IDistributionEnvironment environment, Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        warn ??= message => Trace.TraceWarning(message);

        DistributionProfile detected = DistributionDefaults.For(DetectKind(environment, warn));
        string declaration = Path.Join(environment.BaseDirectory, PackagingFileName);
        if (!environment.FileExists(declaration))
        {
            return detected;
        }

        try
        {
            return PackagingDeclaration.Apply(detected, environment.ReadAllText(declaration));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            warn($"The packaging declaration {declaration} is ignored: {exception.Message}");
            return detected;
        }
    }

    internal static DistributionKind DetectKind(IDistributionEnvironment environment, Action<string> warn)
        => environment.Os switch
        {
            OperatingSystemFamily.Windows => environment.HasPackageIdentity ? DistributionKind.Msix
                : IsMarkedPortable(environment, warn) ? DistributionKind.WindowsPortable
                : DistributionKind.WindowsInstaller,
            OperatingSystemFamily.MacOS => !string.IsNullOrEmpty(environment.GetEnvironmentVariable("APP_SANDBOX_CONTAINER_ID"))
                ? DistributionKind.MacAppStore
                : DistributionKind.MacAppBundle,
            _ => environment.FileExists(FlatpakInfoPath) ? DistributionKind.Flatpak
                : !string.IsNullOrEmpty(environment.GetEnvironmentVariable("SNAP_NAME")) ? DetectSnapConfinement(environment, warn)
                : !string.IsNullOrEmpty(environment.GetEnvironmentVariable("APPIMAGE")) ? DistributionKind.AppImage
                : DistributionKind.SystemPackage,
        };

    /// <summary>
    ///  Reads the <c>IsPortable</c> application setting that the portable archive sets in the application configuration.
    /// </summary>
    private static bool IsMarkedPortable(IDistributionEnvironment environment, Action<string> warn)
    {
        string? configuration = environment.ApplicationConfigurationFile;
        if (configuration is null || !environment.FileExists(configuration))
        {
            return false;
        }

        try
        {
            string? value = XDocument.Parse(environment.ReadAllText(configuration))
                .Element("configuration")?
                .Element("applicationSettings")?
                .Element("GitCommands.Properties.Settings")?
                .Elements("setting")
                .FirstOrDefault(setting => (string?)setting.Attribute("name") == "IsPortable")?
                .Element("value")?
                .Value;
            return bool.TryParse(value?.Trim(), out bool isPortable) && isPortable;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            warn($"The portable setting in {configuration} cannot be read: {exception.Message}");
            return false;
        }
    }

    /// <summary>
    ///  Reads <c>confinement:</c> from the snap's <c>meta/snap.yaml</c>. snapd treats a missing value as strict.
    /// </summary>
    private static DistributionKind DetectSnapConfinement(IDistributionEnvironment environment, Action<string> warn)
    {
        string? snap = environment.GetEnvironmentVariable("SNAP");
        if (string.IsNullOrEmpty(snap))
        {
            warn("SNAP is not set; assuming strict confinement.");
            return DistributionKind.StrictSnap;
        }

        string metadata = snap.TrimEnd('/') + "/meta/snap.yaml";
        string text;
        try
        {
            text = environment.ReadAllText(metadata);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warn($"{metadata} cannot be read; assuming strict confinement. {exception.Message}");
            return DistributionKind.StrictSnap;
        }

        foreach (string line in text.Split('\n'))
        {
            // Only the top-level key counts; an indented "confinement:" belongs to a nested mapping.
            if (!line.StartsWith("confinement:", StringComparison.Ordinal))
            {
                continue;
            }

            string value = line["confinement:".Length..];
            int comment = value.IndexOf('#');
            if (comment >= 0)
            {
                value = value[..comment];
            }

            value = value.Trim().Trim('"', '\'');
            switch (value)
            {
                case "classic":
                    return DistributionKind.ClassicSnap;
                case "strict" or "devmode":
                    return DistributionKind.StrictSnap;
                default:
                    warn($"{metadata} names the unknown confinement '{value}'; assuming strict confinement.");
                    return DistributionKind.StrictSnap;
            }
        }

        return DistributionKind.StrictSnap;
    }
}
