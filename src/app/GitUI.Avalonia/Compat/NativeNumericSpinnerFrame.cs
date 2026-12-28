using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Point = Avalonia.Point;

namespace GitUI.Compat;

/// <summary>
///  Lays out the two UpDownBase buttons in device pixels while retaining ButtonSpinner input handling.
/// </summary>
internal sealed class NativeNumericSpinnerFrame : Border
{
    private NumericUpDown? _number;

    public NativeNumericSpinnerFrame()
    {
        PixelStrokeAlignment.AlignFrame(this);
        WinFormsTextMeasurer.ObserveRenderScaling(this, UpdateMetrics);
        ActualThemeVariantChanged += (_, _) => UpdateMetrics();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _number = this.FindAncestorOfType<NumericUpDown>();
        if (_number is not null)
        {
            _number.PropertyChanged += NumberPropertyChanged;
            UpdateMetrics();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_number is not null)
        {
            _number.PropertyChanged -= NumberPropertyChanged;
            _number = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdateHover(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(null);
    }

    private void UpdateHover(PointerEventArgs? e)
    {
        if (Child is Grid grid)
        {
            // ButtonSpinner disables the invalid direction at a range limit. UpDownBase still highlights it.
            Point? position = e?.GetPosition(grid);
            foreach (RepeatButton arrow in grid.Children.OfType<RepeatButton>())
            {
                arrow.Classes.Set("gitextensions-limit-hover", !arrow.IsEnabled && position is Point point && arrow.Bounds.Contains(point));
            }
        }
    }

    private void NumberPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TemplatedControl.FontSizeProperty || e.Property == TemplatedControl.FontFamilyProperty
            || e.Property == TemplatedControl.FontWeightProperty || e.Property == TemplatedControl.FontStyleProperty)
        {
            UpdateMetrics();
        }
    }

    private void UpdateMetrics()
    {
        if (_number is null || Child is not Grid grid)
        {
            return;
        }

        // UpDownBase.PreferredHeight adds four system border pixels and three edit pixels to Font.Height.
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        int height = WinFormsGraphicsTextMeasurer.GetFontHeight(_number, scale) + 4 + 3;
        int button = (height - 2) / 2;
        double pixel = 1 / scale;
        Height = height * pixel;
        BorderThickness = new Thickness(pixel);

        // The preferred height belongs to the control, so a tight layout slot cannot shrink its
        // bounds below the painted frame, as TextBox keeps its minimum height.
        _number.SetCurrentValue(Layoutable.MinHeightProperty, Height);

        // UpDownButtons paints two equal halves. An odd leftover pixel belongs to the edit.
        grid.RowDefinitions[0].Height = grid.RowDefinitions[1].Height = new GridLength(button * pixel);
        if (TemplatedParent is ButtonSpinner { Content: TextBox edit })
        {
            // The Fluent edit overlaps the spinner by a DIP. UpDownBase insets the edit inside its frame.
            edit.Margin = new Thickness(pixel, pixel, pixel, height % 2 == 0 ? pixel : 0);
        }

        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        int side = Math.Max(2, (int)(Math.Min(Math.Round(16 * scale), button) * 0.6) / 2 * 2);
        foreach (RepeatButton arrow in grid.Children.OfType<RepeatButton>())
        {
            // The light renderer leaves a system-control gutter outside the two joined faces.
            bool increase = Grid.GetRow(arrow) == 0;
            arrow.Padding = dark ? default : new Thickness(pixel, increase ? pixel : 0, pixel, increase ? 0 : pixel);
            arrow.BorderThickness = BorderThickness;
            arrow.Resources["GitExtensionsSpinnerSeparatorHeight"] = increase && !dark ? pixel : 0;
            if (arrow.Content is PathIcon icon)
            {
                icon.Width = dark ? side * pixel : 7;
                icon.Height = dark ? side * pixel : 4;
            }
        }
    }
}
