#nullable enable

using System.Xml;

namespace ICSharpCode.TextEditor.Document;

/// <summary>
///  The embedded catalog contains background colors only. Preserve any future image reference without allocating GDI objects.
/// </summary>
public sealed class HighlightBackground : HighlightColor
{
    public HighlightBackground(XmlElement element)
        : base(element)
        => ImagePath = element.GetAttribute("image");

    public HighlightBackground(string foreground, string background, bool bold, bool italic)
        : base(foreground, background, bold, italic)
    {
    }

    public string? ImagePath { get; }
}

/// <summary>
///  The source lexer needs only font styles. The rendering framework supplies the actual typeface and size.
/// </summary>
public sealed record Font(bool Bold, bool Italic);

/// <summary>
///  Portable font styles returned by the original HighlightColor and TextWord.
/// </summary>
public sealed class FontContainer
{
    public Font RegularFont { get; } = new(false, false);

    public Font BoldFont { get; } = new(true, false);

    public Font ItalicFont { get; } = new(false, true);

    public Font BoldItalicFont { get; } = new(true, true);
}

/// <summary>
///  A read-through view of the host editor buffer.
/// </summary>
public interface ITextSource
{
    int TextLength { get; }

    char GetCharAt(int offset);

    string GetText(int offset, int length);
}

/// <summary>
///  The parts of the document used by ICSharpCode.TextEditor's unchanged syntax scanner.
/// </summary>
public interface IDocument : ITextSource
{
    int TotalNumberOfLines { get; }

    IReadOnlyList<LineSegment> LineSegmentCollection { get; }

    LineSegment GetLineSegment(int index);

    void RequestUpdate(TextAreaUpdate update);

    void CommitUpdate();
}

/// <summary>
///  One source line and the lexer state after its last character.
/// </summary>
public sealed class LineSegment
{
    public int Offset { get; init; }

    public int Length { get; init; }

    public int LineNumber { get; init; }

    public List<TextWord> Words { get; set; } = [];

    public SpanStack? HighlightSpanStack { get; set; }
}

/// <summary>
///  Keep the original document offsets for lookahead and seed the incremental scanner with the preceding span state.
/// </summary>
public static class LineLexer
{
    public static LineSegment Read(IHighlightingStrategy strategy, ITextSource source, int offset, int length, SpanStack? previous)
    {
        LineSegment line = new() { LineNumber = 1, Offset = offset, Length = length };
        Document doc = new(source, line, previous);

        // Strategies have shared mutable fields while they scan a line.
        lock (strategy)
        {
            strategy.MarkTokens(doc, [line]);
        }

        return line;
    }

    private sealed class Document(ITextSource source, LineSegment line, SpanStack? previous) : IDocument
    {
        public int TextLength => source.TextLength;

        public int TotalNumberOfLines => LineSegmentCollection.Count;

        public IReadOnlyList<LineSegment> LineSegmentCollection { get; } = [new() { HighlightSpanStack = previous }, line];

        public LineSegment GetLineSegment(int index) => LineSegmentCollection[index];

        public char GetCharAt(int offset) => source.GetCharAt(offset);

        public string GetText(int offset, int length) => source.GetText(offset, length);

        // This document has no view. The consumer drives redraw and receives updated words and spans synchronously.
        public void RequestUpdate(TextAreaUpdate update)
        {
        }

        public void CommitUpdate()
        {
        }
    }
}
