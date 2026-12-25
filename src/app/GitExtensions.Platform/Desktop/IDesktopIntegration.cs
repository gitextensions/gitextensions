using GitExtensions.Shims.WinForms;

namespace GitExtensions.Platform.Desktop;

public interface IDesktopIntegration
{
    Task<bool> TryLaunchAsync(string target, OsShellLaunchKind kind);
}
