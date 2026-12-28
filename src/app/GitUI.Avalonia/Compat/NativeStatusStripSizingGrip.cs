using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering;
using Point = Avalonia.Point;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Renders the StatusStrip sizing grip and hands primary presses to the native window manager.
/// </summary>
internal sealed class NativeStatusStripSizingGrip : Control, ICustomHitTest
{
    private const int GripWidth = 12;
    private const int GripHeight = 22;
    private const int CornerOffset = 2;
    private static readonly Cursor SouthEast = new(StandardCursorType.BottomRightCorner);
    private static readonly Cursor SouthWest = new(StandardCursorType.BottomLeftCorner);
    private Window? _window;

    public NativeStatusStripSizingGrip()
    {
        Focusable = false;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        WinFormsTextMeasurer.ObserveRenderScaling(this, InvalidateVisual);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    // The parent mirrors placement. ToolStripRenderer keeps the highlight on the physical top left.
    protected override bool BypassFlowDirectionPolicies => true;

    private bool IsRtl => FlowDirection == FlowDirection.RightToLeft;

    private Rect SizeGripBounds => new(Bounds.Size);

    bool ICustomHitTest.HitTest(Point point) => IsResizeHit(point);

    private bool IsResizeHit(Point point)
    {
        if (_window is not { WindowState: WindowState.Normal, CanResize: true } window || !SizeGripBounds.Contains(point))
        {
            return false;
        }

        // StatusStrip.WndProc checks that its grip is within two device pixels of the root corner.
        Point corner = new(IsRtl ? 0 : Bounds.Width, Bounds.Height);
        if (this.TranslatePoint(corner, window) is not Point position)
        {
            return false;
        }

        double delta = Math.Abs(position.X - (IsRtl ? 0 : window.ClientSize.Width)) + Math.Abs(position.Y - window.ClientSize.Height);
        return delta * window.RenderScaling < 2;
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(GripWidth, Math.Min(GripHeight, availableSize.Height));

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, SizeGripBounds);
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        double radius = DotScale(Bounds.Height, scale) / scale;
        double inset = CornerOffset / scale;
        bool rtl = IsRtl;

        // These shared roles expose the renderer's raw ButtonHighlight and GrayText.
        IBrush highlight = (IBrush)this.FindResource(ActualThemeVariant, "GitExtensionsToolStripSeparatorLightBrush")!;
        IBrush shadow = (IBrush)this.FindResource(ActualThemeVariant, "GitExtensionsNativeGrayTextBrush")!;

        // ToolStripRenderer.OnRenderStatusStripSizingGrip draws three diagonals and one inset corner dot.
        for (int diagonal = 12; diagonal > 0; diagonal -= 4)
        {
            for (int x = diagonal; x >= 0; x -= 4)
            {
                DrawDot(x, diagonal - x);
            }
        }

        DrawDot(1, 1);

        void DrawDot(int x, int y)
        {
            double centerX = rtl ? inset + ((x + 1) * radius) : Bounds.Width - inset - ((x + 1) * radius);
            double centerY = Bounds.Height - inset - ((y + 1) * radius);
            context.DrawEllipse(highlight, null, new Point(centerX - radius, centerY - radius), radius, radius);
            context.DrawEllipse(shadow, null, new Point(centerX + radius, centerY + radius), radius, radius);
        }
    }

    // The source divides physical grip height by the DPI-scaled 20-pixel reference height.
    private static double DotScale(double height, double scale) => Math.Round(height * scale) / Math.Round(20 * scale);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.PropertyChanged += WindowPropertyChanged;
            UpdateGrip();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
        {
            _window.PropertyChanged -= WindowPropertyChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void WindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == Window.CanResizeProperty)
        {
            UpdateGrip();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FlowDirectionProperty)
        {
            UpdateGrip();
            InvalidateVisual();
        }
    }

    private void UpdateGrip()
    {
        if (_window is null)
        {
            return;
        }

        IsVisible = _window.WindowState == WindowState.Normal;
        IsHitTestVisible = IsVisible && _window.CanResize;
        Cursor = IsRtl ? SouthWest : SouthEast;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.Handled && _window is Window window
            && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && IsResizeHit(e.GetPosition(this)))
        {
            window.BeginResizeDrag(IsRtl ? WindowEdge.SouthWest : WindowEdge.SouthEast, e);
            e.Handled = true;
        }
    }
}
