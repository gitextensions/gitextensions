using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using GitExtensions.Extensibility;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI.Compat;
using GitUI.UserControls;
using ResourceManager;
using DrawingColor = System.Drawing.Color;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI;

public delegate bool GetNextFileFnc(bool seekBackward, bool loop, out FileStatusItem? fileStatusItem, out Task loadFileContent);

public partial class FindAndReplaceForm : GitExtensionsForm
{
    private readonly TranslationString _findAndReplaceString =
        new("Find & replace");
    private readonly TranslationString _findString =
        new("Find");
    private readonly TranslationString _selectionOnlyString =
        new("selection only");
    private readonly TranslationString _textNotFoundString =
        new("Text not found");
    private readonly TranslationString _noSearchString =
        new("No string specified to look for!");
    private readonly TranslationString _textNotFoundString2 =
        new("Search text not found.");
    private readonly TranslationString _notFoundString =
        new("Not found");
    private readonly TranslationString _noOccurrencesFoundString =
        new("No occurrences found.");
    private readonly TranslationString _replacedOccurrencesString =
        new("Replaced {0} occurrences.");

    private readonly Dictionary<TextEditor, HighlightGroup> _highlightGroups =
        [];

    private readonly TextEditorSearcher _search;
    private TextEditor? _editor;
    private bool _lastSearchLoopedAround;
    private bool _lastSearchWasBackward;
    private GetNextFileFnc? _fileLoader;
    private Task? _pendingFileLoad;
    private long _searchRequestVersion;

    public FindAndReplaceForm()
    {
        InitializeComponent();
        btnFindPrevious.Click += btnFindPrevious_Click;
        btnFindNext.Click += btnFindNext_Click;
        btnReplace.Click += btnReplace_Click;
        btnReplaceAll.Click += btnReplaceAll_Click;
        btnHighlightAll.Click += btnHighlightAll_Click;
        btnCancel.Click += btnCancel_Click;
        txtLookFor.PropertyChanged += SearchTextChanged;
        chkMatchCase.IsCheckedChanged += SearchOptionChanged;
        chkMatchWholeWord.IsCheckedChanged += SearchOptionChanged;
        Closing += FindAndReplaceForm_FormClosing;
        Closed += Dispose;
        InitializeComplete();
        _search = new TextEditorSearcher();
        _search.ScanRegionChanged += ScanRegionChanged;

        ShowInTaskbar = false;
        AcceptButton = btnFindNext;
        CancelButton = btnCancel;
    }

    public bool ReplaceMode
    {
        get => txtReplaceWith.IsVisible;
        set
        {
            if (ReplaceMode != value)
            {
                _searchRequestVersion++;
            }

            btnReplace.IsVisible = value;
            btnReplaceAll.IsVisible = value;
            lblReplaceWith.IsVisible = value;
            txtReplaceWith.IsVisible = value;
            btnHighlightAll.IsVisible = !value;
            AcceptButton = value ? btnReplace : btnFindNext;
            UpdateTitleBar();
        }
    }

    public string LookFor => txtLookFor.Text ?? string.Empty;

    private void UpdateTitleBar()
    {
        string text = ReplaceMode ? _findAndReplaceString.Text : _findString.Text;

        if (_editor?.Tag is string fileName)
        {
            text += " - " + Path.GetFileName(fileName);
        }

        if (_search.HasScanRegion)
        {
            text += " (" + _selectionOnlyString.Text + ")";
        }

        Text = text;
    }

    public void ShowFor(TextEditor editor, bool replaceMode)
    {
        SetEditor(editor);

        _search.ClearScanRegion();
        if (editor.SelectionLength > 0)
        {
            string selectedText = editor.SelectedText;
            if (selectedText.IndexOfAny(['\r', '\n']) < 0)
            {
                txtLookFor.Text = selectedText;
            }
            else
            {
                _search.SetScanRegion(editor.TextArea.Selection);
            }
        }
        else
        {
            // Get the current word that the caret is on
            txtLookFor.Text = GetWordAtCaret(editor);
        }

        ReplaceMode = replaceMode;

        Window? owner = TopLevel.GetTopLevel(editor) as Window;
        if (!IsVisible)
        {
            if (owner is not null)
            {
                Position = owner.Position + new PixelPoint(100, 100);
                Show(owner);
            }
            else
            {
                Show();
            }
        }
        else
        {
            Activate();
        }

        txtLookFor.SelectAll();
        txtLookFor.Focus();

        return;

        static string GetWordAtCaret(TextEditor editor)
        {
            string text = editor.Text;
            int start = Math.Clamp(editor.CaretOffset, 0, text.Length);
            int end = start;
            while (start > 0 && IsWordCharacter(text[start - 1]))
            {
                start--;
            }

            while (end < text.Length && IsWordCharacter(text[end]))
            {
                end++;
            }

            return text[start..end];
        }

        static bool IsWordCharacter(char character)
            => char.IsLetterOrDigit(character) || character == '_';
    }

    private void btnFindPrevious_Click(object sender, EventArgs e)
    {
        this.InvokeAndForget(() => FindNextAsync(viaF3: false, searchBackward: true, _textNotFoundString.Text));
    }

    private void btnFindNext_Click(object sender, EventArgs e)
    {
        this.InvokeAndForget(() => FindNextAsync(viaF3: false, searchBackward: false, _textNotFoundString.Text));
    }

    public async Task<TextRange?> FindNextAsync(bool viaF3, bool searchBackward, string? messageIfNotFound)
    {
        long requestVersion = ++_searchRequestVersion;
        if (string.IsNullOrEmpty(LookFor))
        {
            MessageBoxes.Show(
                this,
                _noSearchString.Text,
                Text ?? string.Empty,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Information);
            return null;
        }

        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");

        // A second Find while a file is loading starts from that file when it arrives.
        if (_pendingFileLoad is { } pending && !await WaitForFileLoadAsync(pending, requestVersion))
        {
            return null;
        }

        _search.Document = editor.Document;
        _lastSearchWasBackward = searchBackward;
        _search.LookFor = LookFor;
        _search.MatchCase = chkMatchCase.IsChecked == true;
        _search.MatchWholeWordOnly = chkMatchWholeWord.IsChecked == true;

        FileStatusItem? startItem = null;
        FileStatusItem? currentItem = null;
        TextRange? range;
        do
        {
            if (viaF3
                && _search.HasScanRegion
                && !Globals.IsInRange(editor.CaretOffset, _search.BeginOffset, _search.EndOffset))
            {
                // user moved outside of the originally selected region
                _search.ClearScanRegion();
            }

            int startFrom = editor.CaretOffset - (searchBackward ? 1 : 0);
            if (startFrom == -1)
            {
                startFrom = _search.EndOffset;
            }

            bool isMultiFileSearch = _fileLoader is not null && !_search.HasScanRegion;
            range = _search.FindNext(startFrom, searchBackward, out _lastSearchLoopedAround);
            if (range is not null && (!_lastSearchLoopedAround || !isMultiFileSearch))
            {
                SelectResult(range);
            }
            else if (isMultiFileSearch)
            {
                range = null;
                if (!IsVisible)
                {
                    break;
                }

                if (currentItem is not null && startItem is null)
                {
                    startItem = currentItem;
                }

                if (_fileLoader!(searchBackward, true, out FileStatusItem? selectedItem, out Task loadFileContent))
                {
                    currentItem = selectedItem;
                    _pendingFileLoad = loadFileContent;
                    if (!await WaitForFileLoadAsync(loadFileContent, requestVersion) || !IsVisible)
                    {
                        return null;
                    }

                    _search.Document = editor.Document;
                }
                else
                {
                    break;
                }
            }
        }
        while (range is null && startItem != currentItem && currentItem is not null);

        if (range is null && messageIfNotFound is not null)
        {
            MessageBoxes.Show(
                this,
                messageIfNotFound,
                " ",
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Information);
        }

        return range;
    }

    // A native file load can finish after the modeless search was changed or closed.
    private async Task<bool> WaitForFileLoadAsync(Task loadFileContent, long requestVersion)
    {
        try
        {
#pragma warning disable VSTHRD003 // The modeless editor starts this task on its dispatcher and all search callers await it asynchronously.
            await loadFileContent;
#pragma warning restore VSTHRD003
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception) when (requestVersion != _searchRequestVersion)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_pendingFileLoad, loadFileContent))
            {
                _pendingFileLoad = null;
            }
        }

        return requestVersion == _searchRequestVersion;
    }

    private void SelectResult(TextRange range)
    {
        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");
        editor.Select(range.Offset, range.Length);
        TextLocation location = editor.Document.GetLocation(range.Offset);
        editor.ScrollTo(location.Line, location.Column);

        // Also move the caret to the end of the selection, because when the user
        // presses F3, the caret is where we start searching next time.
        editor.CaretOffset = range.EndOffset;
    }

    private void ScanRegionChanged(object? sender, EventArgs e)
    {
        UpdateTitleBar();
    }

    private void btnHighlightAll_Click(object sender, EventArgs e)
    {
        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");
        if (!_highlightGroups.TryGetValue(editor, out HighlightGroup? group) || !group.BelongsTo(editor.Document))
        {
            group?.Dispose();
            group = new HighlightGroup(editor);
            _highlightGroups[editor] = group;
        }

        if (string.IsNullOrEmpty(LookFor))
        {
            // Clear highlights
            group.ClearMarkers();
            return;
        }

        group.ClearMarkers();
        _search.LookFor = LookFor;
        _search.MatchCase = chkMatchCase.IsChecked == true;
        _search.MatchWholeWordOnly = chkMatchWholeWord.IsChecked == true;

        int offset = _search.BeginOffset;
        int count = 0;
        while (true)
        {
            TextRange? range = _search.FindNext(offset, searchBackward: false, out bool looped);
            if (range is null || looped)
            {
                break;
            }

            offset = range.EndOffset;
            count++;
            group.AddMarker(range);
        }

        if (count == 0)
        {
            MessageBoxes.Show(
                this,
                _textNotFoundString2.Text,
                _notFoundString.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Information);
        }
        else
        {
            HideAndClearSearch();
        }
    }

    private void FindAndReplaceForm_FormClosing(object? sender, WindowClosingEventArgs e)
    {
        // Prevent dispose, as this form can be re-used
        if (e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic)
        {
            Owner?.Activate(); // prevent another app from being activated instead

            e.Cancel = true;
            HideAndClearSearch();
        }
    }

    private void btnCancel_Click(object sender, EventArgs e)
    {
        // Avalonia treats Close() as programmatic disposal; hide to preserve the reusable original form lifetime.
        HideAndClearSearch();
    }

    private void btnReplace_Click(object sender, EventArgs e)
    {
        this.InvokeAndForget(ReplaceAsync);
    }

    private async Task ReplaceAsync()
    {
        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");
        _searchRequestVersion++;
        if (editor.IsReadOnly || _pendingFileLoad is not null)
        {
            return;
        }

        _search.Document = editor.Document;
        _search.LookFor = LookFor;
        _search.MatchCase = chkMatchCase.IsChecked == true;
        _search.MatchWholeWordOnly = chkMatchWholeWord.IsChecked == true;

        // Apply the current search options and scan region before changing the selected text.
        if (_search.IsSelectionMatch(editor.SelectionStart, editor.SelectionLength))
        {
            InsertText(txtReplaceWith.Text ?? string.Empty);
        }

        await FindNextAsync(viaF3: false, _lastSearchWasBackward, _textNotFoundString.Text);
    }

    private void btnReplaceAll_Click(object sender, EventArgs e)
    {
        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");
        _searchRequestVersion++;
        if (editor.IsReadOnly || _pendingFileLoad is not null)
        {
            return;
        }

        _search.Document = editor.Document;
        _search.LookFor = LookFor;
        _search.MatchCase = chkMatchCase.IsChecked == true;
        _search.MatchWholeWordOnly = chkMatchWholeWord.IsChecked == true;
        string replacement = txtReplaceWith.Text ?? string.Empty;
        _lastSearchWasBackward = false;

        // BUG FIX: if the replacement string contains the original search string
        // (e.g. replace "red" with "very red") we must avoid looping around and
        // replacing forever! To fix, start replacing at beginning of region (by
        // moving the caret) and stop as soon as we loop around.
        editor.CaretOffset = _search.BeginOffset;

        int count = 0;
        using (editor.Document.RunUpdate())
        {
            while (_search.FindNext(editor.CaretOffset, searchBackward: false, out _lastSearchLoopedAround) is { } range)
            {
                if (_lastSearchLoopedAround)
                {
                    break;
                }

                // Replace
                count++;
                SelectResult(range);
                InsertText(replacement);
            }
        }

        if (count == 0)
        {
            MessageBoxes.Show(
                this,
                _noOccurrencesFoundString.Text,
                "Information",
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Information);
        }
        else
        {
            MessageBoxes.Show(
                this,
                string.Format(_replacedOccurrencesString.Text, count),
                "Information",
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Information);
            Hide();
        }
    }

    // Framework constraint: capture the range before a replacement can raise the full-buffer reset event.
    private void InsertText(string text)
    {
        TextEditor editor = _editor ?? throw new InvalidOperationException("The search window has no text editor.");
        int removedLength = editor.SelectionLength;
        bool hasScanRegion = _search.HasScanRegion;
        int beginOffset = _search.BeginOffset;

        // EndOffset actually is an exclusive offset
        int selectionLength = _search.EndOffset - beginOffset;

        editor.SelectedText = text;
        if (hasScanRegion)
        {
            _search.SetScanRegion(beginOffset, selectionLength + text.Length - removedLength);
        }
    }

    private void SetEditor(TextEditor editor)
    {
        _searchRequestVersion++;
        if (!ReferenceEquals(_editor, editor))
        {
            _pendingFileLoad = null;
        }

        _editor = editor;
        _search.Document = editor.Document;
        _search.Editor = editor;
        UpdateTitleBar();
    }

    private void HideAndClearSearch()
    {
        _searchRequestVersion++;
        Hide();

        // Discard search region
        _search.ClearScanRegion();
        _editor?.TextArea.TextView.Redraw(); // must repaint manually
    }

    internal void SetFileLoader(GetNextFileFnc fileLoader)
    {
        if (_fileLoader != fileLoader)
        {
            _searchRequestVersion++;
            _pendingFileLoad = null;
        }

        _fileLoader = fileLoader;
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <remarks>Avalonia releases these managed resources through the native Closed event.</remarks>
    protected void Dispose(object? sender, EventArgs e)
    {
        _searchRequestVersion++;
        _pendingFileLoad = null;
        txtLookFor.PropertyChanged -= SearchTextChanged;
        chkMatchCase.IsCheckedChanged -= SearchOptionChanged;
        chkMatchWholeWord.IsCheckedChanged -= SearchOptionChanged;
        _search.Dispose();
        foreach (HighlightGroup group in _highlightGroups.Values)
        {
            group.Dispose();
        }

        _highlightGroups.Clear();
    }

    internal void GoToOccurrence(TextEditor editor, bool searchBackward)
    {
        if (!_highlightGroups.TryGetValue(editor, out HighlightGroup? group) || !group.BelongsTo(editor.Document))
        {
            return;
        }

        int caretOffset = editor.TextArea.Caret.Offset;
        TextRange? marker = searchBackward
            ? group.Markers.LastOrDefault(candidate => candidate.Offset < caretOffset)
            : group.Markers.FirstOrDefault(candidate => candidate.Offset > caretOffset);
        if (marker is null)
        {
            return;
        }

        editor.TextArea.Caret.Offset = marker.Offset;
        editor.ScrollToLine(editor.Document.GetLineByOffset(marker.Offset).LineNumber);
    }

    private void SearchTextChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty)
        {
            _searchRequestVersion++;
        }
    }

    private void SearchOptionChanged(object? sender, RoutedEventArgs e) => _searchRequestVersion++;

    // parity-scaffolding: exposes search state without broadening the product API.
    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FindAndReplaceForm _control;

        public TestAccessor(FindAndReplaceForm control)
        {
            _control = control;
        }

        public TextEditorSearcher Search => _control._search;
        public TextBox TxtLookFor => _control.txtLookFor;
        public CheckBox ChkMatchCase => _control.chkMatchCase;
        public CheckBox ChkMatchWholeWord => _control.chkMatchWholeWord;

        public void SetEditor(TextEditor editor)
        {
            _control.SetEditor(editor);
        }
    }
}

// AvaloniaEdit's TextSegment supplies the original editor's abstract range.
public class TextRange : TextSegment
{
    public TextRange(int offset, int length)
    {
        Offset = offset;
        Length = length;
    }

    public int Offset
    {
        get => StartOffset;
        set => StartOffset = value;
    }
}

/// <summary>This class finds occurrences of a search string in a text editor's IDocument... it's like Find box without a GUI.</summary>
public sealed class TextEditorSearcher : IDisposable
{
    public event EventHandler? ScanRegionChanged;
    public bool MatchCase;
    public bool MatchWholeWordOnly;
    private TextEditor? _editor;
    private TextDocument? _document;
    private string? _lookFor2; // uppercase in case-insensitive mode
    private int? _scanOffset;
    private int _scanLength;
    private bool _scanRegionTracked;

    // I would have used the TextAnchor class to represent the beginning and
    // end of the region to scan while automatically adjusting to changes in
    // the document--but for some reason it is sealed and its constructor is
    // internal. Instead I use a ScanRegionRenderer, which is perhaps even better as
    // it gives me the opportunity to highlight the region. Note that all the
    // markers and coloring information is associated with the text view,
    // and the editor control, so TextEditorSearcher needs a reference
    // to the TextEditor. After adding the renderer to the view, we
    // must remember to remove it when it is no longer needed.
    private ScanRegionRenderer? _region;

    /// <summary>Gets or sets the document to search.</summary>
    public TextDocument? Document
    {
        get => _document;
        set
        {
            if (ReferenceEquals(_document, value))
            {
                return;
            }

            ClearScanRegion();
            _document = value;
        }
    }

    // AvaloniaEdit keeps background renderers on the view rather than markers on the document.
    internal TextEditor? Editor
    {
        get => _editor;
        set
        {
            if (ReferenceEquals(_editor, value))
            {
                return;
            }

            RemoveRegionRenderer();
            _editor = value;
            UpdateRegionRenderer();
        }
    }

    /// <summary>Gets whether searching is restricted to a range.</summary>
    public bool HasScanRegion => _scanOffset is not null;

    internal bool HasScanRegionRenderer => _region is not null;

    /// <summary>Begins the start offset for searching.</summary>
    public int BeginOffset => _scanOffset ?? 0;

    /// <summary>Begins the end offset for searching.</summary>
    public int EndOffset => _scanOffset is int offset
        ? offset + _scanLength
        : _document?.TextLength ?? 0;

    /// <summary>Gets or sets the text to find.</summary>
    public string? LookFor { get; set; }

    public void Dispose()
    {
        ClearScanRegion();
        GC.SuppressFinalize(this);
    }

    /// <summary>Sets the region to search. The region is updated
    /// automatically as the document changes.</summary>
    public void SetScanRegion(Selection sel)
    {
        SetScanRegion(sel.SurroundingSegment.Offset, sel.SurroundingSegment.Length);
    }

    /// <summary>Sets the region to search. The region is updated
    /// automatically as the document changes.</summary>
    public void SetScanRegion(int offset, int length)
    {
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        if (_scanOffset is not null)
        {
            document.Changed -= DocumentChanged;
        }

        _scanOffset = offset;
        _scanLength = length;
        _scanRegionTracked = true;
        document.Changed += DocumentChanged;
        UpdateRegionRenderer();
        ScanRegionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Restores searching across the complete document.</summary>
    public void ClearScanRegion()
    {
        if (_scanOffset is null)
        {
            return;
        }

        if (_document is not null)
        {
            _document.Changed -= DocumentChanged;
        }

        _scanOffset = null;
        _scanLength = 0;
        _scanRegionTracked = false;
        RemoveRegionRenderer();
        ScanRegionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finds next instance of LookFor, according to the search rules (MatchCase, MatchWholeWordOnly).</summary>
    /// <param name="beginAtOffset">Offset in Document at which to begin the search.</param>
    /// <remarks>If there is a match at beginAtOffset precisely, it will be returned.</remarks>
    /// <returns>Region of document that matches the search string.</returns>
    public TextRange? FindNext(int beginAtOffset, bool searchBackward, out bool loopedAround)
    {
        string lookFor = LookFor ?? throw new InvalidOperationException("No search text was specified.");
        if (lookFor.Length == 0)
        {
            loopedAround = false;
            return null;
        }

        loopedAround = false;
        int startAt = BeginOffset;
        int endAt = EndOffset;
        int currentOffset = Globals.InRange(beginAtOffset, startAt, endAt);
        _lookFor2 = MatchCase ? lookFor : lookFor.ToUpperInvariant();

        TextRange? result;
        if (searchBackward)
        {
            result = FindNextIn(startAt, currentOffset, searchBackward: true);
            if (result is null)
            {
                loopedAround = true;
                result = FindNextIn(currentOffset, endAt, searchBackward: true);
            }
        }
        else
        {
            result = FindNextIn(currentOffset, endAt, searchBackward: false);
            if (result is null)
            {
                loopedAround = true;
                result = FindNextIn(startAt, currentOffset, searchBackward: false);
            }
        }

        return result;
    }

    // Validate one selection with the same matcher as Find Next.
    internal bool IsSelectionMatch(int offset, int length)
    {
        if (LookFor is not { Length: > 0 } lookFor
            || lookFor.Length != length
            || offset < BeginOffset
            || offset > EndOffset - length)
        {
            return false;
        }

        _lookFor2 = MatchCase ? lookFor : lookFor.ToUpperInvariant();
        return FindNextIn(offset, offset + length, searchBackward: false) is not null;
    }

    private static bool MatchFirstCh(char a, char b, bool matchCase)
    {
        if (a == b)
        {
            return true;
        }

        return !matchCase && a == char.ToUpperInvariant(b);
    }

    private TextRange? FindNextIn(int offset1, int offset2, bool searchBackward)
    {
        string lookFor = LookFor ?? throw new InvalidOperationException("No search text was specified.");
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        string comparison = _lookFor2 ?? throw new InvalidOperationException("Search comparison text was not initialized.");

        offset2 -= lookFor.Length;

        // Search
        char lookForCh = comparison[0];
        if (searchBackward)
        {
            for (int offset = offset2; offset >= offset1; offset--)
            {
                if (MatchFirstCh(lookForCh, document.GetCharAt(offset), MatchCase)
                    && (IsWholeWordMatch(offset) || (!MatchWholeWordOnly && IsPartWordMatch(offset))))
                {
                    return new TextRange(offset, lookFor.Length);
                }
            }
        }
        else
        {
            for (int offset = offset1; offset <= offset2; offset++)
            {
                if (MatchFirstCh(lookForCh, document.GetCharAt(offset), MatchCase)
                    && (IsWholeWordMatch(offset) || (!MatchWholeWordOnly && IsPartWordMatch(offset))))
                {
                    return new TextRange(offset, lookFor.Length);
                }
            }
        }

        return null;
    }

    private bool IsWholeWordMatch(int offset)
    {
        string lookFor = LookFor ?? throw new InvalidOperationException("No search text was specified.");
        return IsWordBoundary(offset) && IsWordBoundary(offset + lookFor.Length) && IsPartWordMatch(offset);
    }

    private bool IsWordBoundary(int offset)
    {
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        return offset <= 0
            || offset >= document.TextLength
            || !IsAlphaNumeric(offset - 1)
            || !IsAlphaNumeric(offset);
    }

    private bool IsAlphaNumeric(int offset)
    {
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        char character = document.GetCharAt(offset);
        return char.IsLetterOrDigit(character) || character == '_';
    }

    private bool IsPartWordMatch(int offset)
    {
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        string lookFor = LookFor ?? throw new InvalidOperationException("No search text was specified.");
        string comparison = _lookFor2 ?? throw new InvalidOperationException("Search comparison text was not initialized.");

        string substr = document.GetText(offset, lookFor.Length);
        if (!MatchCase)
        {
            substr = substr.ToUpperInvariant();
        }

        return substr == comparison;
    }

    // Framework constraint: AvaloniaEdit has no document marker strategy; track its per-edit changes here.
    private void DocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        TextDocument document = _document ?? throw new InvalidOperationException("The searcher has no document.");
        int previousTextLength = document.TextLength - e.InsertionLength + e.RemovalLength;
        if (e.Offset == 0 && e.RemovalLength == previousTextLength)
        {
            // Framework constraint: assigning Text and replacing the entire buffer raise the same change event.
            DocumentOnTextContentChanged(sender, EventArgs.Empty);
            return;
        }

        if (_scanOffset is not int segmentStart || !_scanRegionTracked)
        {
            return;
        }

        int segmentEnd = segmentStart + _scanLength;
        if (e.Offset <= segmentStart)
        {
            segmentStart = Math.Max(e.Offset, segmentStart - e.RemovalLength);
        }

        if (e.Offset < segmentEnd)
        {
            segmentEnd = Math.Max(e.Offset, segmentEnd - e.RemovalLength);
        }

        if (segmentStart == segmentEnd)
        {
            _scanRegionTracked = false;
            RemoveRegionRenderer();
            return;
        }

        if (e.Offset <= segmentStart)
        {
            segmentStart += e.InsertionLength;
        }

        if (e.Offset < segmentEnd)
        {
            segmentEnd += e.InsertionLength;
        }

        _scanOffset = segmentStart;
        _scanLength = segmentEnd - segmentStart;
        UpdateRegionRenderer();
    }

    private void DocumentOnTextContentChanged(object? sender, EventArgs e)
    {
        ClearScanRegion();
    }

    private void UpdateRegionRenderer()
    {
        if (_editor is null || _scanOffset is null || !_scanRegionTracked)
        {
            return;
        }

        RemoveRegionRenderer();
        DrawingColor regionColor = DrawingColor.FromArgb(160, 160, 160).AdaptBackColor().DimColor();
        _region = new ScanRegionRenderer(
            new TextRange(_scanOffset.Value, _scanLength),
            new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(regionColor)).ToImmutable());
        _editor.TextArea.TextView.BackgroundRenderers.Add(_region);
        _editor.TextArea.TextView.Redraw();
    }

    private void RemoveRegionRenderer()
    {
        if (_editor is not null && _region is not null)
        {
            _editor.TextArea.TextView.BackgroundRenderers.Remove(_region);
            _editor.TextArea.TextView.Redraw();
        }

        _region = null;
    }

    private sealed class ScanRegionRenderer : IBackgroundRenderer
    {
        private readonly IBrush _brush;
        private readonly TextRange _region;

        public ScanRegionRenderer(TextRange region, IBrush brush)
        {
            _region = region;
            _brush = brush;
        }

        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(AvaloniaEdit.Rendering.TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid)
            {
                return;
            }

            foreach (Rect rectangle in BackgroundGeometryBuilder.GetRectsForSegment(textView, _region))
            {
                drawingContext.FillRectangle(_brush, rectangle);
            }
        }
    }
}

/// <summary>Bundles a group of markers together so that they can be cleared
/// together.</summary>
public sealed class HighlightGroup : IDisposable
{
    private readonly TextDocument? _document;
    private readonly TextEditor _editor;
    private readonly TextSegmentCollection<TextRange> _markers = new();
    private readonly SearchHighlightRenderer _renderer;

    /// <summary>Initializes a marker group for one editor.</summary>
    /// <param name="editor">The editor that renders the markers.</param>
    public HighlightGroup(TextEditor editor)
    {
        _editor = editor;
        _document = editor.Document;

        // AvaloniaEdit paints markers through the native text view rather than a document marker strategy.
        _renderer = new SearchHighlightRenderer(editor, _document, _markers);
        editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);
        if (_document is not null)
        {
            _document.Changed += DocumentChanged;
        }
    }

    internal IEnumerable<TextRange> Markers => _markers;

    internal bool BelongsTo(TextDocument? document) => ReferenceEquals(_document, document);

    public void Dispose()
    {
        if (_document is not null)
        {
            _document.Changed -= DocumentChanged;
        }

        _editor.TextArea.TextView.BackgroundRenderers.Remove(_renderer);
        ClearMarkers();
        GC.SuppressFinalize(this);
    }

    /// <summary>Adds and renders one highlighted range.</summary>
    /// <param name="marker">The range to highlight.</param>
    public void AddMarker(TextRange marker)
    {
        _markers.Add(marker);
        _editor.TextArea.TextView.Redraw();
    }

    /// <summary>Removes all highlighted ranges.</summary>
    public void ClearMarkers()
    {
        _markers.Clear();
        _editor.TextArea.TextView.Redraw();
    }

    // AvaloniaEdit needs its native segment tracking enabled for offsets to follow edits.
    private void DocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (e.Offset == 0 && e.InsertionLength == _document!.TextLength)
        {
            ClearMarkers();
            return;
        }

        _markers.UpdateOffsets(e);
        foreach (TextRange marker in _markers.Where(marker => marker.Length == 0).ToArray())
        {
            _markers.Remove(marker);
        }

        _editor.TextArea.TextView.Redraw();
    }
}

/// <summary>Small range helpers retained from the WinForms search implementation.</summary>
public static class Globals
{
    public static int InRange(int x, int lo, int hi)
    {
        DebugHelpers.Assert(lo <= hi, "lo <= hi");
        return x < lo ? lo : (x > hi ? hi : x);
    }

    public static bool IsInRange(int x, int lo, int hi)
    {
        return x >= lo && x <= hi;
    }
}
