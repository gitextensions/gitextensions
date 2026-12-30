using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Point = Avalonia.Point;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>Draws the one-pixel dotted keyboard-focus rectangle used by WinForms controls.</summary>
internal sealed class WinFormsFocusAdorner : Control
{
    private static readonly DashStyle DottedLine = new([1, 1], 0);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<WinFormsFocusAdorner, IBrush?>(nameof(Stroke));

    private readonly bool _nativeButton;

    static WinFormsFocusAdorner()
    {
        AffectsRender<WinFormsFocusAdorner>(StrokeProperty);
    }

    public WinFormsFocusAdorner()
        : this(nativeButton: false)
    {
    }

    internal WinFormsFocusAdorner(bool nativeButton)
    {
        _nativeButton = nativeButton;
        Focusable = false;
        IsHitTestVisible = false;

        // Resolve the current theme dictionary after Avalonia attaches the adorner.
        this[!StrokeProperty] = new DynamicResourceExtension(nativeButton ? "GitExtensionsNativeButtonFocusCueBrush" : "GitExtensionsWindowTextBrush");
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
        if (_nativeButton && Stroke is { } brush)
        {
            // ControlPaint uses device pixels for both the focus texture and the three-pixel inset.
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            Point origin = PixelStrokeAlignment.GetRenderOrigin(this) * scale;
            double x = Math.Round(origin.X);
            double y = Math.Round(origin.Y);
            Size size = new(Math.Round(origin.X + (Bounds.Width * scale)) - x, Math.Round(origin.Y + (Bounds.Height * scale)) - y);
            using DrawingContext.PushedState pixels = context.PushTransform(
                Matrix.CreateTranslation(x - origin.X, y - origin.Y) * Matrix.CreateScale(1 / scale, 1 / scale));
            DrawButtonFocus(context, brush, size);
            return;
        }

        double totalInset = 2 * Inset;
        if (Stroke is not IBrush stroke || Bounds.Width <= totalInset || Bounds.Height <= totalInset)
        {
            return;
        }

        Rect rectangle = new(Inset, Inset, Bounds.Width - totalInset, Bounds.Height - totalInset);
        Pen pen = new(stroke, 1, DottedLine, PenLineCap.Flat, PenLineJoin.Miter, 10);
        context.DrawRectangle(brush: null, pen, rectangle);
    }

    internal static void DrawButtonFocus(DrawingContext context, IBrush brush, Size size)
    {
        double width = size.Width - 6;
        double height = size.Height - 6;
        double right = size.Width - 4;
        double bottom = size.Height - 4;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // ControlPaint draws a transparent/black two-by-two texture here. Its
        // foreColor argument is ignored; both button adapters produce black dots.
        // Paint native one-pixel dots so Skia dash endpoints cannot blend
        // half dots or shift the alternating phase at the rectangle's corners.
        for (int x = 0; x < width; x++)
        {
            if ((x & 1) == 0)
            {
                context.FillRectangle(brush, new Rect(3 + x, 3, 1, 1));
            }

            if (((x + ((int)height - 1)) & 1) == 0)
            {
                context.FillRectangle(brush, new Rect(3 + x, bottom, 1, 1));
            }
        }

        for (int y = 0; y < height; y++)
        {
            if ((y & 1) == 0)
            {
                context.FillRectangle(brush, new Rect(3, 3 + y, 1, 1));
            }

            if (((y + ((int)width - 1)) & 1) == 0)
            {
                context.FillRectangle(brush, new Rect(right, 3 + y, 1, 1));
            }
        }
    }
}

/// <summary>Creates a focus adorner through the template contract used by Avalonia controls.</summary>
internal sealed class WinFormsFocusAdornerTemplate : ITemplate<Control>
{
    static WinFormsFocusAdornerTemplate() => WinFormsKeyboardCues.ObserveWindowFocus();

    public double Inset { get; set; } = 3.5;

    public bool NativeButton { get; set; }

    public bool IsClipEnabled { get; set; } = true;

    public Control Build()
    {
        WinFormsFocusAdorner adorner = new(NativeButton) { Inset = Inset };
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

    internal static void ObserveDialogActions(Window window)
    {
        window.AddHandler(InputElement.GotFocusEvent, UpdateDefaultButtonCue, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.LostFocusEvent, UpdateDefaultButtonCue, RoutingStrategies.Bubble, handledEventsToo: true);

        static void UpdateDefaultButtonCue(object? sender, FocusChangedEventArgs e)
        {
            if (sender is not Window dialog || e.Source is not Button button
                || (!button.Classes.Contains("gitextensions-dialog-action") && !button.Classes.Contains("gitextensions-native-dialog-action")))
            {
                return;
            }

            // WinForms makes the focused button look default even if the form has no AcceptButton.
            dialog.Classes.Set("gitextensions-secondary-action-focused", e.RoutedEvent == InputElement.GotFocusEvent && !button.IsDefault);
        }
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
