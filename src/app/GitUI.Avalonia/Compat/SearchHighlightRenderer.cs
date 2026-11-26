using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace GitUI.Compat;

internal sealed class SearchHighlightRenderer(
    TextEditor editor,
    TextDocument? document,
    IReadOnlyList<TextRange> markers) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || !ReferenceEquals(document, textView.Document))
        {
            return;
        }

        foreach (TextRange marker in markers)
        {
            foreach (Rect rectangle in BackgroundGeometryBuilder.GetRectsForSegment(textView, marker))
            {
                drawingContext.FillRectangle(editor.SearchResultsBrush, rectangle);
            }
        }
    }
}
