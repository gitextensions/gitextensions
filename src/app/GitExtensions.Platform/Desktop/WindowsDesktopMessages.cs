using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static class WindowsDesktopMessages
{
    private const nint BroadcastWindow = 0xffff;

    internal static uint RegisterMessage(string name) => RegisterWindowMessageW(name);

    internal static void Broadcast(uint message) => PostMessageW(BroadcastWindow, message, 0, 0);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wordParameter, nint longParameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetActiveWindow();
}
