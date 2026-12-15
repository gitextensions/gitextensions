using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Theming;
using Color = Avalonia.Media.Color;
using DrawingColor = System.Drawing.Color;
using Point = Avalonia.Point;

namespace GitUI.SpellChecker;

internal sealed class SpellCheckAdorner : Control
{
    internal readonly record struct TextColorRange(TextPos Range, Color Color);

    // Avalonia's out-of-process previewer constructs AXAML controls from a generated assembly.
    public SpellCheckAdorner()
    {
    }

    public TextBox? TextBox { get; set; }

    public List<TextPos> IllFormedLines { get; } = [];

    public List<TextPos> MisspelledWords { get; } = [];

    public List<TextColorRange> ForegroundRanges { get; } = [];

    public bool MarkFirstLineBlank { get; set; }

    internal int RenderedMisspellingCount { get; private set; }

    internal int RenderedForegroundRangeCount { get; private set; }

    internal Color IllFormedMarkColor
        => AvaloniaThemeResources.ToMediaColor(
            DrawingColor.FromArgb(120, 255, 255, 0).AdaptBackColor());

    internal Color SpellingWaveColor
    {
        get
        {
            DrawingColor background = TextBox?.Background is ISolidColorBrush brush
                ? DrawingColor.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B)
                : AvaloniaThemeResources.ResolveAppColor(ThemeModule.Settings, AppColor.EditorBackground);
            return AvaloniaThemeResources.ToMediaColor(DrawingColor.Red.AdaptForeColor(background));
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        RenderedMisspellingCount = 0;
        RenderedForegroundRangeCount = 0;

        if (!TryGetTextLayout(out TextPresenter? presenter, out TextLayout? layout, out Point origin))
        {
            return;
        }

        using (context.PushClip(new Rect(Bounds.Size)))
        {
            IBrush markBrush = new SolidColorBrush(IllFormedMarkColor);
            foreach (TextPos range in IllFormedLines)
            {
                DrawRange(context, layout, origin, range, markBrush, drawWave: false);
            }

            if (MarkFirstLineBlank)
            {
                Rect firstPosition = layout.HitTestTextPosition(0);
                context.DrawRectangle(markBrush, null, new Rect(origin.X, origin.Y, Bounds.Width - origin.X, firstPosition.Height));
            }

            DrawForegroundRanges(context, presenter, layout, origin);

            IPen spellingPen = new Pen(new SolidColorBrush(SpellingWaveColor), 1);
            foreach (TextPos range in MisspelledWords)
            {
                DrawRange(context, layout, origin, range, spellingPen.Brush!, drawWave: true);
                RenderedMisspellingCount++;
            }
        }
    }

    // The plain TextBox has no rich-text spans. Keep unchanged lines aligned while the owner reformats edited lines.
    internal void UpdateForegroundRanges(string previous, string current)
    {
        if (ForegroundRanges.Count == 0)
        {
            return;
        }

        string[] oldLines = previous.Split('\n');
        string[] newLines = current.Split('\n');
        TextColorRange[] ranges = [.. ForegroundRanges.OrderBy(item => item.Range.Start)];
        ForegroundRanges.Clear();
        int line = 0;
        int oldStart = 0;
        int newStart = 0;
        foreach (TextColorRange item in ranges)
        {
            while (line < oldLines.Length && line < newLines.Length && oldStart + oldLines[line].Length < item.Range.Start)
            {
                oldStart += oldLines[line].Length + 1;
                newStart += newLines[line].Length + 1;
                line++;
            }

            if (line >= oldLines.Length || line >= newLines.Length)
            {
                break;
            }

            if (oldLines[line].AsSpan().TrimEnd('\r').Equals(newLines[line].AsSpan().TrimEnd('\r'), StringComparison.OrdinalIgnoreCase))
            {
                int delta = newStart - oldStart;
                ForegroundRanges.Add(new TextColorRange(new TextPos(item.Range.Start + delta, item.Range.End + delta), item.Color));
            }
        }
    }

    private void DrawForegroundRanges(DrawingContext context, TextPresenter presenter, TextLayout layout, Point origin)
    {
        TextBox? textBox = TextBox;
        string text = textBox?.Text ?? string.Empty;
        if (textBox is null || text.Length == 0 || ForegroundRanges.Count == 0)
        {
            return;
        }

        FormattedText formattedText = new(
            text,
            CultureInfo.CurrentCulture,
            textBox.FlowDirection,
            new Typeface(textBox.FontFamily, textBox.FontStyle, textBox.FontWeight, textBox.FontStretch),
            textBox.FontSize,
            Brushes.Transparent)
        {
            MaxTextWidth = textBox.TextWrapping == TextWrapping.NoWrap
                ? double.PositiveInfinity
                : Math.Max(0, presenter.Bounds.Width),
            LineHeight = layout.LineHeight,
            TextAlignment = textBox.TextAlignment,
        };
        foreach (TextColorRange range in ForegroundRanges)
        {
            int start = Math.Clamp(range.Range.Start, 0, text.Length);
            int length = Math.Clamp(range.Range.End - range.Range.Start, 0, text.Length - start);
            if (length > 0)
            {
                formattedText.SetForegroundBrush(new SolidColorBrush(range.Color), start, length);
                RenderedForegroundRangeCount++;
            }
        }

        context.DrawText(formattedText, origin);
    }

    public int GetTextIndex(Point textBoxPoint)
    {
        TextBox? textBox = TextBox;
        if (textBox is null
            || !TryGetTextLayout(out TextPresenter? presenter, out TextLayout? layout, out _)
            || presenter.TranslatePoint(new Point(), textBox) is not Point presenterOrigin)
        {
            return TextBox?.CaretIndex ?? 0;
        }

        Point point = new(textBoxPoint.X - presenterOrigin.X, textBoxPoint.Y - presenterOrigin.Y);
        return Math.Clamp(layout.HitTestPoint(point).TextPosition, 0, TextBox?.Text?.Length ?? 0);
    }

    public Point GetTextPosition(int textIndex)
    {
        if (!TryGetTextLayout(out _, out TextLayout? layout, out Point origin))
        {
            return new Point(2, TextBox?.FontSize ?? 12);
        }

        Rect character = layout.HitTestTextPosition(Math.Clamp(textIndex, 0, TextBox?.Text?.Length ?? 0));
        return new Point(origin.X + character.X + 2, origin.Y + character.Bottom);
    }

    private static void DrawRange(
        DrawingContext context,
        TextLayout layout,
        Point origin,
        TextPos range,
        IBrush brush,
        bool drawWave)
    {
        int start = Math.Clamp(range.Start, 0, layout.TextLines.Sum(line => line.Length));
        int end = Math.Clamp(range.End, start, layout.TextLines.Sum(line => line.Length));
        if (start == end)
        {
            return;
        }

        foreach (TextLine line in layout.TextLines)
        {
            int lineStart = line.FirstTextSourceIndex;
            int lineEnd = lineStart + line.Length;
            int segmentStart = Math.Max(start, lineStart);
            int segmentEnd = Math.Min(end, lineEnd);
            if (segmentStart >= segmentEnd)
            {
                continue;
            }

            Rect startRect = layout.HitTestTextPosition(segmentStart);
            double endX = segmentEnd >= lineEnd
                ? line.WidthIncludingTrailingWhitespace
                : layout.HitTestTextPosition(segmentEnd).X;

            DrawSegment(
                context,
                origin.X + startRect.X,
                origin.X + endX,
                origin.Y + startRect.Bottom,
                startRect.Height,
                brush,
                drawWave);
        }
    }

    private static void DrawSegment(
        DrawingContext context,
        double start,
        double end,
        double baseline,
        double lineHeight,
        IBrush brush,
        bool drawWave)
    {
        if (end <= start)
        {
            return;
        }

        if (!drawWave)
        {
            context.DrawRectangle(brush, null, new Rect(start, baseline - lineHeight, end - start, lineHeight));
            return;
        }

        IPen pen = new Pen(brush, 1);
        double x = start;
        bool down = false;
        while (x < end)
        {
            double next = Math.Min(x + 2, end);
            context.DrawLine(pen, new Point(x, baseline + (down ? 1 : -1)), new Point(next, baseline + (down ? -1 : 1)));
            down = !down;
            x = next;
        }
    }

    private bool TryGetTextLayout(
        [NotNullWhen(true)] out TextPresenter? presenter,
        [NotNullWhen(true)] out TextLayout? layout,
        out Point origin)
    {
        presenter = TextBox?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        layout = presenter?.TextLayout;
        Point? translated = presenter?.TranslatePoint(new Point(), this);
        origin = translated ?? default;
        return presenter is not null && layout is not null && translated is not null;
    }
}
