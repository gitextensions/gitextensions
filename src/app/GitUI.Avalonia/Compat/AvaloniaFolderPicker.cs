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
        return DispatcherPump.Wait(() =>
        {
            Window? ownerWindow = ModalDialog.ResolveOwner(owner, desktop) ?? desktop.MainWindow;
            return ownerWindow is null
                ? Task.FromResult<string?>(null)
                : PortalPickerGuard.PickPathAsync(ownerWindow, new FolderPickerOpenOptions(), selectedPath, _desktopPortal);
        });
    }
}
