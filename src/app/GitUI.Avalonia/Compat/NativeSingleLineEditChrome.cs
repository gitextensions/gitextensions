using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
///  Paints the native EDIT frame behind the existing single-line TextBox presenter.
/// </summary>
internal sealed class NativeSingleLineEditChrome : Panel
{
    private readonly Border _rim = new() { Name = "NativeFrame" };
    private readonly Border _inner = new() { Name = "NativeInnerRim" };
    private readonly Border _underline = new() { Name = "NativeUnderline", VerticalAlignment = VerticalAlignment.Bottom };
    private TextBox? _owner;

    /// <summary>Initializes the frame without another hit target or content inset.</summary>
    public NativeSingleLineEditChrome()
    {
        IsHitTestVisible = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        PixelStrokeAlignment.AlignFrame(this);
        Children.Add(_rim);
        Children.Add(_inner);
        Children.Add(_underline);
        WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateFrame);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _owner = this.FindAncestorOfType<TextBox>();
        if (_owner is { } owner)
        {
            owner.PropertyChanged += OwnerPropertyChanged;
            UpdateFrame();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner is { } owner)
        {
            owner.PropertyChanged -= OwnerPropertyChanged;
            _owner = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsFocusedProperty || e.Property == IsPointerOverProperty)
        {
            UpdateFrame();
        }
    }

    private void UpdateFrame()
    {
        if (_owner is not { } owner)
        {
            return;
        }

        // The two rim strokes and the accent underline use physical pixels at every scale.
        double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
        _rim.BorderThickness = new Thickness(pixel);

        // FixedSingle uses the native WS_BORDER frame, including when focused.
        bool fixedSingle = owner.Classes.Contains("gitextensions-fixed-single");
        _inner.IsVisible = _underline.IsVisible = !fixedSingle;
        if (fixedSingle)
        {
            _rim.BorderBrush = AvaloniaThemeResources.GetThemeBrush("GitExtensionsNativeFixedSingleBorderBrush");
            return;
        }

        _rim.BorderBrush = AvaloniaThemeResources.GetThemeBrush("GitExtensionsNativeSearchRimBrush");
        _inner.Margin = new Thickness(pixel);
        _inner.BorderThickness = new Thickness(pixel);
        _inner.BorderBrush = AvaloniaThemeResources.GetThemeBrush(owner.IsFocused ? "GitExtensionsNativeSearchInnerRimBrush"
            : owner.IsPointerOver ? "GitExtensionsNativeEditHoverInnerRimBrush" : "GitExtensionsNativeEditInnerRimBrush");
        _underline.Height = owner.IsFocused ? 2 * pixel : pixel;
        _underline.Background = AvaloniaThemeResources.GetThemeBrush(owner.IsFocused
            ? "GitExtensionsNativeSearchFocusedUnderlineBrush" : "GitExtensionsNativeSearchUnderlineBrush");
    }
}
