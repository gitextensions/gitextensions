using GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

public interface IDesktopIntegration
{
    Task<bool> TryLaunchAsync(string target, OsShellLaunchKind kind);
}
