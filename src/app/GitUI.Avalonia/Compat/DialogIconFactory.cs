using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;
using GitUI.Properties;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

internal static class DialogIconFactory
{
    public static Control? Create(WinFormsShims.MessageBoxIcon icon)
    {
        (WindowsStockDialogIcon Stock, Control? Fallback) choice = icon switch
        {
            WinFormsShims.MessageBoxIcon.Error => (WindowsStockDialogIcon.Error, CreateImage(Images.StatusBadgeError)),
            WinFormsShims.MessageBoxIcon.Question => (WindowsStockDialogIcon.Question, CreateQuestion()),
            WinFormsShims.MessageBoxIcon.Warning => (WindowsStockDialogIcon.Warning, CreateImage(Images.Warning)),
            WinFormsShims.MessageBoxIcon.Information => (WindowsStockDialogIcon.Information, CreateImage(Images.Information)),
            _ => (default, null),
        };

        // MessageBox uses the system semantic pictogram, while TaskDialog retains the packaged page icon mapping.
        return choice.Fallback is not null && AppPlatform.IsWindows
            ? new NativeSystemMessageIcon(choice.Stock, choice.Fallback)
            : choice.Fallback;
    }

    public static Control? Create(TaskDialogIcon icon)
        => icon switch
        {
            TaskDialogIcon.Information => CreateImage(Images.Information),
            TaskDialogIcon.Warning => CreateImage(Images.Warning),
            TaskDialogIcon.Error => CreateImage(Images.StatusBadgeError),
            _ => null,
        };

    private static Image CreateImage(Bitmap bitmap)
        => new()
        {
            Source = bitmap,
            Width = 32,
            Height = 32,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Top,
        };

    private static Border CreateQuestion()
        => new()
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = Brushes.RoyalBlue,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = "?",
                Foreground = Brushes.White,
                FontSize = 22,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    private sealed class NativeSystemMessageIcon : Decorator
    {
        private readonly WindowsStockDialogIcon _stock;
        private readonly Control _fallback;
        private WriteableBitmap? _bitmap;
        private int _pixelSize;

        public NativeSystemMessageIcon(WindowsStockDialogIcon stock, Control fallback)
        {
            _stock = stock;
            _fallback = fallback;
            Width = Height = 32;
            VerticalAlignment = VerticalAlignment.Top;
            Child = fallback;
            WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateIcon);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            Child = _fallback;
            _bitmap?.Dispose();
            _bitmap = null;
            _pixelSize = 0;
        }

        private void UpdateIcon()
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            int size = (int)Math.Round(32 * scale);
            if (_pixelSize == size)
            {
                return;
            }

            _pixelSize = size;
            WriteableBitmap? previous = _bitmap;
            _bitmap = null;
            if (WindowsSystemDialogIcon.Get(_stock, size) is { } pixels)
            {
                // The shell supplies device pixels; the Image's 32-DIP slot provides the only scale conversion.
                _bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (ILockedFramebuffer target = _bitmap.Lock())
                {
                    int stride = size * 4;
                    for (int row = 0; row < size; row++)
                    {
                        Marshal.Copy(pixels, row * stride, target.Address + (row * target.RowBytes), stride);
                    }
                }
            }

            Child = _bitmap is null ? _fallback : CreateImage(_bitmap);
            previous?.Dispose();
        }
    }
}
