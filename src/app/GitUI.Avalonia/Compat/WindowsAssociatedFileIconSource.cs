using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

internal sealed class WindowsAssociatedFileIconSource : IAssociatedFileIconSource
{
    public IImage? Get(string workingDirectory, string relativeFilePath)
    {
        int size = WindowsFileIcon.GetLargeIconSize();
        return size > 0 && WindowsFileIcon.Get(relativeFilePath, size) is { } pixels
            ? new AssociatedFileBitmap(size, pixels)
            : null;
    }
}

// Script icons use the normal 16px bitmap. FileStatusList.Scale needs the shell's full
// associated icon to sample once into its actual device rectangle, including at 96 DPI.
internal sealed class AssociatedFileBitmap : WriteableBitmap
{
    private readonly int _width;
    private readonly byte[] _pixels;

    internal AssociatedFileBitmap(int width, byte[] pixels)
        : base(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul)
    {
        _width = width;
        _pixels = pixels;
        ScaleTo(this);
    }

    internal unsafe void ScaleTo(WriteableBitmap destination)
    {
        // GDI+ samples at integer coordinates. Skia's low quality downsampling quantizes
        // the weights and medium quality blends mip levels before reaching the row size.
        using ILockedFramebuffer target = destination.Lock();
        int size = target.Size.Width;
        int divisor = size * size;
        for (int y = 0; y < size; y++)
        {
            byte* row = (byte*)target.Address + (y * target.RowBytes);
            int y0 = Math.DivRem(y * _width, size, out int fy);
            int y1 = Math.Min(y0 + 1, _width - 1);
            for (int x = 0; x < size; x++)
            {
                int x0 = Math.DivRem(x * _width, size, out int fx);
                int x1 = Math.Min(x0 + 1, _width - 1);
                for (int channel = 0; channel < 4; channel++)
                {
                    int top = (Sample(x0, y0, channel) * (size - fx)) + (Sample(x1, y0, channel) * fx);
                    int bottom = (Sample(x0, y1, channel) * (size - fx)) + (Sample(x1, y1, channel) * fx);
                    row[(4 * x) + channel] = (byte)(((top * (size - fy)) + (bottom * fy) + (divisor / 2)) / divisor);
                }
            }
        }

        int Sample(int x, int y, int channel) => _pixels[(((y * _width) + x) * 4) + channel];
    }
}
