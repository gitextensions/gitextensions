using System.Runtime.InteropServices;
using Avalonia.Controls;
using GitExtensions.Platform;

namespace GitUI.Compat;

/// <summary>
///  Supplies the modal caption semantics of the native message and task dialogs.
/// </summary>
internal static class SystemDialogChrome
{
    internal const string DisabledCloseClass = "gitextensions-system-dialog-close-disabled";
    internal const string HiddenCloseClass = "gitextensions-system-dialog-close-hidden";

    private const uint SystemMenu = 0x00080000;
    private const uint DialogModalFrame = 0x00000001;
    private const uint MenuGrayed = 0x00000001;

    internal static void Configure(Window window, bool allowClose, bool hideCloseWhenUnavailable = false)
    {
        window.CanResize = false;
        window.CanMinimize = false;
        window.CanMaximize = false;

        if (!allowClose)
        {
            window.Classes.Add(hideCloseWhenUnavailable ? HiddenCloseClass : DisabledCloseClass);
            window.Closing += (_, e) =>
            {
                if (e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic)
                {
                    e.Cancel = true;
                }
            };
        }

        // Avalonia offers a modal frame style hook on Windows, but no caption Close property.
        if (!AppPlatform.IsWindows || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" })
        {
            return;
        }

        Win32Properties.AddWindowStylesCallback(window, (style, extendedStyle) =>
            (!allowClose && hideCloseWhenUnavailable ? style & ~SystemMenu : style, extendedStyle | DialogModalFrame));
        if (!allowClose && !hideCloseWhenUnavailable)
        {
            window.Opened += (_, _) =>
            {
                if (window.TryGetPlatformHandle() is { Handle: not 0 } handle)
                {
                    nint menu = GetSystemMenu(handle.Handle, false);
                    if (menu != 0)
                    {
                        EnableMenuItem(menu, WindowsCloseRequests.CloseCommand, MenuGrayed);
                        DrawMenuBar(handle.Handle);
                    }
                }
            };
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetSystemMenu(nint window, [MarshalAs(UnmanagedType.Bool)] bool revert);

    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(nint menu, uint item, uint enable);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawMenuBar(nint window);
}
