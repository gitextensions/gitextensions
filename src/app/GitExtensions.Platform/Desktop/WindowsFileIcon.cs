using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static class WindowsFileIcon
{
    private const uint FileAttributeNormal = 0x00000080;
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiLargeIcon = 0;
    private const uint ShgfiUseFileAttributes = 0x00000010;
    private const int SmCxIcon = 11;

    // SHGetFileInfo sizes SHGFI_LARGEICON against SM_CXICON unless SHGFI_SHELLICONSIZE is requested.
    internal static int GetLargeIconSize() => GetSystemMetrics(SmCxIcon);

    internal static byte[]? Get(string relativeFilePath, int size)
    {
        ShFileInfo fileInfo = default;
        nuint result = SHGetFileInfo(
            relativeFilePath,
            FileAttributeNormal,
            ref fileInfo,
            (uint)Marshal.SizeOf<ShFileInfo>(),
            ShgfiIcon | ShgfiLargeIcon | ShgfiUseFileAttributes);
        if (fileInfo.Icon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return result == 0 ? null : WindowsIconBitmap.CopyIcon(fileInfo.Icon, size);
        }
        finally
        {
            WindowsIconBitmap.DestroyIcon(fileInfo.Icon);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nuint SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }
}
