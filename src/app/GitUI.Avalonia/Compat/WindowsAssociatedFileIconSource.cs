using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

internal sealed class WindowsAssociatedFileIconSource : IAssociatedFileIconSource
{
    public unsafe IImage? Get(string workingDirectory, string relativeFilePath)
    {
        if (WindowsFileIcon.Get(relativeFilePath) is not { } pixels)
        {
            return null;
        }

        const int size = WindowsFileIcon.IconSize;
        fixed (byte* bits = pixels)
        {
            return new WriteableBitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, (nint)bits,
                new PixelSize(size, size), new Vector(96, 96), size * 4);
        }
    }
}
