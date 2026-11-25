using Avalonia.Controls;

namespace GitUI;

internal static class ComboBoxExtensions
{
    internal static void AdjustWidthToFitContent(this ComboBox comboBox)
    {
        TextBlock caption = new()
        {
            FontFamily = comboBox.FontFamily,
            FontSize = comboBox.FontSize,
            FontStyle = comboBox.FontStyle,
            FontWeight = comboBox.FontWeight,
        };
        double widestCaption = 0;
        foreach (object? item in comboBox.Items)
        {
            caption.Text = item?.ToString();
            caption.Measure(Avalonia.Size.Infinity);
            widestCaption = Math.Max(widestCaption, caption.DesiredSize.Width);
        }

        // The native ComboBox template uses an 18-DIP arrow column and sets the popup minimum to the control width.
        const int ArrowColumnWidth = 18;
        comboBox.MinWidth = Math.Ceiling(widestCaption) + comboBox.Padding.Left + comboBox.Padding.Right
            + comboBox.BorderThickness.Left + comboBox.BorderThickness.Right + ArrowColumnWidth;
    }
}
