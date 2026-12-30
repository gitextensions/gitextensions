using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal enum WindowsStockDialogIcon : uint
{
    Question = 23,
    Warning = 78,
    Information = 79,
    Error = 80,
}

/// <summary>Loads the Windows shell's message-dialog semantic icons at the current native icon size.</summary>
internal static class WindowsSystemDialogIcon
{
    private const uint ShgsiIcon = 0x00000100;

    internal static byte[]? Get(WindowsStockDialogIcon icon, int size)
    {
        StockIconInfo info = new() { Size = (uint)Marshal.SizeOf<StockIconInfo>() };
        int result = SHGetStockIconInfo(icon, ShgsiIcon, ref info);
        if (info.Icon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return result == 0 ? WindowsIconBitmap.CopyIcon(info.Icon, size) : null;
        }
        finally
        {
            WindowsIconBitmap.DestroyIcon(info.Icon);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetStockIconInfo(WindowsStockDialogIcon icon, uint flags, ref StockIconInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public uint Size;
        public IntPtr Icon;
        public int SystemImageIndex;
        public int ResourceIndex;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Path;
    }
}
