using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Aligns a native fixed-3D checked list to whole rows within its DPI-scaled anchored slot.
/// </summary>
internal sealed class NativeIntegralListLayout : Decorator
{
    private const int FramePixels = 4;
    private ListBox? _list;

    public NativeIntegralListLayout()
    {
        WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateMetrics);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _list = Child as ListBox;
        if (_list is not null)
        {
            _list.PropertyChanged += ListPropertyChanged;

            // The layout wrapper represents the original list's position in the dialog tab order.
            TabIndex = _list.TabIndex;
            UpdateMetrics();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_list is not null)
        {
            _list.PropertyChanged -= ListPropertyChanged;
            _list = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Child?.Measure(GetListSize(availableSize));
        return Child?.DesiredSize ?? default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(GetListSize(finalSize)));
        return finalSize;
    }

    private Size GetListSize(Size size)
    {
        if (Child is not ListBox list)
        {
            return size;
        }

        double scale = WinFormsTextMeasurer.GetRenderScaling(this);

        // WinForms scales the underlying client size and restores the physical nonclient frame.
        double width = Math.Max(0, Math.Round(size.Width * scale) - (FramePixels * (scale - 1)));
        double height = Math.Max(0, Math.Round(size.Height * scale) - (FramePixels * (scale - 1)));
        int row = GetRowHeight(list, scale);
        height = GetIntegralHeight(height, row, FramePixels);
        return new Size(width / scale, height / scale);
    }

    internal static double GetIntegralHeight(double height, double rowHeight, double frameHeight)
        => (Math.Floor(Math.Max(rowHeight, height - frameHeight) / rowHeight) * rowHeight) + frameHeight;

    // CheckedListBox.ItemHeight is Font.Height plus twice ListBox's scaled one-pixel row border.
    private static int GetRowHeight(ListBox list, double scale)
        => WinFormsGraphicsTextMeasurer.GetFontHeight(list, scale) + (2 * (int)Math.Round(scale, MidpointRounding.AwayFromZero));

    private void ListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TabIndexProperty && _list is not null)
        {
            TabIndex = _list.TabIndex;
        }
        else if (e.Property == TemplatedControl.FontSizeProperty || e.Property == TemplatedControl.FontFamilyProperty
            || e.Property == TemplatedControl.FontStyleProperty || e.Property == TemplatedControl.FontWeightProperty)
        {
            UpdateMetrics();
        }
    }

    private void UpdateMetrics()
    {
        if (_list is null)
        {
            return;
        }

        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        Resources["GitExtensionsNativeIntegralListPixel"] = new Thickness(1 / scale);
        Resources["GitExtensionsNativeIntegralListRowHeight"] = GetRowHeight(_list, scale) / scale;
        InvalidateMeasure();
        InvalidateArrange();
    }
}
