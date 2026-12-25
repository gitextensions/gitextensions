using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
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

        // Resolve the current theme dictionary after Avalonia attaches the adorner.
        this[!StrokeProperty] = new DynamicResourceExtension("GitExtensionsWindowTextBrush");
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double Inset { get; set; } = 3.5;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double totalInset = 2 * Inset;
        if (Stroke is not IBrush stroke || Bounds.Width <= totalInset || Bounds.Height <= totalInset)
        {
            return;
        }

        Rect rectangle = new(Inset, Inset, Bounds.Width - totalInset, Bounds.Height - totalInset);
        Pen pen = new(stroke, 1, DottedLine, PenLineCap.Flat, PenLineJoin.Miter, 10);
        context.DrawRectangle(brush: null, pen, rectangle);
    }
}

/// <summary>Creates a focus adorner through the template contract used by Avalonia controls.</summary>
internal sealed class WinFormsFocusAdornerTemplate : ITemplate<Control>
{
    static WinFormsFocusAdornerTemplate() => WinFormsKeyboardCues.ObserveWindowFocus();

    public double Inset { get; set; } = 3.5;

    public bool IsClipEnabled { get; set; } = true;

    public Control Build()
    {
        WinFormsFocusAdorner adorner = new() { Inset = Inset };
        AdornerLayer.SetIsClipEnabled(adorner, IsClipEnabled);
        return adorner;
    }

    object Avalonia.Styling.ITemplate.Build() => Build();
}

/// <summary>Retains the focus-cue state of each WinForms-shaped window and hosted view.</summary>
internal sealed class WinFormsKeyboardCues : AvaloniaObject
{
    public static readonly AttachedProperty<bool> VisibleProperty =
        AvaloniaProperty.RegisterAttached<WinFormsKeyboardCues, Control, bool>("Visible", inherits: true);

    internal static void ObserveWindowFocus()
    {
        InputElement.GotFocusEvent.AddClassHandler<Window>(ShowForKeyboardFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        InputElement.GotFocusEvent.AddClassHandler<UserControl>(ShowForKeyboardFocus, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public static bool GetVisible(Control control) => control.GetValue(VisibleProperty);

    private static void ShowForKeyboardFocus(Control scope, FocusChangedEventArgs args)
    {
        if (args.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            scope.SetCurrentValue(VisibleProperty, true);
        }
    }
}
