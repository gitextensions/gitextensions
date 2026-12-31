using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

/// <summary>Copies a native HICON into a premultiplied BGRA bitmap.</summary>
internal static class WindowsIconBitmap
{
    private const uint DiNormal = 0x0003;
    private const uint DibRgbColors = 0;

    internal static byte[]? CopyIcon(IntPtr icon, int size)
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
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr icon);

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
