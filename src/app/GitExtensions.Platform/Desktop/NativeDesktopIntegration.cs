using GitExtensions.Shims.WinForms;

namespace GitExtensions.Platform.Desktop;

internal sealed class NativeDesktopIntegration(Func<string, OsShellLaunchKind, Task<bool>> launchThroughFramework) : IDesktopIntegration
{
    // A local file descriptor cannot carry a manual section fragment.
    internal static bool OpensFilesByDescriptor => AppPlatform.IsLinux;

    public Task<bool> TryLaunchAsync(string target, OsShellLaunchKind kind)
        => kind switch
        {
            OsShellLaunchKind.ShowInDirectory => NativeFileReveal.RevealAsync(target),
            OsShellLaunchKind.OpenDirectory when OperatingSystem.IsWindows() => NativeFileReveal.OpenFolderOnWindowsAsync(target),
            _ => launchThroughFramework(target, kind),
        };
}
