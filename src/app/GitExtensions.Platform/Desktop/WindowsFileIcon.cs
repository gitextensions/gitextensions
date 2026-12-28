using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static class WindowsFileIcon
{
    private const uint DiNormal = 0x0003;
    private const uint DibRgbColors = 0;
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
            return result == 0 ? null : CopyIcon(fileInfo.Icon, size);
        }
        finally
        {
            DestroyIcon(fileInfo.Icon);
        }
    }

    private static byte[]? CopyIcon(IntPtr icon, int size)
    {
        BitmapInfo bitmapInfo = new()
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = size,
                Height = -size,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
                SizeImage = size * size * 4,
            },
        };
        IntPtr bits;
        IntPtr bitmap = CreateDIBSection(IntPtr.Zero, ref bitmapInfo, DibRgbColors, out bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero)
        {
            return null;
        }

        IntPtr deviceContext = bits == IntPtr.Zero ? IntPtr.Zero : CreateCompatibleDC(IntPtr.Zero);
        if (deviceContext == IntPtr.Zero)
        {
            DeleteObject(bitmap);
            return null;
        }

        IntPtr previous = SelectObject(deviceContext, bitmap);
        try
        {
            if (previous == IntPtr.Zero)
            {
                return null;
            }

            byte[] pixels = new byte[size * size * 4];
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            if (!DrawIconEx(deviceContext, 0, 0, icon, size, size, 0, IntPtr.Zero, DiNormal))
            {
                return null;
            }

            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                SelectObject(deviceContext, previous);
            }

            DeleteDC(deviceContext);
            DeleteObject(bitmap);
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(
        IntPtr deviceContext,
        int x,
        int y,
        IntPtr icon,
        int width,
        int height,
        uint step,
        IntPtr flickerFreeBrush,
        uint flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr deviceContext,
        ref BitmapInfo bitmapInfo,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr value);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public int SizeImage;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }
}
