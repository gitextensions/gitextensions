using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using GitExtUtils.GitUI.Theming;
using GitUI.Editor;
using GitUI.Theming;
using Color = System.Drawing.Color;

namespace GitUI.Compat;

internal sealed class CommitMessageValidationRenderer : IBackgroundRenderer
{
    public IReadOnlyList<CommitMessageValidationMarker> Markers { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || textView.Document is null)
        {
            return;
        }

        foreach (CommitMessageValidationMarker marker in Markers)
        {
            if (marker.Length <= 0 || marker.Offset >= textView.Document.TextLength)
            {
                continue;
            }

            Pen pen = new(new SolidColorBrush(marker.Color), 1);
            SimpleSegment segment = new(marker.Offset, Math.Min(marker.Length, textView.Document.TextLength - marker.Offset));
            foreach (Avalonia.Rect rectangle in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                double y = rectangle.Bottom - 1;
                for (double x = rectangle.Left; x < rectangle.Right; x += 4)
                {
                    drawingContext.DrawLine(pen, new Avalonia.Point(x, y), new Avalonia.Point(Math.Min(x + 2, rectangle.Right), y - 2));
                    drawingContext.DrawLine(pen, new Avalonia.Point(Math.Min(x + 2, rectangle.Right), y - 2), new Avalonia.Point(Math.Min(x + 4, rectangle.Right), y));
                }
            }
        }
    }
}

internal sealed class SelectionOccurrenceRenderer : DocumentColorizingTransformer, IBackgroundRenderer
{
    public IReadOnlyList<global::GitUI.TextRange> Markers { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Selection;

    protected override void ColorizeLine(DocumentLine line)
    {
        if (Markers.Count == 0)
        {
            return;
        }

        IBrush foreground = new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(GetHighlightColor().GetTextColor())).ToImmutable();
        foreach (global::GitUI.TextRange marker in Markers)
        {
            if (marker.Offset >= line.EndOffset)
            {
                break;
            }

            int start = Math.Max(line.Offset, marker.Offset);
            int end = Math.Min(line.EndOffset, marker.EndOffset);
            if (start < end)
            {
                ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(foreground));
            }
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || textView.Document is null || Markers.Count == 0)
        {
            return;
        }

        IBrush brush = new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(GetHighlightColor())).ToImmutable();
        foreach (global::GitUI.TextRange marker in Markers)
        {
            foreach (Avalonia.Rect rectangle in BackgroundGeometryBuilder.GetRectsForSegment(textView, marker))
            {
                drawingContext.FillRectangle(brush, rectangle);
            }
        }
    }

    private static Color GetHighlightColor()
        => AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, AppColor.HighlightAllOccurences);
}

/// <summary>
/// An inclusive range of zero-based lines drawn with a background brush.
/// </summary>
internal sealed record HighlightedLines(int StartLine, int EndLine, IBrush Brush);

/// <summary>
/// Draws line highlights behind the text.
/// </summary>
internal sealed class HighlightBackgroundRenderer : IBackgroundRenderer
{
    private readonly List<HighlightedLines> _highlights;

    public HighlightBackgroundRenderer(List<HighlightedLines> highlights)
    {
        _highlights = highlights;
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_highlights.Count == 0 || !textView.VisualLinesValid)
        {
            return;
        }

        foreach (VisualLine visualLine in textView.VisualLines)
        {
            int index = visualLine.FirstDocumentLine.LineNumber - 1;
            HighlightedLines? highlight = _highlights.FirstOrDefault(
                candidate => index >= candidate.StartLine && index <= candidate.EndLine);
            if (highlight is not null)
            {
                drawingContext.FillRectangle(
                    highlight.Brush,
                    new Avalonia.Rect(
                        0,
                        visualLine.VisualTop - textView.ScrollOffset.Y,
                        textView.Bounds.Width,
                        visualLine.Height));
            }
        }
    }
}
