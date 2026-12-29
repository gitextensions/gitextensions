using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Legacy = ICSharpCode.TextEditor.Document;

namespace GitUI.Compat;

/// <summary>
///  Adapt ICSharpCode.TextEditor tokens to AvaloniaEdit's normal line and span services.
/// </summary>
internal sealed class SourceHighlighter : IHighlighter, Legacy.ITextSource
{
    private readonly TextDocument _document;
    private readonly Legacy.IHighlightingStrategy _strategy;
    private readonly Dictionary<Legacy.HighlightColor, HighlightingColor> _colors = [];

    // The entry at zero is the state before the document. Cache only open grammar spans, never words or text.
    private readonly List<Legacy.SpanStack?> _states = [null];

    public SourceHighlighter(
        TextDocument document,
        Legacy.IHighlightingStrategy strategy)
    {
        _document = document;
        _strategy = strategy;
        _document.Changed += DocumentChanged;
    }

    public event HighlightingStateChangedEventHandler? HighlightingStateChanged;

    public HighlightingColor DefaultTextColor => GetNamedColor("Default");

    public IDocument Document => _document;

    int Legacy.ITextSource.TextLength => _document.TextLength;

    public void BeginHighlighting() => _colors.Clear();

    public void Dispose() => _document.Changed -= DocumentChanged;

    public void EndHighlighting() => _colors.Clear();

    public IEnumerable<HighlightingColor> GetColorStack(int lineNumber)
    {
        UpdateHighlightingState(lineNumber);
        return _states[lineNumber]?.Select(span => ColorOf(span.Color)) ?? [];
    }

    public HighlightingColor GetNamedColor(string name) => ColorOf(_strategy.GetColorFor(name));

    public HighlightedLine HighlightLine(int lineNumber)
    {
        UpdateHighlightingState(lineNumber - 1);
        DocumentLine line = _document.GetLineByNumber(lineNumber);
        Legacy.LineSegment segment = Scan(line);
        HighlightedLine result = new(_document, line);
        int offset = line.Offset;
        foreach (Legacy.TextWord word in segment.Words)
        {
            // Spaces and tabs share singleton tokens with no offset.
            if (word.SyntaxColor is { } color)
            {
                result.Sections.Add(new HighlightedSection
                {
                    Offset = offset,
                    Length = word.Length,
                    Color = ColorOf(color)
                });
            }

            offset += word.Length;
        }

        return result;
    }

    public void UpdateHighlightingState(int lineNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(lineNumber);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lineNumber, _document.LineCount);
        while (_states.Count <= lineNumber)
        {
            Scan(_document.GetLineByNumber(_states.Count));
        }
    }

    char Legacy.ITextSource.GetCharAt(int offset) => _document.GetCharAt(offset);

    string Legacy.ITextSource.GetText(int offset, int length) => _document.GetText(offset, length);

    private HighlightingColor ColorOf(Legacy.HighlightColor color)
    {
        if (!_colors.TryGetValue(color, out HighlightingColor? resolved))
        {
            resolved = SourceHighlightingDefinition.ToHighlightingColor(color);
            _colors.Add(color, resolved);
        }

        return resolved;
    }

    private void DocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        int first = _document.GetLineByOffset(e.Offset).LineNumber;
        if (first < _states.Count)
        {
            int last = Math.Min(_document.LineCount, _states.Count - 1);
            _states.RemoveRange(first, _states.Count - first);
            HighlightingStateChanged?.Invoke(first, last);
        }
    }

    private Legacy.LineSegment Scan(DocumentLine line)
    {
        Legacy.LineSegment segment = Legacy.LineLexer.Read(_strategy, this, line.Offset, line.Length, _states[line.LineNumber - 1]);
        if (line.LineNumber == _states.Count)
        {
            _states.Add(segment.HighlightSpanStack);
        }

        return segment;
    }
}
