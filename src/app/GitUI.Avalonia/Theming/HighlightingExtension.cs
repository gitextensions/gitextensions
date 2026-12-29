using Avalonia.Media;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using DrawingColor = System.Drawing.Color;
using HighlightColor = ICSharpCode.TextEditor.Document.HighlightColor;
using MediaColor = Avalonia.Media.Color;

namespace GitUI.Theming;

internal static class HighlightingExtension
{
    public static HighlightColor Transform(this HighlightColor original)
    {
        DrawingColor originalBackColor = original.BackgroundColor;
        bool hasNoBackground = originalBackColor.IsEmpty || originalBackColor.A == 0;
        DrawingColor backColor = !original.Adaptable || originalBackColor.IsSystemColor || hasNoBackground
            ? originalBackColor
            : ColorHelper.AdaptBackColor(originalBackColor);

        DrawingColor effectiveBackColor = hasNoBackground
            ? AppColor.EditorBackground.GetThemeColor()
            : originalBackColor;
        DrawingColor foreColor = !original.Adaptable || original.Color.IsSystemColor
            ? original.Color
            : original.Color.AdaptForeColor(hasNoBackground ? effectiveBackColor : backColor);

        return new HighlightColor(original, foreColor, backColor);
    }

    // AvaloniaEdit shares frozen syntax definitions. Adapt the resolved run brushes in place.
    public static void TransformRun(this HighlightingColor original, VisualLineElement element, SystemBrushesCache brushes)
    {
        DrawingColor originalBackColor = element.BackgroundBrush is ISolidColorBrush background
            ? ToDrawingColor(background.Color)
            : DrawingColor.Empty;
        bool hasNoBackground = originalBackColor.IsEmpty || originalBackColor.A == 0;

        // AvaloniaEdit represents literal syntax colors with SimpleHighlightingBrush.
        DrawingColor backColor = original.Background is not SimpleHighlightingBrush || hasNoBackground
            ? originalBackColor
            : originalBackColor.AdaptBackColor();
        if (backColor != originalBackColor)
        {
            element.BackgroundBrush = brushes.GetBrush(AvaloniaThemeResources.ToMediaColor(backColor));
        }

        VisualLineElementTextRunProperties properties = element.TextRunProperties;
        if (original.Foreground is SimpleHighlightingBrush && properties.ForegroundBrush is ISolidColorBrush foreground)
        {
            DrawingColor effectiveBackColor = hasNoBackground ? AppColor.EditorBackground.GetThemeColor() : backColor;
            DrawingColor originalForeColor = ToDrawingColor(foreground.Color);
            DrawingColor foreColor = originalForeColor.AdaptForeColor(effectiveBackColor);
            if (foreColor != originalForeColor)
            {
                properties.SetForegroundBrush(brushes.GetBrush(AvaloniaThemeResources.ToMediaColor(foreColor)));
            }
        }
    }

    private static DrawingColor ToDrawingColor(MediaColor color) => DrawingColor.FromArgb(color.A, color.R, color.G, color.B);
}
