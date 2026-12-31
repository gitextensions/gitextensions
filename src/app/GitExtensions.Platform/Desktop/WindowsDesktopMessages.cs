using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static class WindowsDesktopMessages
{
    private const nint BroadcastWindow = 0xffff;
    internal const string CloseAllMessageName = "Global.GitExtensions.CloseAllInstances";

    internal static uint? GetThumbnailButtonId(uint message, nint wordParameter)
    {
        const uint commandMessage = 0x0111;
        const int thumbnailButtonClicked = 0x1800;
        return message == commandMessage && ((int)((long)wordParameter >> 16) & 0xffff) == thumbnailButtonClicked
            ? (uint)((long)wordParameter & 0xffff)
            : null;
    }

    internal static uint RegisterCloseAll()
        => OperatingSystem.IsWindows() ? RegisterWindowMessageW(CloseAllMessageName) : 0;

    internal static void BroadcastCloseAll(uint message, Action closeLocal)
    {
        if (OperatingSystem.IsWindows())
        {
            PostMessageW(BroadcastWindow, message, 0, 0);
        }
        else
        {
            // Other platforms have no broadcast window message.
            closeLocal();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wordParameter, nint longParameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();
}
