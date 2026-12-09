using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;
using GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Implements portable shell actions through the XDG desktop portal on Linux and the native
///  shell application chooser and Avalonia launcher on other platforms.
/// </summary>
public sealed class AvaloniaOsShell : IOsShell
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly IDesktopIntegration _integration;

    public AvaloniaOsShell(IClassicDesktopStyleApplicationLifetime desktop, IXdgDesktopPortal portal)
        : this(desktop, portal, static () => AppPlatform.IsLinux)
    {
    }

    internal AvaloniaOsShell(
        IClassicDesktopStyleApplicationLifetime desktop,
        IXdgDesktopPortal portal,
        Func<bool> isLinux)
    {
        _desktop = desktop;
        _integration = AppPlatform.CreateDesktopIntegration(isLinux, portal, LaunchThroughFrameworkAsync);
    }

    public bool TryLaunch(string target, OsShellLaunchKind kind)
        => DispatcherPump.Wait(() => TryLaunchAsync(target, kind));

    internal Task<bool> TryLaunchAsync(string target, OsShellLaunchKind kind)
        => _integration.TryLaunchAsync(target, kind);

    private async Task<bool> LaunchThroughFrameworkAsync(string target, OsShellLaunchKind kind)
    {
        TopLevel? topLevel = _desktop.MainWindow;
        if (topLevel is null)
        {
            return false;
        }

        return kind switch
        {
            OsShellLaunchKind.OpenUri => Uri.TryCreate(target, UriKind.Absolute, out Uri? uri)
                && await topLevel.Launcher.LaunchUriAsync(uri),
            OsShellLaunchKind.OpenAs => await NativeApplicationChooser.OpenAsync(topLevel, target),
            _ => await LaunchPathAsync(topLevel, target),
        };
    }

    private static async Task<bool> LaunchPathAsync(TopLevel topLevel, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path);
        IStorageItem? item = Directory.Exists(fullPath)
            ? await topLevel.StorageProvider.TryGetFolderFromPathAsync(fullPath)
            : await topLevel.StorageProvider.TryGetFileFromPathAsync(fullPath);
        return item is not null && await topLevel.Launcher.LaunchFileAsync(item);
    }
}
