using GitExtensions.Shims.WinForms;

namespace GitExtensions.Platform.Desktop;

internal sealed class NativeDesktopIntegration(Func<string, OsShellLaunchKind, Task<bool>> launchThroughFramework) : IDesktopIntegration
{
    public Task<bool> TryLaunchAsync(string target, OsShellLaunchKind kind)
        => kind switch
        {
            OsShellLaunchKind.ShowInDirectory => NativeFileReveal.RevealAsync(target),
            OsShellLaunchKind.OpenDirectory when OperatingSystem.IsWindows() => NativeFileReveal.OpenFolderOnWindowsAsync(target),
            _ => launchThroughFramework(target, kind),
        };
}
