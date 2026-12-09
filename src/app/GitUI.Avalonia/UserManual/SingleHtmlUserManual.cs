using GitCommands;
using GitExtensions.Platform;

namespace GitUI.UserManual;

public class SingleHtmlUserManual : IProvideUserManual
{
    private static string? _location;

    public static string Location => _location ??= ResolveLocation(
        AppContext.BaseDirectory, () => AppPlatform.IsWindows ? AppSettings.GetInstallDir() : null);

    private readonly string _anchorName;

    public SingleHtmlUserManual(string anchorName)
        : this(anchorName, Location)
    {
    }

    internal SingleHtmlUserManual(string anchorName, string location)
    {
        _anchorName = anchorName;
        IndexPath = Path.Join(location, "index.html");
    }

    public string GetUrl()
    {
        // A full file URI lets the native desktop launcher distinguish the path from its fragment.
        UriBuilder builder = new(new Uri(IndexPath, UriKind.Absolute)) { Fragment = _anchorName };
        return builder.Uri.AbsoluteUri;
    }

    internal string IndexPath { get; }

    internal static string ResolveLocation(string applicationDirectory, Func<string?> getInstallDir)
    {
        // The side-by-side app uses its own packaged manual when present.
        string applicationHelp = Path.Join(applicationDirectory, "help");
        if (File.Exists(Path.Join(applicationHelp, "index.html")))
        {
            return applicationHelp;
        }

        // The original installation setting can identify an existing shared manual.
        string? installDirectory = getInstallDir();
        if (!string.IsNullOrEmpty(installDirectory))
        {
            string installedHelp = Path.Join(installDirectory, "help");
            if (File.Exists(Path.Join(installedHelp, "index.html")))
            {
                return installedHelp;
            }
        }

        return applicationHelp;
    }
}
