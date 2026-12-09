using GitExtensions.Platform;

namespace GitUI.UserManual;

public static class UserManual
{
    public static string UrlFor(string subFolder, string anchorName)
    {
        return For(subFolder, anchorName).GetUrl();
    }

    private static IProvideUserManual For(string subFolder, string anchorName)
    {
        // or local singlehtml help / TODO: put manual to GitExt setup
        // return new SingleHtmlUserManual(anchorName);
        return AppPlatform.IsLinux
            ? new StandardHtmlUserManual(subFolder, anchorName)
            : For(subFolder, anchorName, SingleHtmlUserManual.Location, useLinuxPortal: false);
    }

    internal static IProvideUserManual For(string subFolder, string anchorName, string location, bool useLinuxPortal)
    {
        // The Linux portal opens local files by descriptor and cannot carry a fragment to the browser.
        SingleHtmlUserManual manual = new(anchorName, location);
        return !useLinuxPortal && File.Exists(manual.IndexPath) ? manual : new StandardHtmlUserManual(subFolder, anchorName);
    }
}
