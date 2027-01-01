using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using GitExtensions.Platform;

namespace GitUI.Compat;

/// <summary>
///  Supplies native caption semantics for dialogs without a title icon.
/// </summary>
internal static class SystemDialogChrome
{
    internal const string DisabledCloseClass = "gitextensions-system-dialog-close-disabled";
    internal const string HiddenCloseClass = "gitextensions-system-dialog-close-hidden";

    private const uint SystemMenu = 0x00080000;
    private const uint DialogModalFrame = 0x00000001;
    private const uint MenuGrayed = 0x00000001;
    private const int CaptionHeight = 4;
    private const int BorderWidth = 5;
    private const int FixedFrameHeight = 8;

    // MessageBox uses the owner's monitor, independently of the modal owner's position.
    internal static void ConfigureMessageBoxPlacement(Window window, Window? owner)
    {
        if (!WindowPositionManager.SupportsProgrammaticPositioning)
        {
            // The compositor places a Wayland transient on its owner's monitor.
            window.WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // CenterScreen supplies the initial monitor/DPI. Once the final layout is available,
        // apply the native monitor placement instead of centering in the work area.
        window.Opened += CenterFrame;

        void CenterFrame(object? sender, EventArgs e)
        {
            window.Opened -= CenterFrame;
            Screen? screen = (owner is null ? null : owner.Screens.ScreenFromWindow(owner))
                ?? window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            if (screen is null)
            {
                return;
            }

            double scale = window.RenderScaling;
            PixelSize clientSize = PixelSize.FromSize(window.ClientSize, scale);
            if (AppPlatform.IsWindows && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: not 0 })
            {
                uint dpi = (uint)Math.Round(96 * scale);
                int caption = GetSystemMetricsForDpi(CaptionHeight, dpi);
                int border = GetSystemMetricsForDpi(BorderWidth, dpi);
                int fixedFrame = GetSystemMetricsForDpi(FixedFrameHeight, dpi);
                if (clientSize.Width > 0 && clientSize.Height > 0 && caption > 0 && border > 0 && fixedFrame > 0)
                {
                    window.Position = GetNativeMessageBoxPosition(screen.Bounds, clientSize, caption, border, fixedFrame);
                    return;
                }
            }

            PixelSize size = PixelSize.FromSize(window.FrameSize ?? window.ClientSize, scale);
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            window.Position = GetCenteredPosition(screen.Bounds, size);
        }
    }

    internal static PixelPoint GetCenteredPosition(PixelRect screen, PixelSize frame)
        => new(screen.X + (Math.Max(0, screen.Width - frame.Width) / 2),
            screen.Y + (Math.Max(0, screen.Height - frame.Height) / 2));

    // Win32 centers the message-box template allocation, before the padded nonclient frame.
    // Its horizontal allocation excludes the system border; the vertical allocation includes
    // the caption and fixed dialog frame. The visible DWM frame is consequently slightly offset.
    internal static PixelPoint GetNativeMessageBoxPosition(PixelRect screen, PixelSize client, int caption, int border, int fixedFrame)
        => new(screen.X + ((Math.Max(0, screen.Width - client.Width + border) + 1) / 2),
            screen.Y + ((Math.Max(0, screen.Height - client.Height - caption - fixedFrame) + 1) / 2));

    internal static void Configure(Window window, bool allowClose, bool hideCloseWhenUnavailable = false, bool canResize = false)
    {
        window.CanResize = canResize;
        window.CanMinimize = false;
        window.CanMaximize = false;

        // The preview keeps the application icon and has no native caption to configure.
        if (Design.IsDesignMode)
        {
            return;
        }

        window.Icon = null;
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
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(nint menu, uint item, uint enable);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawMenuBar(nint window);
}
