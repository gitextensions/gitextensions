using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Implements the shim <see cref="IFolderPicker"/> over the Avalonia storage provider
///  (which uses the XDG desktop portal on Linux).
/// </summary>
public sealed class AvaloniaFolderPicker(IClassicDesktopStyleApplicationLifetime desktop) : IFolderPicker
{
    private readonly IXdgDesktopPortal _desktopPortal = new XdgDesktopPortal();

    // parity-scaffolding: Retains the actual folder owner while substituting the portal reply in headless tests.
    internal AvaloniaFolderPicker(IClassicDesktopStyleApplicationLifetime desktop, IXdgDesktopPortal desktopPortal)
        : this(desktop)
    {
        _desktopPortal = desktopPortal;
    }

    public string? PickFolder(IWin32Window? owner, string? selectedPath)
    {
        return DispatcherPump.Wait(PickAsync);

        async Task<string?> PickAsync()
        {
            if (!await PortalPickerGuard.IsAvailableAsync(_desktopPortal))
            {
                return null;
            }

            TopLevel? ownerWindow = owner as TopLevel
                ?? (owner is Visual visual ? TopLevel.GetTopLevel(visual) : null);
            if ((ownerWindow ?? desktop.MainWindow)?.StorageProvider is not { } storageProvider)
            {
                return null;
            }

            FolderPickerOpenOptions options = new() { AllowMultiple = false };
            if (selectedPath is not null)
            {
                options.SuggestedStartLocation = await storageProvider.TryGetFolderFromPathAsync(selectedPath);
            }

            IReadOnlyList<IStorageFolder> folders = await PortalPickerGuard.OpenFolderPickerAsync(
                storageProvider, options, _desktopPortal, OperatingSystem.IsLinux);
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }
    }
}
