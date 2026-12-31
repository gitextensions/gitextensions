using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace GitUI.Compat;

/// <summary>
///  Draws a WinForms Label image with MiddleLeft alignment in its Designer-sized slot.
/// </summary>
internal sealed class NativeLabelImage : Control
{
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<NativeLabelImage, IImage?>(nameof(Source));

    static NativeLabelImage()
    {
        AffectsRender<NativeLabelImage>(SourceProperty);
    }

    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } image)
        {
            return;
        }

        // ControlDpiExtensions scales button and picture images. Label keeps its bitmap
        // and positions it two physical pixels from the left, truncating the centred top.
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        double top = Math.Floor((Math.Round(Bounds.Height * scale) - image.Size.Height) / 2);
        Rect destination = new(2 / scale, top / scale, image.Size.Width / scale, image.Size.Height / scale);
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None, EdgeMode = EdgeMode.Aliased }))
        {
            context.DrawImage(image, destination);
        }
    }
}
