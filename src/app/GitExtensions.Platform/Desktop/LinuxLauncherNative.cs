using System.Diagnostics;
using System.Xml;
using GitExtensions.Platform;
using Tmds.DBus.Protocol;

namespace GitUI.Compat;

internal static class LinuxLauncherNative
{
    internal const string PackageDesktopId = "com.github.gitextensions.GitExtensions.Avalonia";

    internal static string DesktopId => AppPlatform.IsFlatpak
        ? Environment.GetEnvironmentVariable("FLATPAK_ID") ?? PackageDesktopId
        : PackageDesktopId;

    internal static void StartActions(Action<string> invoke, Func<long> lastActivation)
    {
        if (DBusAddress.Session is not { } address)
        {
            return;
        }

        string desktopId = DesktopId;
        _ = Task.Run(async () =>
        {
            try
            {
                // The connection answers for the rest of the process.
                _ = await LinuxLauncherActions.StartAsync(address, desktopId, invoke, lastActivation);
            }
            catch (Exception exception)
            {
                // A session without a bus keeps working without desktop actions.
                Trace.WriteLine(exception.Message, nameof(StartActions));
            }
        });
    }

    internal static string GetRecentlyUsedFile()
    {
        // A Flatpak's own data directory is private, so the host launcher's file is written through the
        // host file system grant.
        string? dataHome = Environment.GetEnvironmentVariable(
            AppPlatform.IsFlatpak ? "HOST_XDG_DATA_HOME" : "XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            dataHome = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return Path.Join(dataHome, "recently-used.xbel");
    }

    internal static string GetOpenCommand()
    {
        if (AppPlatform.IsFlatpak)
        {
            return $"flatpak run {DesktopId} browse %f";
        }

        string? executable = Environment.ProcessPath;
        if (Path.GetFileNameWithoutExtension(executable) == "dotnet")
        {
            // The framework-dependent application is the first argument of the current host.
            return $"\"{executable}\" \"{Environment.GetCommandLineArgs()[0]}\" browse %f";
        }

        return $"\"{executable}\" browse %f";
    }

    internal static int RunDesktopAction(string action)
    {
        bool delivered = false;
        if (DBusAddress.Session is { } address)
        {
            try
            {
#pragma warning disable VSTHRD002
                delivered = LinuxLauncherActions.ForwardAsync(address, DesktopId, action).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception.Message, nameof(RunDesktopAction));
            }
        }

        if (!delivered && action != LinuxLauncherActions.CloseAll)
        {
            ProcessStartInfo start = new(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            {
                // A framework-dependent run names the application assembly before its own arguments.
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            }

            Process.Start(start)?.Dispose();
        }

        return 0;
    }

    internal static void AddToRecent(string path, Func<string> recentlyUsedFile, string desktopId, string openCommand)
    {
        // The repository file holds the working directory; the launcher opens that directory with Browse.
        string? workingDir = RecentRepositoryFile.ReadWorkingDirectory(path);
        if (workingDir is null)
        {
            return;
        }

        try
        {
            RecentlyUsedBookmarks.AddDirectory(recentlyUsedFile(), workingDir, Path.GetFileNameWithoutExtension(path), desktopId, openCommand, DateTime.UtcNow);
        }
        catch (XmlException exception)
        {
            // Another application's damaged file is left as it is.
            Trace.WriteLine(exception.Message, nameof(AddToRecent));
        }
    }
}
