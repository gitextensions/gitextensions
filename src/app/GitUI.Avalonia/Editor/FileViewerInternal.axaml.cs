using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.Editor.Diff;
using GitUI.Theming;
using ResourceManager;
using Color = System.Drawing.Color;
using Font = GitExtensions.Shims.WinForms.Font;
using KeyEventHandler = System.EventHandler<Avalonia.Input.KeyEventArgs>;
using MouseEventHandler = System.EventHandler<Avalonia.Input.PointerEventArgs>;

namespace GitUI.Editor;

/// <summary>Hosts the text editor and file-specific highlighting used by <see cref="FileViewer"/>.</summary>
public partial class FileViewerInternal : GitModuleControl, IFileViewer
{
    private readonly CommitMessageValidationRenderer _validationRenderer;
    private readonly DiffBackgroundRenderer _diffBackgroundRenderer;
    private readonly DiffTextColorizer _diffTextColorizer;
    private PointerPointProperties? _validationPointerButtons;
    private readonly SelectionOccurrenceRenderer _selectionOccurrenceRenderer;
    private readonly List<HighlightedLines> _lineHighlights = [];
    private GetNextFileFnc? _findAndReplaceFileLoader;
    private GitHighlightingStrategyBase? _gitHighlightingStrategy;

    /// <summary>
    /// Raised when the Escape key is pressed (and only when no selection exists, as the default behaviour of escape is to clear the selection).
    /// </summary>
    public event Action? EscapePressed;

    public event EventHandler<SelectedLineEventArgs>? SelectedLineChanged;
    public event MouseEventHandler? MouseMove;
    public event EventHandler? MouseEnter;
    public event EventHandler? MouseLeave;
    public new event KeyEventHandler? KeyUp;
    public event EventHandler? DoubleClick;
    private FindAndReplaceForm? _findAndReplaceForm;
    private readonly CurrentViewPositionCache _currentViewPositionCache;
    private readonly DiffViewerLineNumberControl _lineNumbersControl;
    private ITextHighlightService _textHighlightService = TextHighlightService.Instance;
    private bool _shouldScrollToTop;
    private bool _shouldScrollToBottom;
    private readonly int _bottomBlankHeight = 300;
    private ContinuousScrollEventManager? _continuousScrollEventManager;
    private BlameAuthorMargin? _authorsAvatarMargin;
    private bool _showGutterAvatars;

    /// <summary>Initializes the internal editor.</summary>
    static FileViewerInternal()
    {
        // AvaloniaEdit does not bundle the original ICSharpCode.TextEditor F# definition.
        HighlightingManager.Instance.RegisterHighlighting("F#", [".fs", ".fsi", ".fsx", ".fsscript"], () =>
        {
            using Stream resource = typeof(FileViewerInternal).Assembly.GetManifestResourceStream("GitUI.Editor.FSharp.xshd")
                ?? throw new InvalidOperationException("The bundled F# highlighting definition is missing.");
            using XmlReader reader = XmlReader.Create(resource);
            return HighlightingLoader.Load(reader, HighlightingManager.Instance);
        });
    }

    public FileViewerInternal()
    {
        InitializeComponent();
        _validationRenderer = new CommitMessageValidationRenderer();
        _selectionOccurrenceRenderer = new SelectionOccurrenceRenderer();
        _currentViewPositionCache = new CurrentViewPositionCache(this);
        _lineNumbersControl = new DiffViewerLineNumberControl(TextEditor);
        _lineNumbersControl.Clear();
        TextEditor.TextArea.LeftMargins.Insert(0, _lineNumbersControl);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_validationRenderer);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_selectionOccurrenceRenderer);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(new HighlightBackgroundRenderer(_lineHighlights));
        TextEditor.TextArea.TextView.LineTransformers.Add(_selectionOccurrenceRenderer);
        _diffBackgroundRenderer = new DiffBackgroundRenderer(this);
        _diffTextColorizer = new DiffTextColorizer(this);
        TextEditor.TextArea.TextView.BackgroundRenderers.Add(_diffBackgroundRenderer);

        // The source occurrence marker overrides syntax and diff foreground colors.
        TextEditor.TextArea.TextView.LineTransformers.Insert(0, _diffTextColorizer);
        TextEditor.TextChanged += (sender, e) =>
        {
            UpdateValidationMarkers();
            TextChanged?.Invoke(sender, e);
        };
        TextEditor.LayoutUpdated += (_, _) => TextEditor.UpdateVerticalScrollBar();
        TextEditor.TextArea.SelectionChanged += SelectionManagerSelectionChanged;
        Vector lastScrollOffset = TextEditor.TextArea.TextView.ScrollOffset;
        TextEditor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            Vector previousOffset = lastScrollOffset;
            Vector scrollOffset = TextEditor.TextArea.TextView.ScrollOffset;
            lastScrollOffset = scrollOffset;
            if (previousOffset.X != scrollOffset.X)
            {
                OnHScrollPositionChanged(EventArgs.Empty);
            }

            if (previousOffset.Y != scrollOffset.Y)
            {
                OnVScrollPositionChanged(EventArgs.Empty);
            }
        };

        // AvaloniaEdit places scrollbars outside the native text area.
        TextEditor.TextArea.PointerMoved += (sender, e) => MouseMove?.Invoke(sender, e);
        TextEditor.TextArea.PointerEntered += (sender, e) => MouseEnter?.Invoke(sender, e);
        TextEditor.TextArea.PointerExited += (sender, e) => MouseLeave?.Invoke(sender, e);

        // AvaloniaEdit supplies the source editor's delayed hover event for validation markers.
        TextView textView = TextEditor.TextArea.TextView;
        textView.PointerHover += (_, e) => UpdateValidationToolTip(e);
        textView.PointerMoved += (_, e) =>
        {
            _validationPointerButtons = e.Properties;
            if (ToolTip.GetIsOpen(textView))
            {
                UpdateValidationToolTip(e);
            }
        };
        textView.PointerExited += (_, _) =>
        {
            _validationPointerButtons = null;
            ToolTip.SetTip(textView, null);
        };

        // AvaloniaEdit exposes printable text entry before the document changes.
        TextEditor.TextArea.TextEntering += (_, e) =>
        {
            if (!TextEditor.IsReadOnly && e.Text?.Any(character => character >= ' ') == true)
            {
                ToolTip.SetTip(textView, null);
            }
        };

        TextEditor.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            if (TextEditor.SelectionLength == 0)
            {
                // AvaloniaEdit consumes plain Escape before it can bubble to the owning form.
                if (EscapePressed is { } handler)
                {
                    handler();
                }
                else if (e.KeyModifiers == KeyModifiers.None && TopLevel.GetTopLevel(this) is GitExtensionsFormBase owner)
                {
                    owner.ProcessEditorEscape();
                }
            }
            else if (e.KeyModifiers == KeyModifiers.None)
            {
                // AvaloniaEdit has no default Escape action for clearing the editor selection.
                TextEditor.TextArea.ClearSelection();
            }

            e.Handled = e.KeyModifiers == KeyModifiers.None;
        }, RoutingStrategies.Tunnel);
        TextEditor.TextArea.KeyUp += (s, e) => KeyUp?.Invoke(s, e);

        // Avalonia's routed double tap stays on the source text area, outside the scrollbar route.
        TextEditor.TextArea.DoubleTapped += (s, e) => DoubleClick?.Invoke(s, e);
        TextEditor.TextArea.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _validationPointerButtons = e.Properties;
            ToolTip.SetTip(textView, null);
            int y = (int)e.GetPosition(TextEditor.TextArea.TextView).Y;
            SelectedLineChanged?.Invoke(this, new SelectedLineEventArgs(GetLineFromVisualPosY(y)));
        }, RoutingStrategies.Tunnel);
        TextEditor.TextArea.AddHandler(InputElement.PointerReleasedEvent, (_, e) => _validationPointerButtons = e.Properties, RoutingStrategies.Tunnel);

        // AvaloniaEdit routes the wheel through TextArea before the enclosing ScrollViewer.
        TextEditor.TextArea.PointerWheelChanged += TextArea_MouseWheel;
        AttachedToVisualTree += (_, _) => TextEditor.ContextMenu = ContextMenu;
        DetachedFromVisualTree += (_, _) =>
        {
            //// _textHighlightService not disposable
            //// _lineNumbersControl not disposable
            //// _currentViewPositionCache not disposable
            CloseFindAndReplaceForm();
        };
        VRulerPosition = AppSettings.DiffVerticalRulerPosition;
        TextEditor.TextArea.Caret.PositionChanged += GutterSelectedLineChanged;
        InitializeComplete();
    }

    public void DontMarkGutterSelectedLine()
    {
        TextEditor.TextArea.Caret.PositionChanged -= GutterSelectedLineChanged;
        TextEditor.DontMarkSelectedLine();
    }

    public void SetContinuousScrollManager(ContinuousScrollEventManager continuousScrollEventManager)
    {
        _continuousScrollEventManager = continuousScrollEventManager;
    }

    internal void GutterSelectedLineChanged(object? sender, EventArgs e)
    {
        GutterSelectedLineChanged(TextEditor.TextArea.Caret.Line - 1);
    }

    internal void GutterSelectedLineChanged(int lineNo)
    {
        TextEditor.InvalidateLineNumberMargin();
    }

    private void SelectionManagerSelectionChanged(object? sender, EventArgs e)
    {
        string word = TextEditor.SelectedText;
        List<global::GitUI.TextRange> markers = GetTextMarkersMatchingWord(word);
        if (_selectionOccurrenceRenderer.Markers.Count == 0 && markers.Count == 0)
        {
            return;
        }

        _selectionOccurrenceRenderer.Markers = markers;

        // The occurrence foreground is stored on formatted visual lines.
        TextEditor.TextArea.TextView.Redraw();
    }

    /// <summary>
    /// Create a list of TextMarker instances in the Document that match the given text.
    /// </summary>
    /// <param name="word">The text to match.</param>
    private List<global::GitUI.TextRange> GetTextMarkersMatchingWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return [];
        }

        List<global::GitUI.TextRange> selectionMarkers = [];
        string textContent = TextEditor.Text;
        int indexMatch = -1;
        do
        {
            indexMatch = textContent.IndexOf(word, indexMatch + 1, StringComparison.OrdinalIgnoreCase);
            if (indexMatch >= 0)
            {
                selectionMarkers.Add(new global::GitUI.TextRange(indexMatch, word.Length));
            }
        }
        while (indexMatch >= 0 && indexMatch < textContent.Length - 1);

        return selectionMarkers;
    }

    public Font Font
    {
        get
        {
            GitExtensions.Shims.WinForms.FontStyle style = GitExtensions.Shims.WinForms.FontStyle.Regular;
            if (TextEditor.FontWeight == FontWeight.Bold)
            {
                style |= GitExtensions.Shims.WinForms.FontStyle.Bold;
            }

            if (TextEditor.FontStyle == FontStyle.Italic)
            {
                style |= GitExtensions.Shims.WinForms.FontStyle.Italic;
            }

            return new Font(TextEditor.FontFamily.Name, AvaloniaFontSettings.ToPoints(TextEditor.FontSize), style);
        }

        set
        {
            TextEditor.FontFamily = AvaloniaFontSettings.ResolveMonospace(value.Name);
            TextEditor.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(value.Size);
            TextEditor.FontWeight = value.Bold ? FontWeight.Bold : FontWeight.Normal;
            TextEditor.FontStyle = value.Italic ? FontStyle.Italic : FontStyle.Normal;
        }
    }

    public Action? OpenWithDifftool { get; private set; }

    /// <summary>
    /// Move the file viewer cursor position to the next TextMarker found in the document that matches the AppColor.HighlightAllOccurences.
    /// </summary>
    public void GoToNextOccurrence()
    {
        int offset = TextEditor.TextArea.Caret.Offset;
        global::GitUI.TextRange? marker = _selectionOccurrenceRenderer.Markers
            .FirstOrDefault(candidate => candidate.Offset > offset);
        if (marker is not null)
        {
            // AvaloniaEdit caret offsets leave viewport scrolling to the caller.
            TextEditor.TextArea.Caret.Offset = marker.Offset;
            TextEditor.TextArea.Caret.BringCaretToView();
        }
    }

    /// <summary>
    /// Move the file viewer cursor position to the previous TextMarker found in the document that matches the AppColor.HighlightAllOccurences.
    /// </summary>
    public void GoToPreviousOccurrence()
    {
        int offset = TextEditor.TextArea.Caret.Offset;
        global::GitUI.TextRange? marker = _selectionOccurrenceRenderer.Markers
            .LastOrDefault(candidate => candidate.Offset < offset);
        if (marker is not null)
        {
            // AvaloniaEdit caret offsets leave viewport scrolling to the caller.
            TextEditor.TextArea.Caret.Offset = marker.Offset;
            TextEditor.TextArea.Caret.BringCaretToView();
        }
    }

    public void Find(bool replace)
    {
        GetOrCreateFindAndReplaceForm().ShowFor(TextEditor, replace && !IsReadOnly);
        OnVScrollPositionChanged(EventArgs.Empty);
    }

    public async Task FindNextAsync(bool searchForwardOrOpenWithDifftool)
    {
        // Avalonia creates a native window during construction, so check the current query first.
        if (searchForwardOrOpenWithDifftool
            && OpenWithDifftool is not null
            && string.IsNullOrEmpty(_findAndReplaceForm?.LookFor))
        {
            OpenWithDifftool();
            return;
        }

        await GetOrCreateFindAndReplaceForm().FindNextAsync(
            viaF3: true,
            searchBackward: !searchForwardOrOpenWithDifftool,
            messageIfNotFound: "Text not found");
        OnVScrollPositionChanged(EventArgs.Empty);
    }

    public event EventHandler? HScrollPositionChanged;
    public event EventHandler? VScrollPositionChanged;
    public event EventHandler? TextChanged;

    public void ScrollToTop()
    {
        _shouldScrollToTop = true;
    }

    public void ScrollToBottom()
    {
        _shouldScrollToBottom = true;
    }

    public string GetText() => TextEditor.Text;

    private bool? _showLineNumbers;

    public bool? ShowLineNumbers
    {
        get => _showLineNumbers;
        set
        {
            _showLineNumbers = value;
            UpdateLineNumberVisibility();

            // Avalonia paints the inset through its ContentPresenter background.
            Classes.Set("fileviewer-hide-ordinary-line-numbers", value is false);
        }
    }

    internal void UpdateLineNumberVisibility()
    {
        TextEditor.ShowLineNumbers = ShowLineNumbers ?? (DiffHighlightService is null);
    }

    /// <summary>
    /// Set plain text in the editor.
    /// </summary>
    /// <param name="text">The text to set in the editor.</param>
    /// <param name="openWithDifftool">The command to open the difftool.</param>
    public void SetText(string text, Action? openWithDifftool)
    {
        SetText(text, openWithDifftool, viewMode: ViewMode.Text, useGitColoring: false, contentIdentification: null);
    }

    /// <summary>
    /// Set plain text in the editor.
    /// </summary>
    /// <param name="text">The text to set in the editor.</param>
    /// <param name="openWithDifftool">The command to open the difftool.</param>
    /// <param name="viewMode">the view viewMode in the file viewer, the kind of info shown</param>
    /// <returns><see langword="true"/> if a position was set.</returns>
    public bool SetText(string text, Action? openWithDifftool, ViewMode viewMode, bool useGitColoring, string? contentIdentification)
        => SetText(text, openWithDifftool, viewMode, useGitColoring, contentIdentification, isGitWordDiff: null);

    // The immediate Avalonia patch entry also accepts an explicit word-diff format.
    internal bool SetText(string text, Action? openWithDifftool, ViewMode viewMode, bool useGitColoring, string? contentIdentification, bool? isGitWordDiff)
    {
        _currentViewPositionCache.Capture();
        OpenWithDifftool = openWithDifftool;
        ClearHighlighting();

        // Get the highlight service, possibly clean escape sequences in the text and create highlight.
        _lineNumbersControl.Clear();
        int vrulerpos = -1;
        _textHighlightService = viewMode switch
        {
            ViewMode.Text => TextHighlightService.Instance,
            ViewMode.Diff or ViewMode.FixedDiff when isGitWordDiff.HasValue => new PatchHighlightService(ref text, useGitColoring, isGitWordDiff.Value),
            ViewMode.Diff or ViewMode.FixedDiff => new PatchHighlightService(ref text, useGitColoring, _lineNumbersControl),
            ViewMode.CombinedDiff => new CombinedDiffHighlightService(ref text, useGitColoring, _lineNumbersControl),
            ViewMode.Difftastic => new DifftasticHighlightService(ref text, _lineNumbersControl, out vrulerpos),
            ViewMode.RangeDiff => new RangeDiffHighlightService(ref text, _lineNumbersControl),
            ViewMode.Grep => new GrepHighlightService(ref text, _lineNumbersControl),
            _ => throw new ArgumentException($"Unexpected viewMode: {viewMode}", nameof(viewMode))
        };

        // AvaloniaEdit renders the same parsed lines in its margin and both text layers.
        if (isGitWordDiff.HasValue && _textHighlightService is PatchHighlightService patch)
        {
            _lineNumbersControl.DisplayLineNum(patch.LinesInfo, showLeftColumn: true);
        }

        _diffBackgroundRenderer.SetHighlightService(DiffHighlightService);
        _diffTextColorizer.SetHighlightService(DiffHighlightService);
        if (vrulerpos >= 0)
        {
            // Difftastic set the position (0 to hide)
            VRulerPosition = vrulerpos;
        }
        else if (VRulerPosition != AppSettings.DiffVerticalRulerPosition)
        {
            // Reset if Difftastic changed the position
            VRulerPosition = AppSettings.DiffVerticalRulerPosition;
        }

        TextEditor.Document ??= new TextDocument();
        TextEditor.Document.Text = text;

        // important to set after the text was changed
        // otherwise the may be rendering artifacts as noted in #5568
        UpdateLineNumberVisibility();
        GutterSelectedLineChanged(-1);
        if (ShowLineNumbers is false)
        {
            Padding = new Thickness(5, Padding.Top, Padding.Right, Padding.Bottom);
        }

        TextEditor.TextArea.TextView.Redraw();

        // Restore position if contentIdentification matches the capture
        bool restored = _currentViewPositionCache.Restore(contentIdentification);
        bool positionSet = restored && LineAtCaret > FirstLineAfterHeader;

        if (!restored && !_shouldScrollToBottom)
        {
            // Scintilla opens new content at its first line. AvaloniaEdit retains the old
            // caret across Document.Text replacement and can scroll a newly shown diff
            // down to that caret after layout, hiding the patch header.
            TextEditor.TextArea.Caret.Position = new TextViewPosition(1, 1);
            TextEditor.ScrollToHome();
        }

        if (_shouldScrollToTop || _shouldScrollToBottom)
        {
            // Avalonia measures the source scroll extent during layout.
            TextEditor.UpdateLayout();
            if (TextEditor.VerticalScrollBarVisibility != ScrollBarVisibility.Hidden
                && TextEditor.TextArea.FindAncestorOfType<ScrollViewer>() is { } scrollViewer && scrollViewer.ScrollBarMaximum.Y > 0)
            {
                double offset = _shouldScrollToTop ? 0 : Math.Max(0, scrollViewer.ScrollBarMaximum.Y - _bottomBlankHeight);
                scrollViewer.Offset = new Vector(scrollViewer.Offset.X, offset);
                positionSet = true;
            }

            _shouldScrollToTop = false;
            _shouldScrollToBottom = false;
        }

        return positionSet;
    }

    public void SetHighlighting(string syntax)
    {
        SetHighlightingStrategy(string.IsNullOrEmpty(syntax)
            ? null
            : SourceHighlightingDefinition.FindHighlighter(syntax));
    }

    public void SetHighlightingForFile(string filename)
    {
        bool isRebaseTodo = filename.EndsWith("git-rebase-todo", StringComparison.Ordinal);
        bool isGitMessage = isRebaseTodo || filename.EndsWith("COMMIT_EDITMSG", StringComparison.Ordinal);
        IGitUICommands? commands = null;

        // Avalonia's inner editor can apply highlighting before its owning viewer is attached.
        if (isGitMessage && !TryGetUICommandsDirect(out commands)
            && this.GetLogicalAncestors().OfType<FileViewer>().FirstOrDefault() is { } viewer)
        {
            _ = viewer.TryGetUICommandsDirect(out commands);
        }

        GitHighlightingStrategyBase? gitHighlightingStrategy = null;
        if (commands?.Module is { } module)
        {
            gitHighlightingStrategy = isRebaseTodo
                ? new RebaseTodoHighlightingStrategy(module)
                : new CommitMessageHighlightingStrategy(module);
        }

        SetHighlightingStrategy(isGitMessage
            ? null
            : SourceHighlightingDefinition.FindHighlighterForFile(filename), gitHighlightingStrategy);
    }

    // Avalonia uses a syntax definition and a separate line transformer for Git files.
    private void SetHighlightingStrategy(
        IHighlightingDefinition? highlightingStrategy,
        GitHighlightingStrategyBase? gitHighlightingStrategy = null)
    {
        IList<IVisualLineTransformer> transformers = TextEditor.TextArea.TextView.LineTransformers;
        if (_gitHighlightingStrategy is not null)
        {
            transformers.Remove(_gitHighlightingStrategy);
        }

        _gitHighlightingStrategy = gitHighlightingStrategy;
        if (_gitHighlightingStrategy is not null)
        {
            transformers.Insert(transformers.IndexOf(_selectionOccurrenceRenderer), _gitHighlightingStrategy);
        }

        TextEditor.SyntaxHighlighting = highlightingStrategy;
        UpdateValidationMarkers();
        TextEditor.TextArea.TextView.Redraw();
    }

    public string GetSelectedText() => TextEditor.SelectedText;

    public int GetSelectionPosition() => TextEditor.SelectionStart;

    /// <summary>
    /// Gets the caret offset, which may be at either end of a selection.
    /// </summary>
    public int GetCaretPosition() => TextEditor.CaretOffset;

    public int GetSelectionLength() => TextEditor.SelectionLength;

    public void EnableScrollBars(bool enable)
    {
        ScrollBarVisibility visibility = enable ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        TextEditor.HorizontalScrollBarVisibility = visibility;
        TextEditor.VerticalScrollBarVisibility = visibility;
    }

    /// <summary>
    /// Add text highlighting to the document.
    /// This is primarily used to highlight changed files for diffs.
    /// </summary>
    public void AddTextHighlighting()
    {
        if (TextEditor.Document is not null)
        {
            _textHighlightService.AddTextHighlighting(TextEditor.Document);
            TextEditor.TextArea.TextView.Redraw();
        }
    }

    /// <summary>
    /// Get the full prefix for lines with differences.
    /// </summary>
    /// <returns>An array with the prefixes.</returns>
    /// <exception cref="ArgumentException"></exception>
    public string[] GetFullDiffPrefixes()
    {
        if (_textHighlightService is not DiffHighlightService highlightService)
        {
            throw new ArgumentException($"Unexpected highlight service {_textHighlightService.GetType()}, not a diff type.");
        }

        return highlightService.GetFullDiffPrefixes();
    }

    /// <summary>
    /// Check if the line is a search match.
    /// For normal diff, this a added deleted line.
    /// For range-diff, this is a header.
    /// </summary>
    /// <returns>An array with the prefixes.</returns>
    /// <param name="indexInText">The line to check.</param>
    private bool IsSearchMatch(int indexInText)
        => _textHighlightService.IsSearchMatch(_lineNumbersControl, indexInText);

    private int FirstLineAfterHeader
        => _textHighlightService is (PatchHighlightService or CombinedDiffHighlightService) ? 5 : 0;

    /// <summary>
    /// Go to the first change.
    /// For normal diffs, this is the first diff.
    /// For range-diff, it is the first block of commit summary header.
    /// </summary>
    public void GoToFirstChange(int contextLines)
    {
        GoToNextChange(contextLines, fromTop: true);
    }

    /// <summary>
    /// Go to the next change.
    /// For normal diffs, this is the next diff.
    /// For range-diff, it is the next block of commit summary header.
    /// </summary>
    /// <param name="contextLines">Number of context lines, to include header for new diff.</param>
    public void GoToNextChange(int contextLines)
    {
        GoToNextChange(contextLines, fromTop: false);
    }

    private void GoToNextChange(int contextLines, bool fromTop)
    {
        // Skip the file header
        int firstValidIndex = FirstLineAfterHeader;
        if (firstValidIndex > 0 && IsSearchMatch(firstValidIndex - 1))
        {
            // The immediate patch viewer can receive a four-line header with no index line.
            firstValidIndex--;
        }

        int startIndex = fromTop ? firstValidIndex : Math.Max(firstValidIndex, LineAtCaret);
        int totalNumberOfLines = TotalNumberOfLines;

        bool emptyLineCheck = fromTop;
        for (int line = startIndex; line < totalNumberOfLines; line++)
        {
            if (IsSearchMatch(line))
            {
                if (emptyLineCheck)
                {
                    if (fromTop && TextEditor.TextArea.TextView.Bounds.Height <= 0)
                    {
                        // The hidden tab has not been arranged yet. Scintilla still knows its
                        // viewport here; AvaloniaEdit does not, so keep the new document at
                        // the top until its caret can be brought into a measured viewport.
                    }
                    else if (fromTop && IsLineVisible(line))
                    {
                        // Keep FirstVisibleLine, but let it be clamped in order to avoid scrolling the text out of view
                        FirstVisibleLine = FirstVisibleLine;
                    }
                    else
                    {
                        // Include the header with the (possible) function summary line
                        FirstVisibleLine = Math.Max(line - contextLines - 1, 0);
                    }

                    LineAtCaret = line;
                    return;
                }
            }
            else
            {
                emptyLineCheck = true;
            }
        }

        return;

        bool IsLineVisible(int line)
        {
            TextView textView = TextEditor.TextArea.TextView;

            // AvaloniaEdit invalidates VisualLines when the document changes, even though the
            // arranged viewport already has a measured line height. WinForms VisibleLineCount
            // remains available here, so use that viewport until visual lines are rebuilt.
            int firstVisibleLine = textView.VisualLinesValid
                ? FirstVisibleLine
                : textView.DefaultLineHeight > 0
                    ? Math.Max(0, (int)Math.Floor(textView.ScrollOffset.Y / textView.DefaultLineHeight))
                    : 0;
            int visibleLineCount = textView.VisualLinesValid
                ? textView.VisualLines.Count
                : textView.DefaultLineHeight > 0 && textView.Bounds.Height > 0
                    ? Math.Max(1, (int)Math.Floor(textView.Bounds.Height / textView.DefaultLineHeight))
                    : 0;
            return firstVisibleLine <= line && line < firstVisibleLine + visibleLineCount;
        }
    }

    public void GoToPreviousChange(int contextLines)
    {
        // Skip the file header
        bool hasDiffHeader = _textHighlightService is (PatchHighlightService or CombinedDiffHighlightService);
        int firstValidIndex = hasDiffHeader ? 4 : 0;
        int startIndex = LineAtCaret;
        while (startIndex > firstValidIndex && IsSearchMatch(startIndex))
        {
            // Go to line before of current diff block
            startIndex--;
        }

        // Find the start of previous diff
        bool emptyLineCheck = false;
        for (int line = startIndex; line >= firstValidIndex; line--)
        {
            if (IsSearchMatch(line) && line > firstValidIndex)
            {
                emptyLineCheck = true;
                continue;
            }

            if (!emptyLineCheck)
            {
                continue;
            }

            if (!IsSearchMatch(line))
            {
                // Restore to last diff
                line++;
            }

            // Include the header with the (possible) function summary line
            FirstVisibleLine = Math.Max(line - contextLines - 1, 0);
            LineAtCaret = line;
            return;
        }
    }

    /// <summary>
    /// Copy the the text selected in the editor, filtering out lines starting with the given character.
    /// </summary>
    /// <param name="startChar">The start character to ignore for diffs.</param>
    public void CopyNotStartingWith(char startChar)
    {
        string text = GetSelectedText();
        bool noSelection = false;
        if (string.IsNullOrEmpty(text))
        {
            text = GetText();
            noSelection = true;
        }

        if (_textHighlightService is DiffHighlightService)
        {
            int position = noSelection ? 0 : GetSelectionPosition();
            string fileText = GetText();
            if (position > 0 && fileText[position - 1] != '\n')
            {
                // add artificial space if selected text is not starting from line beginning, it will be removed later
                text = " " + text;
            }

            IEnumerable<string> lines = text.LazySplit('\n')
                .Where(line => line.Length == 0 || line[0] != startChar || (line.Length > 2 && line[1] == line[0] && line[2] == line[0]));
            int headerPosition = fileText.IndexOf("\n@@", StringComparison.Ordinal);
            if (headerPosition <= position)
            {
                // if header is selected then don't remove diff extra chars
                const string specials = " -+";
                lines = lines.Select(line => line.Length > 0 && specials.Contains(line[0]) ? line[1..] : line);
            }

            text = string.Join("\n", lines);
        }

        ClipboardUtil.TrySetText(text.AdjustLineEndings(Module.GetEffectiveSetting<AutoCRLFType>("core.autocrlf")));
    }

    // The AvaloniaEdit offset methods only apply the template.
    public int HScrollPosition
    {
        get => (int)TextEditor.TextArea.TextView.ScrollOffset.X;
        set
        {
            if (TextEditor.TextArea.FindAncestorOfType<ScrollViewer>() is { } scrollViewer)
            {
                scrollViewer.Offset = new Vector(value, scrollViewer.Offset.Y);
            }
        }
    }

    public int VScrollPosition
    {
        get => (int)Math.Round(TextEditor.TextArea.TextView.ScrollOffset.Y * WinFormsTextMeasurer.GetRenderScaling(TextEditor));
        set
        {
            if (TextEditor.TextArea.FindAncestorOfType<ScrollViewer>() is { } scrollViewer)
            {
                // VScrollPosition transfers device pixels between editors. Its programmatic limit
                // is Maximum - LargeChange, one pixel before the inclusive wheel endpoint.
                double scale = WinFormsTextMeasurer.GetRenderScaling(TextEditor);
                double max = Math.Max(0, Math.Round(scrollViewer.ScrollBarMaximum.Y * scale) - 1);
                FileViewerTextEditor.SetVerticalOffset(scrollViewer, Math.Min(max, value) / scale);
            }
        }
    }

    public EolMarkerStyle EolMarkerStyle
    {
        get => !TextEditor.Options.ShowEndOfLine
            ? EolMarkerStyle.None
            : TextEditor.Options.EndOfLineLFGlyph == "¶"
                ? EolMarkerStyle.Glyph
                : EolMarkerStyle.Text;
        set
        {
            TextEditor.Options.ShowEndOfLine = value != EolMarkerStyle.None;
            TextEditor.Options.EndOfLineCRLFGlyph = value == EolMarkerStyle.Glyph ? "¶" : "\\r\\n";
            TextEditor.Options.EndOfLineCRGlyph = value == EolMarkerStyle.Glyph ? "¶" : "\\r";
            TextEditor.Options.EndOfLineLFGlyph = value == EolMarkerStyle.Glyph ? "¶" : "\\n";
        }
    }

    public bool ShowSpaces
    {
        get => TextEditor.Options.ShowSpaces;
        set => TextEditor.Options.ShowSpaces = value;
    }

    public bool ShowTabs
    {
        get => TextEditor.Options.ShowTabs;
        set => TextEditor.Options.ShowTabs = value;
    }

    public int VRulerPosition
    {
        get => TextEditor.Options.ShowColumnRulers
            ? TextEditor.Options.ColumnRulerPositions.FirstOrDefault()
            : 0;
        set
        {
            TextEditor.Options.ShowColumnRulers = value > 0;
            TextEditor.Options.ColumnRulerPositions = value > 0 ? [value] : [];
        }
    }

    private int FirstVisibleLine
    {
        get
        {
            if (!TextEditor.TextArea.TextView.VisualLinesValid)
            {
                return Math.Max(0, TextEditor.TextArea.Caret.Line - 1);
            }

            VisualLine? first = TextEditor.TextArea.TextView.VisualLines.FirstOrDefault();
            return first?.FirstDocumentLine.LineNumber - 1 ?? 0;
        }

        set
        {
            int documentLine = Math.Max(1, value + 1);
            if (TextEditor.Document is { } document
                && TextEditor.TextArea.FindAncestorOfType<ScrollViewer>() is { } scrollViewer)
            {
                // AvaloniaEdit's ScrollToLine can center its target. Set the viewport's top directly.
                TextView textView = TextEditor.TextArea.TextView;
                double top = textView.GetVisualTopByDocumentLine(Math.Min(documentLine, document.LineCount));
                FileViewerTextEditor.SetVerticalOffset(scrollViewer, top);
            }
            else
            {
                TextEditor.ScrollToLine(documentLine);
            }
        }
    }

    public int GetLineFromVisualPosY(int visualPosY)
    {
        // Avalonia can publish a scroll offset before realizing the new viewport's visual lines.
        TextView textView = TextEditor.TextArea.TextView;
        double documentY = Math.Max(0, visualPosY + textView.ScrollOffset.Y);
        return documentY < textView.DocumentHeight ? textView.GetDocumentLineByVisualTop(documentY).LineNumber - 1 : int.MaxValue;
    }

    private string GetLineText(int line)
    {
        TextDocument? document = TextEditor.Document;
        if (document is null || line < 0 || line >= document.LineCount)
        {
            return string.Empty;
        }

        DocumentLine documentLine = document.GetLineByNumber(line + 1);
        return document.GetText(documentLine);
    }

    public void GoToLine(int lineNumber)
    {
        TextDocument? document = TextEditor.Document;
        if (document is null || document.LineCount == 0)
        {
            return;
        }

        int documentLine = Math.Clamp(GetCaretOffset(lineNumber, rightFile: true) + 1, 1, document.LineCount);
        TextEditor.TextArea.Caret.Position = new TextViewPosition(documentLine, column: 1);
        TextEditor.ScrollToLine(documentLine);
    }

    /// <summary>
    /// Convert the line number to the offset for the caret.
    /// </summary>
    /// <param name="lineNumber">The line number seen in the editor.</param>
    /// <param name="rightFile">If the line number for the right file is preferred.</param>
    /// <returns>The caret offset</returns>
    private int GetCaretOffset(int lineNumber, bool rightFile)
    {
        if (TextEditor.ShowLineNumbers)
        {
            // All contents is shown, just translate the lineNumber (that is an offset)
            return lineNumber - 1;
        }

        for (int offset = 0; offset < TotalNumberOfLines; offset++)
        {
            DiffLineInfo? diffLineNum = _lineNumbersControl.GetLineInfo(offset);
            if (diffLineNum is not null)
            {
                int diffLine = rightFile ? diffLineNum.RightLineNumber : diffLineNum.LeftLineNumber;
                if (diffLine != DiffLineInfo.NotApplicableLineNum && diffLine >= lineNumber)
                {
                    return offset;
                }
            }
        }

        return 0;
    }

    public int MaxLineNumber => TextEditor.ShowLineNumbers
        ? TotalNumberOfLines
        : _lineNumbersControl.MaxLineNumber;

    // AvaloniaEdit columns are one-based, while the script column is a zero-based offset.
    public int CurrentFileColumn => TextEditor.TextArea.Caret.Column - 1;

    public int CurrentFileLine()
    {
        bool isPartial = _textHighlightService is DiffHighlightService;
        _currentViewPositionCache.Capture();
        if (TotalNumberOfLines > 1 && !string.IsNullOrEmpty(_currentViewPositionCache._currentIdentification))
        {
            return _currentViewPositionCache.CurrentFileLine(isPartial);
        }

        DiffLineInfo? lineInfo = _lineNumbersControl.GetLineInfo(TextEditor.TextArea.Caret.Line - 1);
        if (lineInfo is null)
        {
            return TextEditor.TextArea.Caret.Line;
        }

        return lineInfo.RightLineNumber != DiffLineInfo.NotApplicableLineNum
            ? lineInfo.RightLineNumber
            : lineInfo.LeftLineNumber != DiffLineInfo.NotApplicableLineNum
                ? lineInfo.LeftLineNumber
                : TextEditor.TextArea.Caret.Line;
    }

    private int LineAtCaret
    {
        // Only the AvaloniaEdit caret uses one-based rows. Navigation and the viewport use offsets.
        get => TextEditor.TextArea.Caret.Line - 1;
        set => TextEditor.TextArea.Caret.Position = new TextViewPosition(value + 1, TextEditor.TextArea.Caret.Column);
    }

    public void HighlightLines(int startLine, int endLine, Color color)
    {
        if (startLine > endLine || endLine >= TotalNumberOfLines)
        {
            return;
        }

        _lineHighlights.Add(new HighlightedLines(
            startLine,
            endLine,
            new SolidColorBrush(Avalonia.Media.Color.FromArgb(color.A, color.R, color.G, color.B)).ToImmutable()));
        TextEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    public void ClearHighlighting()
    {
        _lineHighlights.Clear();
        TextEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    public int TotalNumberOfLines => TextEditor.Document?.LineCount ?? 0;

    public bool IsReadOnly
    {
        get => TextEditor.IsReadOnly;
        set => TextEditor.IsReadOnly = value;
    }

    public void SetFileLoader(GetNextFileFnc fileLoader)
    {
        _findAndReplaceFileLoader = fileLoader;
        _findAndReplaceForm?.SetFileLoader(fileLoader);
    }

    private void TextArea_MouseWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            const int scrollAmount = 8;
            HScrollPosition = e.Delta.Y switch
            {
                > 0 => Math.Max(0, HScrollPosition - scrollAmount),
                < 0 => HScrollPosition + scrollAmount,
                _ => HScrollPosition,
            };
            e.Handled = true;
            return;
        }

        TextView textView = TextEditor.TextArea.TextView;
        if (e.Delta.Y > 0 && textView.ScrollOffset.Y <= 0)
        {
            e.Handled = _continuousScrollEventManager?.RaiseTopScrollReached(e.KeyModifiers) == true;
        }
        else if (e.Delta.Y < 0 && TextEditor.IsAtBottom)
        {
            e.Handled = _continuousScrollEventManager?.RaiseBottomScrollReached(e.KeyModifiers) == true;
        }

        if (!e.Handled)
        {
            TextEditor.HandleMouseWheel(e);
        }
    }

    private void OnHScrollPositionChanged(EventArgs e) => HScrollPositionChanged?.Invoke(this, e);

    private void OnVScrollPositionChanged(EventArgs e) => VScrollPositionChanged?.Invoke(this, e);

    public void SetGitBlameGutter(IEnumerable<GitBlameEntry> gitBlameEntries)
    {
        if (!_showGutterAvatars)
        {
            return;
        }

        GitBlameEntry[] entries = [.. gitBlameEntries];
        _authorsAvatarMargin?.Initialize(
            string.Join('\n', Enumerable.Repeat(string.Empty, entries.Length)),
            entries,
            showAvatars: true);
    }

    public bool ShowGutterAvatars
    {
        get => _showGutterAvatars;
        set
        {
            _showGutterAvatars = value;
            if (!_showGutterAvatars)
            {
                _authorsAvatarMargin?.SetVisiblity(false);

                return;
            }

            if (_authorsAvatarMargin is null)
            {
                _authorsAvatarMargin = new BlameAuthorMargin(
                    new Typeface(TextEditor.FontFamily),
                    TextEditor.FontSize);
                TextEditor.TextArea.LeftMargins.Insert(0, _authorsAvatarMargin);
            }
            else
            {
                _authorsAvatarMargin.SetVisiblity(true);
            }
        }
    }

    internal sealed class CurrentViewPositionCache
    {
        private readonly FileViewerInternal _viewer;
        public string? _currentIdentification;
        public string? _capturedIdentification;
        private ViewPosition _currentViewPosition;

        public CurrentViewPositionCache(FileViewerInternal viewer)
        {
            _viewer = viewer;
        }

        public void Capture()
        {
            if (_viewer.TotalNumberOfLines <= 1 || string.IsNullOrEmpty(_currentIdentification))
            {
                return;
            }

            // store the previous view position
            _capturedIdentification = _currentIdentification;
            ViewPosition currentViewPosition = new()
            {
                ActiveLineNum = null,
                FirstLine = _viewer.GetLineText(0),
                TotalNumberOfLines = _viewer.TotalNumberOfLines,
                CaretPosition = _viewer.TextEditor.TextArea.Caret.Position,
                FirstVisibleLine = _viewer.FirstVisibleLine,
            };
            int caretLine = currentViewPosition.CaretPosition.Line - 1;
            int visibleLineCount = _viewer.TextEditor.TextArea.TextView.VisualLinesValid
                ? Math.Max(1, _viewer.TextEditor.TextArea.TextView.VisualLines.Count)
                : 1;
            currentViewPosition.CaretVisible = caretLine >= currentViewPosition.FirstVisibleLine
                                               && caretLine < currentViewPosition.FirstVisibleLine + visibleLineCount;

            if (_viewer.TextEditor.ShowLineNumbers)
            {
                // Full contents is shown, just set the line number
                _currentViewPosition = currentViewPosition;
                return;
            }

            int initialActiveLine = currentViewPosition.CaretVisible
                ? caretLine
                : currentViewPosition.FirstVisibleLine;

            // search downwards for a text line, i.e. a line with line numbers
            int activeLine = initialActiveLine;
            while (activeLine < currentViewPosition.TotalNumberOfLines && currentViewPosition.ActiveLineNum is null)
            {
                SetActiveLineNum(activeLine);
                ++activeLine;
            }

            // if none found, search upwards
            activeLine = initialActiveLine - 1;
            while (activeLine >= 0 && currentViewPosition.ActiveLineNum is null)
            {
                SetActiveLineNum(activeLine);
                --activeLine;
            }

            _currentViewPosition = currentViewPosition;
            return;

            void SetActiveLineNum(int line)
            {
                currentViewPosition.ActiveLineNum = _viewer._lineNumbersControl.GetLineInfo(line);
                if (currentViewPosition.ActiveLineNum is not null
                    && currentViewPosition.ActiveLineNum.LeftLineNumber == DiffLineInfo.NotApplicableLineNum
                    && currentViewPosition.ActiveLineNum.RightLineNumber == DiffLineInfo.NotApplicableLineNum)
                {
                    currentViewPosition.ActiveLineNum = null;
                }
            }
        }

        public bool Restore(string? contentIdentification)
        {
            _currentIdentification = contentIdentification;
            if (_viewer.TotalNumberOfLines <= 1
                || string.IsNullOrEmpty(contentIdentification)
                || string.IsNullOrEmpty(_currentIdentification))
            {
                return false;
            }

            bool sameIdentification = contentIdentification == _capturedIdentification;
            if (!sameIdentification)
            {
                return false;
            }

            ViewPosition viewPosition = _currentViewPosition;
            if (viewPosition.ActiveLineNum is not null)
            {
                // prefer the LeftLineNum because the base revision will not change
                int line = viewPosition.ActiveLineNum.LeftLineNumber != DiffLineInfo.NotApplicableLineNum
                    ? _viewer.GetCaretOffset(viewPosition.ActiveLineNum.LeftLineNumber, rightFile: false)
                    : _viewer.GetCaretOffset(viewPosition.ActiveLineNum.RightLineNumber, rightFile: true);
                _viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(
                    Math.Max(1, line + 1),
                    viewPosition.CaretPosition.Column);
                if (viewPosition.CaretVisible)
                {
                    _viewer.TextEditor.ScrollToLine(Math.Max(1, line + 1));
                }
                else
                {
                    _viewer.FirstVisibleLine = line;
                }
            }
            else
            {
                _viewer.FirstVisibleLine = viewPosition.FirstVisibleLine;
                int restoredLine = Math.Clamp(viewPosition.CaretPosition.Line, 1, _viewer.TotalNumberOfLines);
                _viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(
                    restoredLine,
                    viewPosition.CaretPosition.Column);
                if (!viewPosition.CaretVisible)
                {
                    _viewer.FirstVisibleLine = viewPosition.FirstVisibleLine;
                }
            }

            return true;
        }

        /// <summary>
        /// Get the line number at the current view position offset.
        /// </summary>
        /// <param name="isDiff">If the current contents is a file diff.</param>
        /// <returns>The current line number at the caret offset</returns>
        public int CurrentFileLine(bool isDiff)
        {
            ViewPosition viewPosition = _currentViewPosition;
            if (isDiff && _viewer.GetLineText(0) == viewPosition.FirstLine && viewPosition.ActiveLineNum is not null)
            {
                // prefer the RightLineNum that is for the current revision
                return viewPosition.ActiveLineNum.RightLineNumber != DiffLineInfo.NotApplicableLineNum
                    ? viewPosition.ActiveLineNum.RightLineNumber
                    : viewPosition.ActiveLineNum.LeftLineNumber;
            }

            // Convert from offset to line number
            return viewPosition.CaretPosition.Line;
        }

        internal TestAccessor GetTestAccessor() => new(this);
        internal readonly struct TestAccessor
        {
            private readonly CurrentViewPositionCache _viewPositionCache;

            public TestAccessor(CurrentViewPositionCache viewPositionCache)
            {
                _viewPositionCache = viewPositionCache;
            }

            public ViewPosition ViewPosition
            {
                get => _viewPositionCache._currentViewPosition;
                set => _viewPositionCache._currentViewPosition = value;
            }

            public ThemeAwareTextEditor TextEditor => _viewPositionCache._viewer.TextEditor;

            // The native viewer's AXAML-created gutter is fixed for the life of its editor.
            public DiffViewerLineNumberControl LineNumberControl => _viewPositionCache._viewer._lineNumbersControl;

            public void SetCapturedIdentification(string? contentIdentification) => _viewPositionCache._capturedIdentification = contentIdentification;
            public void SetCurrentIdentification(string? contentIdentification) => _viewPositionCache._currentIdentification = contentIdentification;
        }
    }

    internal struct ViewPosition
    {
        internal string FirstLine; // contains the file names in case of a diff
        internal int TotalNumberOfLines; // if changed, CaretPosition and FirstVisibleLine must be ignored and the line number must be searched
        internal TextViewPosition CaretPosition;
        internal int FirstVisibleLine;
        internal bool CaretVisible; // if not, FirstVisibleLine has priority for restoring
        internal DiffLineInfo? ActiveLineNum;
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FileViewerInternal _control;

        public TestAccessor(FileViewerInternal control)
        {
            _control = control;
        }

        public ThemeAwareTextEditor TextEditor => _control.TextEditor;
        public CurrentViewPositionCache CurrentViewPositionCache => _control._currentViewPositionCache;
    }

    internal ThemeAwareTextEditor Editor => TextEditor;

    internal DiffViewerLineNumberControl LineNumbersControl => _lineNumbersControl;

    internal DiffHighlightService? DiffHighlightService => _textHighlightService as DiffHighlightService;

    protected override void DisposeCustomResources()
    {
        // Explicit disposal of a still-attached Avalonia control does not raise DetachedFromVisualTree.
        CloseFindAndReplaceForm();
        base.DisposeCustomResources();
    }

    private FindAndReplaceForm GetOrCreateFindAndReplaceForm()
    {
        if (_findAndReplaceForm is null)
        {
            // Avalonia allocates a native top-level during Window construction, so defer reusable windows until first use.
            _findAndReplaceForm = new FindAndReplaceForm();
            _findAndReplaceForm.Closed += FindAndReplaceForm_Closed;
            if (_findAndReplaceFileLoader is not null)
            {
                _findAndReplaceForm.SetFileLoader(_findAndReplaceFileLoader);
            }
        }

        return _findAndReplaceForm;
    }

    private void FindAndReplaceForm_Closed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(_findAndReplaceForm, sender))
        {
            _findAndReplaceForm = null;
        }
    }

    private void CloseFindAndReplaceForm()
    {
        FindAndReplaceForm? form = _findAndReplaceForm;
        if (form is null)
        {
            return;
        }

        _findAndReplaceForm = null;
        form.Closed -= FindAndReplaceForm_Closed;
        form.Close();
    }

    private void UpdateValidationMarkers()
    {
        if (_gitHighlightingStrategy is CommitMessageHighlightingStrategy commitStrategy
            && TextEditor.Document is not null)
        {
            commitStrategy.UpdateValidationMarkers(TextEditor.Document);
            _validationRenderer.Markers = commitStrategy.ValidationMarkers;
        }
        else
        {
            _validationRenderer.Markers = [];
        }

        TextEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private void UpdateValidationToolTip(PointerEventArgs e)
    {
        TextView textView = TextEditor.TextArea.TextView;
        PointerPoint pointer = e.GetCurrentPoint(textView);

        // AvaloniaEdit's delayed hover can carry motion from before the last press or release.
        PointerPointProperties buttons = _validationPointerButtons ?? pointer.Properties;
        string? toolTip = null;
        if (_validationRenderer.Markers.Count > 0
            && !buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed && !buttons.IsMiddleButtonPressed
            && !buttons.IsXButton1Pressed && !buttons.IsXButton2Pressed
            && textView.Document is TextDocument document
            && textView.GetPosition(pointer.Position + textView.ScrollOffset) is TextViewPosition position)
        {
            int offset = document.GetOffset(position.Line, position.Column);
            toolTip = _validationRenderer.Markers
                .FirstOrDefault(marker => offset >= marker.Offset && offset - marker.Offset < marker.Length)?.ToolTip;
        }

        ToolTip.SetTip(textView, toolTip);
        if (toolTip is not null)
        {
            ToolTip.SetIsOpen(textView, true);
        }
    }
}
