using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace GitUI.Compat;

/// <summary>Draws the one-pixel dotted keyboard-focus rectangle used by WinForms controls.</summary>
internal sealed class WinFormsFocusAdorner : Control
{
    private static readonly DashStyle DottedLine = new([1, 1], 0);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<WinFormsFocusAdorner, IBrush?>(nameof(Stroke));

    static WinFormsFocusAdorner()
    {
        AffectsRender<WinFormsFocusAdorner>(StrokeProperty);
    }

    public WinFormsFocusAdorner()
    {
        Focusable = false;
        IsHitTestVisible = false;
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Stroke is not IBrush stroke || Bounds.Width <= 7 || Bounds.Height <= 7)
        {
            return;
        }

        Rect rectangle = new(3.5, 3.5, Bounds.Width - 7, Bounds.Height - 7);
        Pen pen = new(stroke, 1, DottedLine, PenLineCap.Flat, PenLineJoin.Miter, 10);
        context.DrawRectangle(brush: null, pen, rectangle);
    }
}

/// <summary>Creates a focus adorner through the template contract used by Avalonia controls.</summary>
internal sealed class WinFormsFocusAdornerTemplate : ITemplate<Control>
{
    public Control Build()
    {
        // Resolve the current theme dictionary after Avalonia attaches the adorner.
        return new WinFormsFocusAdorner
        {
            [!WinFormsFocusAdorner.StrokeProperty] = new DynamicResourceExtension("GitExtensionsWindowTextBrush"),
        };
    }

    object Avalonia.Styling.ITemplate.Build() => Build();
}
