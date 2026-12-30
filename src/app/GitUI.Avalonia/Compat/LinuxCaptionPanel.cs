using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Size = Avalonia.Size;

namespace GitUI.Compat;

internal sealed class LinuxCaptionPanel : Panel
{
    internal const string DefaultButtonLayout = ":minimize,maximize,close";

    public static readonly StyledProperty<string> ButtonLayoutProperty =
        AvaloniaProperty.Register<LinuxCaptionPanel, string>(nameof(ButtonLayout), DefaultButtonLayout);

    private const double ButtonSpacing = 6;
    private const double EdgePadding = 8;

    private WindowDecorationsElementRole[] _leading = [];
    private WindowDecorationsElementRole[] _trailing = ParseButtonLayout(DefaultButtonLayout).Trailing;
    private Window? _window;

    public LinuxCaptionPanel()
    {
        Children.CollectionChanged += (_, _) => UpdateButtonVisibility();
    }

    public string ButtonLayout
    {
        get => GetValue(ButtonLayoutProperty);
        set => SetValue(ButtonLayoutProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.PropertyChanged += WindowPropertyChanged;
        }

        // The template can add the last button before assigning its decoration role.
        UpdateButtonVisibility();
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ButtonLayoutProperty)
        {
            (_leading, _trailing) = ParseButtonLayout(ButtonLayout);
            UpdateButtonVisibility();
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (Control child in Children)
        {
            child.Measure(availableSize);
        }

        return new Size(0, Children.Count == 0 ? 0 : Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control[] leading = FindButtons(_leading);
        Control[] trailing = FindButtons(_trailing);
        double leadingWidth = GetGroupWidth(leading);
        double trailingWidth = GetGroupWidth(trailing);
        double titleInset = EdgePadding + Math.Max(leadingWidth, trailingWidth) + ButtonSpacing;
        Children.OfType<Panel>().FirstOrDefault()?.Arrange(
            new Rect(titleInset, 0, Math.Max(0, finalSize.Width - (2 * titleInset)), finalSize.Height));

        ArrangeButtons(leading, EdgePadding);
        ArrangeButtons(trailing, finalSize.Width - EdgePadding - trailingWidth);
        return finalSize;

        void ArrangeButtons(Control[] buttons, double x)
        {
            foreach (Control button in buttons)
            {
                Size size = button.DesiredSize;
                button.Arrange(new Rect(x, (finalSize.Height - size.Height) / 2, size.Width, size.Height));
                x += size.Width + ButtonSpacing;
            }
        }
    }

    internal static (WindowDecorationsElementRole[] Leading, WindowDecorationsElementRole[] Trailing) ParseButtonLayout(string layout)
    {
        string[] sides = layout.Split(':', 2);
        if (sides.Length == 1)
        {
            sides = DefaultButtonLayout.Split(':', 2);
        }

        WindowDecorationsElementRole[] leading = [.. ParseSide(sides[0]).Distinct()];
        WindowDecorationsElementRole[] trailing = [.. ParseSide(sides[1]).Except(leading)];
        return (leading, trailing);

        static IEnumerable<WindowDecorationsElementRole> ParseSide(string side)
            => side.Split(',', StringSplitOptions.TrimEntries).Select(button => button switch
            {
                "minimize" => WindowDecorationsElementRole.MinimizeButton,
                "maximize" => WindowDecorationsElementRole.MaximizeButton,
                "fullscreen" => WindowDecorationsElementRole.FullScreenButton,
                "close" => WindowDecorationsElementRole.CloseButton,
                _ => WindowDecorationsElementRole.None,
            }).Where(role => role != WindowDecorationsElementRole.None);
    }

    private Control[] FindButtons(WindowDecorationsElementRole[] roles)
        => [.. roles.Select(role => Children.OfType<Button>().FirstOrDefault(
                button => button.IsVisible && WindowDecorationProperties.GetElementRole(button) == role))
            .OfType<Control>()];

    private static double GetGroupWidth(Control[] buttons)
        => buttons.Sum(button => button.DesiredSize.Width) + (Math.Max(0, buttons.Length - 1) * ButtonSpacing);

    private bool IsAllowedByWindow(WindowDecorationsElementRole role)
        => _window is not { } window || role switch
        {
            WindowDecorationsElementRole.MinimizeButton => window.CanMinimize,
            WindowDecorationsElementRole.MaximizeButton => window.CanResize && window.CanMaximize,
            WindowDecorationsElementRole.FullScreenButton => window.CanResize,
            WindowDecorationsElementRole.CloseButton => !window.Classes.Contains(SystemDialogChrome.HiddenCloseClass),
            _ => true,
        };

    private void UpdateButtonVisibility()
    {
        foreach (Button button in Children.OfType<Button>())
        {
            WindowDecorationsElementRole role = WindowDecorationProperties.GetElementRole(button);
            bool visible = (_leading.Contains(role) || _trailing.Contains(role)) && IsAllowedByWindow(role);
            button.Classes.Set("linux-caption-suppressed", !visible);
            if (role == WindowDecorationsElementRole.CloseButton && _window?.Classes.Contains(SystemDialogChrome.DisabledCloseClass) == true)
            {
                button.IsEnabled = false;
            }
        }
    }

    private void WindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Window.CanMinimizeProperty || change.Property == Window.CanMaximizeProperty || change.Property == Window.CanResizeProperty)
        {
            UpdateButtonVisibility();
        }
    }
}
