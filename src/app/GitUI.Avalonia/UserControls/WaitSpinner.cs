using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using GitUI.Compat;
using MediaColor = Avalonia.Media.Color;
using MediaPoint = Avalonia.Point;

namespace GitUI.UserControls;

public sealed class WaitSpinner : Control
{
    private readonly int _dotCount = 11;
    private readonly double _dotRadius = 8;
    private readonly double _circleRadius = 18;

    private MediaColor _color;
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<IBrush>? _brushes;
    private readonly (double sin, double cos)[] _angles;

    private bool _isAnimating;
    private int _progress;

    public new bool IsAnimating
    {
        get => _isAnimating;
        set
        {
            _isAnimating = value;

            if (_isAnimating && VisualRoot is not null)
            {
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    public WaitSpinner()
    {
        Focusable = true;
        _angles = GetAngles();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000d / 30d) }; // 30 fps
        _timer.Tick += delegate
        {
            _progress = (_progress + 1) % _dotCount;
            InvalidateVisual();
        };
        IsAnimating = true;

        AttachedToVisualTree += (_, _) =>
        {
            if (IsAnimating)
            {
                _timer.Start();
            }
        };
        DetachedFromVisualTree += (_, _) => _timer.Stop();

        return;

        (double sin, double cos)[] GetAngles()
        {
            double angleDelta = Math.PI * 2.0 / _dotCount;

            (double sin, double cos)[] angles = new (double sin, double cos)[_dotCount];

            double angle = 0.0;

            for (int i = 0; i < _dotCount; i++)
            {
                angles[i] = (
                    sin: Math.Sin(angle),
                    cos: Math.Cos(angle));
                angle += angleDelta;
            }

            return angles;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        // Avalonia resources resolve in the active theme, so retain the ramp only for the current color.
        MediaColor color = ResolveColor();
        if (_brushes is null || _color != color)
        {
            _color = color;
            _brushes = GetBrushes();
        }

        MediaPoint centre = new(Bounds.Width / 2, (Bounds.Height / 2) - 1);
        int p = _progress;
        for (int i = 0; i < _dotCount; i++)
        {
            p %= _dotCount;
            (double sin, double cos) angle = _angles[p];
            context.DrawEllipse(
                _brushes[i],
                null,
                new MediaPoint(
                    centre.X + (_circleRadius * angle.cos),
                    centre.Y + (_circleRadius * angle.sin)),
                _dotRadius / 2,
                _dotRadius / 2);
            p++;
        }

        IReadOnlyList<IBrush> GetBrushes()
        {
            int alphaDelta = (byte.MaxValue / 2) / _dotCount;
            IBrush[] brushes = new IBrush[_dotCount];
            int alpha = 0;
            for (int i = 0; i < _dotCount; i++)
            {
                byte currentAlpha = (byte)Math.Min(byte.MaxValue, alpha);
                brushes[i] = new ImmutableSolidColorBrush(MediaColor.FromArgb(currentAlpha, _color.R, _color.G, _color.B));
                alpha += alphaDelta;
            }

            return brushes;
        }
    }

    private MediaColor ResolveColor()
    {
        if (this.TryFindResource("GitExtensionsKnownColorControlDarkDarkBrush", ActualThemeVariant, out object? value)
            && value is ISolidColorBrush brush)
        {
            return brush.Color;
        }

        return AvaloniaThemeResources.ResolveSystemBrush(System.Drawing.KnownColor.ControlDarkDark).Color;
    }

    // parity-scaffolding: Freezes animation at a deterministic frame for render tests and paired captures.
    internal void SetProgressForCapture(int progress)
    {
        _progress = Math.Abs(progress) % _dotCount;
        InvalidateVisual();
    }

    // parity-scaffolding: Exposes timer progress so focused tests prove the animation starts and stops.
    internal int ProgressForTest => _progress;
}
