using System.Drawing;
using System.Runtime.Versioning;
using GitExtensions.Platform.Desktop;
using GitExtensions.Platform.Host;
using GitExtensions.Shims.WinForms;

namespace GitExtensions.Platform;

/// <summary>
///  Reports the operating system and selects the services for the current process.
/// </summary>
public static class AppPlatform
{
    private static Services _services = CreateServices(OperatingSystem.IsLinux() && File.Exists("/.flatpak-info"));

    /// <summary>
    ///  Whether the application is running in Flatpak.
    /// </summary>
    public static bool IsFlatpak => Volatile.Read(ref _services).IsFlatpak;

    /// <summary>
    ///  Whether the application is running on Linux.
    /// </summary>
    [SupportedOSPlatformGuard("linux")]
    public static bool IsLinux => OperatingSystem.IsLinux();

    /// <summary>
    ///  Whether the application is running on macOS.
    /// </summary>
    [SupportedOSPlatformGuard("macos")]
    public static bool IsMacOS => OperatingSystem.IsMacOS();

    /// <summary>
    ///  Whether the application is running on Windows.
    /// </summary>
    [SupportedOSPlatformGuard("windows")]
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>
    ///  Finds, starts and shares files with host programs across the sandbox boundary when there is one.
    /// </summary>
    public static IHostEnvironment Host => Volatile.Read(ref _services).Host;

    /// <summary>
    ///  Snapshots the Windows system highlight, leaving the portable palette to the caller on other desktops.
    /// </summary>
    internal static Color? WindowsHighlight => IsWindows ? Color.FromArgb(SystemColors.Highlight.ToArgb()) : null;

    internal static IDesktopIntegration CreateDesktopIntegration(
        Func<bool>? isLinux,
        IXdgDesktopPortal portal,
        Func<string, OsShellLaunchKind, Task<bool>> launchThroughFramework)
        => (isLinux?.Invoke() ?? NativeDesktopIntegration.OpensFilesByDescriptor) ? portal : new NativeDesktopIntegration(launchThroughFramework);

    /// <summary>
    ///  Whether Windows is at least the requested version.
    /// </summary>
    [SupportedOSPlatformGuard("windows")]
    public static bool IsWindowsVersionAtLeast(int major, int minor = 0, int build = 0, int revision = 0)
        => OperatingSystem.IsWindowsVersionAtLeast(major, minor, build, revision);

    private static Services CreateServices(bool isFlatpak)
        => new(isFlatpak, isFlatpak ? new FlatpakHostEnvironment() : new DirectHostEnvironment());

    internal static TestAccessor GetTestAccessor() => default;

    private sealed record Services(bool IsFlatpak, IHostEnvironment Host);

    internal readonly struct TestAccessor
    {
        public IDisposable Replace(bool isFlatpak, IHostEnvironment? host = null)
        {
            Services replacement = host is null ? CreateServices(isFlatpak) : new(isFlatpak, host);
            return new Restore(Interlocked.Exchange(ref _services, replacement));
        }
    }

    private sealed class Restore(Services previous) : IDisposable
    {
        private Services? _previous = previous;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _previous, null) is { } original)
            {
                Volatile.Write(ref _services, original);
            }
        }
    }
}
