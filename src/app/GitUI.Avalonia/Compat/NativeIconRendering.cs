using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Point = Avalonia.Point;

namespace GitUI.Compat;

/// <summary>
///  Selects the WinForms destination rectangle for a packaged icon.
/// </summary>
internal enum NativeIconMode
{
    None,
    Standard,
    FileStatus,
    Tab,
}

/// <summary>
///  Keeps icon sampling independent of fractional text and container layout.
/// </summary>
internal static class NativeIconRendering
{
    /// <summary>
    ///  Identifies images drawn in a native icon slot.
    /// </summary>
    public static readonly AttachedProperty<NativeIconMode> ModeProperty =
        AvaloniaProperty.RegisterAttached<Image, NativeIconMode>("Mode", typeof(NativeIconRendering));

    private static readonly ConditionalWeakTable<Image, IconScope> Scopes = new();

    static NativeIconRendering()
    {
        ModeProperty.Changed.AddClassHandler<Image>((image, change) =>
        {
            if (change.GetOldValue<NativeIconMode>() == NativeIconMode.None)
            {
                image.SizeChanged += OnSizeChanged;
            }
            else if (change.GetNewValue<NativeIconMode>() == NativeIconMode.None)
            {
                image.SizeChanged -= OnSizeChanged;
            }

            UpdateSlot(image);
        });
        Image.SourceProperty.Changed.AddClassHandler<Image>((image, _) => UpdateSlot(image));
    }

    /// <summary>
    ///  Gets the icon's native sizing rule.
    /// </summary>
    public static NativeIconMode GetMode(Image image) => image.GetValue(ModeProperty);

    /// <summary>
    ///  Sets the icon's native sizing rule.
    /// </summary>
    public static void SetMode(Image image, NativeIconMode value) => image.SetValue(ModeProperty, value);

    private static void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is Image image)
        {
            UpdateSlot(image);
        }
    }

    private static void UpdateSlot(Image image)
    {
        // Keep previews, resized photos and the split button's deliberately squeezed slots off LayoutUpdated.
        double width = image.Bounds.Width;
        if (width is 16 or 32 && width == image.Bounds.Height
            && GetMode(image) != NativeIconMode.None && image.Source?.Size == image.Bounds.Size)
        {
            Scopes.GetValue(image, static owner => new IconScope(owner));
        }
        else if (Scopes.TryGetValue(image, out IconScope? scope))
        {
            Scopes.Remove(image);
            scope.Dispose();
        }
    }

    private sealed class IconScope : IDisposable
    {
        private readonly Image _image;
        private readonly EdgeMode _edges;
        private readonly BitmapInterpolationMode _interpolation;
        private MatrixTransform? _alignment;
        private IDisposable? _transform;
        private IDisposable? _clip;
        private double _scale;
        private IImage? _source;
        private NativeIconMode _mode;

        public IconScope(Image image)
        {
            _image = image;
            _edges = RenderOptions.GetEdgeMode(image);
            _interpolation = RenderOptions.GetBitmapInterpolationMode(image);

            // Moving a clipped ancestor changes the device origin without changing the icon's size or viewport.
            image.LayoutUpdated += OnLayoutUpdated;
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (TopLevel.GetTopLevel(_image) is not { } root)
            {
                return;
            }

            double scale = root.RenderScaling;
            if (_scale == 1 && scale == 1 && _alignment is null && _image.Source is not AssociatedFileBitmap)
            {
                return;
            }

            NativeIconMode mode = _image.GetVisualParent() is NativeTabHeaderPanel ? NativeIconMode.Tab : GetMode(_image);
            double width = _image.Bounds.Width;
            double pixels = Math.Round(width * scale);
            IImage source = _image.Source is NativeTreeImageListImage.ScaledImage scaled ? scaled.Original : _image.Source!;
            if (mode == NativeIconMode.FileStatus && (pixels != width || source is AssociatedFileBitmap))
            {
                // FileStatusList.Scale draws the scaled icon one pixel wider and taller.
                pixels++;
            }

            if (_scale != scale || _mode != mode || !ReferenceEquals(_source, _image.Source))
            {
                _mode = mode;
                _scale = scale;
                bool repository = _image is NativeTreeImageListControl;
                _source = pixels != width && width == 16 && (repository || mode is NativeIconMode.FileStatus or NativeIconMode.Tab)
                    ? NativeTreeImageListImage.Scale(source, (int)pixels, repository, tab: mode == NativeIconMode.Tab)
                    : source;
                if (!ReferenceEquals(_source, _image.Source))
                {
                    _image.SetCurrentValue(Image.SourceProperty, _source);
                }

                // At 1:1 Skia otherwise blends adjacent texels and antialiases the outer pixel
                // when an odd-sized button centres its even-sized bitmap on a half pixel.
                bool unscaled = scale == 1 || _source is NativeTreeImageListImage.ScaledImage;
                RenderOptions.SetBitmapInterpolationMode(_image, unscaled ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
                _clip?.Dispose();
                _clip = null;
                if (mode == NativeIconMode.Standard && pixels > width && pixels < 2 * width
                    && NativeMenuImage.GetOriginal(_source) is Bitmap bitmap
                    && bitmap.PixelSize == new PixelSize((int)width, (int)width))
                {
                    // The sample phase starts before the native slot. GDI+ blends with transparent
                    // pixels beyond the source, so only one source step contributes to the last sample.
                    double step = width / pixels;
                    double start = (1 - step) / 2;
                    double span = width - ((1 - step) * step);
                    RectangleGeometry clip = new(new Rect(start, start, span, span));
                    _clip = _image.SetValue(Visual.ClipProperty, clip, BindingPriority.Style);
                }

                RenderOptions.SetEdgeMode(_image, unscaled || _clip is not null ? EdgeMode.Aliased : _edges);
                if (scale == 1 && pixels == width)
                {
                    ClearTransform();
                }
            }

            if ((scale == 1 && pixels == width) || _image.GetVisualParent()?.TranslatePoint(_image.Bounds.Position, root) is not Point origin)
            {
                return;
            }

            // GDI+ samples from pixel centres at integer coordinates. Skia places them at n + 1/2.
            double ratio = pixels / width;
            bool atlas = _source is NativeTreeImageListImage.ScaledImage;
            double phase = atlas ? 0 : (1 - ratio) / (2 * scale);
            double inset = (width - (pixels / scale)) / 2;
            double x = PixelStrokeAlignment.GetOffset(origin.X + inset, pixels / scale, scale) + phase;

            // RepoObjectsTree pads the source before scaling its ImageList. Snap the padded top so
            // the original one-pixel inset can still occupy one and a half device pixels.
            double rowPadding = !atlas && _image is NativeTreeImageListControl ? 1 : 0;
            double y = PixelStrokeAlignment.GetOffset(origin.Y + inset - rowPadding, pixels / scale, scale) + phase;
            Matrix matrix = Matrix.CreateScale(ratio / scale, ratio / scale) * Matrix.CreateTranslation(x, y);
            if (_alignment is null)
            {
                _alignment = new MatrixTransform(matrix);
                _transform = _image.SetValue(Visual.RenderTransformProperty, _alignment, BindingPriority.Style);
            }
            else if (_alignment.Matrix != matrix)
            {
                _alignment.Matrix = matrix;
            }
        }

        public void Dispose()
        {
            _image.LayoutUpdated -= OnLayoutUpdated;
            _clip?.Dispose();
            if (_image.Source is NativeTreeImageListImage.ScaledImage scaled)
            {
                _image.SetCurrentValue(Image.SourceProperty, scaled.Original);
            }

            ClearTransform();
            RenderOptions.SetBitmapInterpolationMode(_image, _interpolation);
            RenderOptions.SetEdgeMode(_image, _edges);
        }

        private void ClearTransform()
        {
            _transform?.Dispose();
            _transform = null;
            _alignment = null;
        }
    }
}
