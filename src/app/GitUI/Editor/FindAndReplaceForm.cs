using GitExtensions.Extensibility;
using GitExtUtils.GitUI.Theming;
using GitUI.UserControls;
using ICSharpCode.TextEditor;
using ICSharpCode.TextEditor.Document;
using Microsoft;
using ResourceManager;

namespace GitUI;

/// <summary>
///  Shows the next file that may contain the text searched for, the current file last.
/// </summary>
/// <param name="seekBackward">Whether to go to the previous files instead of the next ones.</param>
/// <param name="mayContain">Tells from the text of a file whether it may contain the text searched for.</param>
/// <param name="reportChecked">Takes the number of files checked so far and the number of files to check.</param>
/// <param name="cancellationToken">The token to stop the search.</param>
/// <returns>The file shown, or <see langword="null"/> if no file may contain the text.</returns>
public delegate Task<FileStatusItem?> ShowNextFileFnc(bool seekBackward, Func<string, bool> mayContain, Action<int, int> reportChecked, CancellationToken cancellationToken);

public partial class FindAndReplaceForm : GitExtensionsForm
{
    private readonly TranslationString _checkedFilesString =
        new("Checked {0}/{1} files");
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

    private readonly Dictionary<TextEditorControl, HighlightGroup> _highlightGroups =
        [];

    // A search through the files that ends sooner is not worth a flash of its progress.
    private const int _showSearchingDelayMs = 500;

    private readonly TextEditorSearcher _search;
    private readonly System.Windows.Forms.Timer _showSearchingTimer = new() { Interval = _showSearchingDelayMs };
    private TextEditorControl? _editor;
    private bool _lastSearchLoopedAround;
    private bool _lastSearchWasBackward;
    private ShowNextFileFnc? _fileLoader;
    private CancellationTokenSource? _multiFileSearch;

    public FindAndReplaceForm()
    {
        InitializeComponent();
        InitializeComplete();
        _search = new TextEditorSearcher();
        _search.ScanRegionChanged += ScanRegionChanged;
        _showSearchingTimer.Tick += (_, _) =>
        {
            _showSearchingTimer.Stop();
            _NO_TRANSLATE_lblSearchProgress.Visible = true;
            btnStop.Visible = true;

            // Escape stops a long search instead of closing the dialog, so that the user can change the text searched for.
            CancelButton = btnStop;
        };

        ShowInTaskbar = false;
    }

    public bool ReplaceMode
    {
        get { return txtReplaceWith.Visible; }
        set
        {
            btnReplace.Visible = btnReplaceAll.Visible = value;
            lblReplaceWith.Visible = txtReplaceWith.Visible = value;
            btnHighlightAll.Visible = !value;
            AcceptButton = value ? btnReplace : btnFindNext;
            UpdateTitleBar();
        }
    }

    public string LookFor => txtLookFor.Text;

    private void UpdateTitleBar()
    {
        string text = ReplaceMode ? _findAndReplaceString.Text : _findString.Text;

        if (_editor?.FileName is not null)
        {
            text += " - " + Path.GetFileName(_editor.FileName);
        }

        if (_search.HasScanRegion)
        {
            text += " (" + _selectionOnlyString.Text + ")";
        }

        Text = text;
    }

    public void ShowFor(TextEditorControl editor, bool replaceMode)
    {
        SetEditor(editor);

        _search.ClearScanRegion();
        SelectionManager sm = editor.ActiveTextAreaControl.SelectionManager;
        if (sm.HasSomethingSelected && sm.SelectionCollection.Count == 1)
        {
            ISelection sel = sm.SelectionCollection[0];
            if (sel.StartPosition.Line == sel.EndPosition.Line)
            {
                txtLookFor.Text = sm.SelectedText;
            }
            else
            {
                _search.SetScanRegion(sel);
            }
        }
        else
        {
            // Get the current word that the caret is on
            Caret caret = editor.ActiveTextAreaControl.Caret;
            int start = TextUtilities.FindWordStart(editor.Document, caret.Offset);
            int endAt = TextUtilities.FindWordEnd(editor.Document, caret.Offset);
            txtLookFor.Text = editor.Document.GetText(start, endAt - start);
        }

        ReplaceMode = replaceMode;

        Owner = (Form)editor.TopLevelControl!;
        Location = new Point(Owner!.Location.X + 100, Owner.Location.Y + 100);
        Show();

        txtLookFor.SelectAll();
        txtLookFor.Focus();
    }

    private void btnFindPrevious_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_editor);
        _editor.InvokeAndForget(() => FindNextAsync(viaF3: false, searchBackward: true, _textNotFoundString.Text));
    }

    private void btnFindNext_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_editor);
        _editor.InvokeAndForget(() => FindNextAsync(viaF3: false, searchBackward: false, _textNotFoundString.Text));
    }

    public async Task<TextRange?> FindNextAsync(bool viaF3, bool searchBackward, string? messageIfNotFound)
    {
        if (string.IsNullOrEmpty(txtLookFor.Text))
        {
            MessageBoxes.Show(this, _noSearchString.Text, Text, MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
            return null;
        }

        // A search through the files started before is stopped, as it would show other files than this one.
        if (_multiFileSearch is not null)
        {
            await _multiFileSearch.CancelAsync();
        }

        using CancellationTokenSource stopSearch = new();
        _multiFileSearch = stopSearch;
        _NO_TRANSLATE_lblSearchProgress.Text = "";
        _showSearchingTimer.Start();

        TextRange? range;
        try
        {
            range = await FindNextInFilesAsync(viaF3, searchBackward, stopSearch.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user, or by another file being shown: the text was not searched for in every file.
            return null;
        }
        finally
        {
            if (_multiFileSearch == stopSearch)
            {
                _multiFileSearch = null;
                _showSearchingTimer.Stop();
                _NO_TRANSLATE_lblSearchProgress.Visible = false;
                btnStop.Visible = false;
                CancelButton = btnCancel;
            }
        }

        if (range is null && messageIfNotFound is not null)
        {
            MessageBoxes.Show(this, messageIfNotFound, " ", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        return range;
    }

    private async Task<TextRange?> FindNextInFilesAsync(bool viaF3, bool searchBackward, CancellationToken cancellationToken)
    {
        Validates.NotNull(_editor);

        _lastSearchWasBackward = searchBackward;
        _search.LookFor = txtLookFor.Text;
        _search.MatchCase = chkMatchCase.Checked;
        _search.MatchWholeWordOnly = chkMatchWholeWord.Checked;

        FileStatusItem? startItem = null;
        FileStatusItem? currentItem = null;

        // A file that may contain the text but does not, e.g. not as a whole word, makes the loader go on from that file.
        // The count of files checked goes on too, instead of starting again.
        int checkedInEarlierLoads = 0;
        int checkedInThisLoad = 0;
        TextRange? range;
        do
        {
            Caret caret = _editor.ActiveTextAreaControl.Caret;
            if (viaF3 && _search.HasScanRegion &&
                !Globals.IsInRange(caret.Offset, _search.BeginOffset, _search.EndOffset))
            {
                // user moved outside of the originally selected region
                _search.ClearScanRegion();
            }

            int startFrom = caret.Offset - (searchBackward ? 1 : 0);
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
                if (!Visible)
                {
                    break;
                }

                if (currentItem is not null && startItem is null)
                {
                    startItem = currentItem;
                }

                Validates.NotNull(_fileLoader);
                currentItem = await _fileLoader(searchBackward, _search.MayMatchIn, ReportChecked, cancellationToken);

                // The search may be stopped while the file found is shown, after the loader checked it last.
                cancellationToken.ThrowIfCancellationRequested();
                checkedInEarlierLoads += checkedInThisLoad;
                checkedInThisLoad = 0;
            }
        }
        while (range is null && startItem != currentItem && currentItem is not null);

        return range;

        void ReportChecked(int checkedCount, int totalCount)
        {
            checkedInThisLoad = checkedCount;
            int checkedInSearch = Math.Min(checkedInEarlierLoads + checkedCount, totalCount);
            _NO_TRANSLATE_lblSearchProgress.Text = string.Format(_checkedFilesString.Text, checkedInSearch, totalCount);
        }
    }

    private void SelectResult(TextRange range)
    {
        Validates.NotNull(_editor);

        TextLocation p1 = _editor.Document.OffsetToPosition(range.Offset);
        TextLocation p2 = _editor.Document.OffsetToPosition(range.Offset + range.Length);
        _editor.ActiveTextAreaControl.SelectionManager.SetSelection(p1, p2);
        _editor.ActiveTextAreaControl.ScrollTo(p1.Line, p1.Column);

        // Also move the caret to the end of the selection, because when the user
        // presses F3, the caret is where we start searching next time.
        _editor.ActiveTextAreaControl.Caret.Position = p2;
    }

    private void ScanRegionChanged(object? sender, EventArgs e)
    {
        UpdateTitleBar();
    }

    private void btnHighlightAll_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_editor);

        if (!_highlightGroups.TryGetValue(_editor, out HighlightGroup? group))
        {
            group = new HighlightGroup(_editor);
            _highlightGroups[_editor] = group;
        }

        if (string.IsNullOrEmpty(LookFor))
        {
            // Clear highlights
            group.ClearMarkers();
        }
        else
        {
            group.ClearMarkers();
            _search.LookFor = txtLookFor.Text;
            _search.MatchCase = chkMatchCase.Checked;
            _search.MatchWholeWordOnly = chkMatchWholeWord.Checked;

            int offset = 0, count = 0;
            for (; ;)
            {
                TextRange? range = _search.FindNext(offset, false, out bool looped);
                if (range is null || looped)
                {
                    break;
                }

                offset = range.Offset + range.Length;
                count++;

                TextMarker m = new(range.Offset, range.Length,
                                       TextMarkerType.SolidBlock, Color.Yellow.AdaptBackColor());
                group.AddMarker(m);
            }

            if (count == 0)
            {
                MessageBoxes.Show(this, _textNotFoundString2.Text, _notFoundString.Text, MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
            }
            else
            {
                Close();
            }
        }
    }

    private void FindAndReplaceForm_FormClosing(object sender, FormClosingEventArgs e)
    {
        // Prevent dispose, as this form can be re-used
        if (e.CloseReason == CloseReason.UserClosing)
        {
            _multiFileSearch?.Cancel();
            Owner?.Select(); // prevent another app from being activated instead

            e.Cancel = true;
            Hide();

            // Discard search region
            _search?.ClearScanRegion();
            _editor?.Refresh(); // must repaint manually
        }
    }

    private void btnCancel_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void btnStop_Click(object sender, EventArgs e)
    {
        _multiFileSearch?.Cancel();
    }

    private void btnReplace_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_editor);

        _editor.InvokeAndForget(async () =>
        {
            SelectionManager sm = _editor.ActiveTextAreaControl.SelectionManager;
            if (string.Equals(sm.SelectedText, txtLookFor.Text, StringComparison.OrdinalIgnoreCase))
            {
                InsertText(txtReplaceWith.Text);
            }

            await FindNextAsync(false, _lastSearchWasBackward, _textNotFoundString.Text);
        });
    }

    private void btnReplaceAll_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_editor);

        int count = 0;

        // BUG FIX: if the replacement string contains the original search string
        // (e.g. replace "red" with "very red") we must avoid looping around and
        // replacing forever! To fix, start replacing at beginning of region (by
        // moving the caret) and stop as soon as we loop around.
        _editor.ActiveTextAreaControl.Caret.Position =
            _editor.Document.OffsetToPosition(_search.BeginOffset);

        _editor.Document.UndoStack.StartUndoGroup();
        try
        {
            while (FindNextAsync(false, false, null) is not null)
            {
                if (_lastSearchLoopedAround)
                {
                    break;
                }

                // Replace
                count++;
                InsertText(txtReplaceWith.Text);
            }
        }
        finally
        {
            _editor.Document.UndoStack.EndUndoGroup();
        }

        if (count == 0)
        {
            MessageBoxes.Show(this, _noOccurrencesFoundString.Text, "Information", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            MessageBoxes.Show(this, string.Format(_replacedOccurrencesString.Text, count), "Information", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
    }

    private void InsertText(string text)
    {
        Validates.NotNull(_editor);

        TextArea textArea = _editor.ActiveTextAreaControl.TextArea;
        textArea.Document.UndoStack.StartUndoGroup();
        try
        {
            int removedLength = 0;
            if (textArea.SelectionManager.HasSomethingSelected)
            {
                removedLength = textArea.SelectionManager.SelectionCollection[0].Length;
                textArea.Caret.Position = textArea.SelectionManager.SelectionCollection[0].StartPosition;
                textArea.SelectionManager.RemoveSelectedText();
            }

            textArea.InsertString(text);
            if (_search.HasScanRegion)
            {
                // EndOffset actually is a LastOffset
                int selectionLength = _search.EndOffset + 1 - _search.BeginOffset;
                _search.SetScanRegion(_search.BeginOffset, selectionLength + text.Length - removedLength);
            }
        }
        finally
        {
            textArea.Document.UndoStack.EndUndoGroup();
        }
    }

    private void SetEditor(TextEditorControl editor)
    {
        _editor = editor;
        _search.Document = _editor.Document;
        UpdateTitleBar();
    }

    internal void SetFileLoader(ShowNextFileFnc fileLoader)
    {
        _fileLoader = fileLoader;
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _showSearchingTimer.Dispose();
            _search.Dispose();
            components?.Dispose();
        }

        base.Dispose(disposing);
    }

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

        public void SetEditor(TextEditorControl editor)
        {
            _control.SetEditor(editor);
        }
    }
}

public class TextRange : AbstractSegment
{
    public TextRange(int offset, int length)
    {
        this.offset = offset;
        this.length = length;
    }
}

/// <summary>This class finds occurrences of a search string in a text
/// editor's IDocument... it's like Find box without a GUI.</summary>
public sealed class TextEditorSearcher : IDisposable
{
    public event EventHandler? ScanRegionChanged;
    public bool MatchCase;
    public bool MatchWholeWordOnly;
    private IDocument? _document;
    private string? _lookFor2; // uppercase in case-insensitive mode

    // I would have used the TextAnchor class to represent the beginning and
    // end of the region to scan while automatically adjusting to changes in
    // the document--but for some reason it is sealed and its constructor is
    // internal. Instead I use a TextMarker, which is perhaps even better as
    // it gives me the opportunity to highlight the region. Note that all the
    // markers and coloring information is associated with the text document,
    // not the editor control, so TextEditorSearcher doesn't need a reference
    // to the TextEditorControl. After adding the marker to the document, we
    // must remember to remove it when it is no longer needed.
    private TextMarker? _region;

    public IDocument? Document
    {
        get { return _document; }
        set
        {
            if (_document != value)
            {
                ClearScanRegion();
                _document = value;
            }
        }
    }

    public bool HasScanRegion => _region is not null;

    /// <summary>Begins the start offset for searching.</summary>
    public int BeginOffset
    {
        get
        {
            if (_region is not null)
            {
                return _region.Offset;
            }

            return 0;
        }
    }

    /// <summary>Begins the end offset for searching.</summary>
    public int EndOffset
    {
        get
        {
            if (_region is not null)
            {
                return _region.EndOffset;
            }

            Validates.NotNull(_document);
            return _document.TextLength;
        }
    }

    public string? LookFor { get; set; }

    #region IDisposable Members

    public void Dispose()
    {
        ClearScanRegion();
        GC.SuppressFinalize(this);
    }

    #endregion

    /// <summary>Sets the region to search. The region is updated
    /// automatically as the document changes.</summary>
    public void SetScanRegion(ISelection sel)
    {
        SetScanRegion(sel.Offset, sel.Length);
    }

    /// <summary>Sets the region to search. The region is updated
    /// automatically as the document changes.</summary>
    public void SetScanRegion(int offset, int length)
    {
        Validates.NotNull(_document);
        _region = new TextMarker(offset, length, TextMarkerType.SolidBlock,
                                 Color.FromArgb(160, 160, 160).AdaptBackColor().DimColor());
        _document.MarkerStrategy.AddMarker(_region);
        _document.TextContentChanged += DocumentOnTextContentChanged;
        ScanRegionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearScanRegion()
    {
        if (_region is not null)
        {
            Validates.NotNull(_document);
            _document.MarkerStrategy.RemoveMarker(_region);
            _document.TextContentChanged -= DocumentOnTextContentChanged;
            _region = null;
            ScanRegionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    ~TextEditorSearcher()
    {
        Dispose();
    }

    /// <summary>Finds next instance of LookFor, according to the search rules
    /// (MatchCase, MatchWholeWordOnly).</summary>
    /// <param name="beginAtOffset">Offset in Document at which to begin the search.</param>
    /// <remarks>If there is a match at beginAtOffset precisely, it will be returned.</remarks>
    /// <returns>Region of document that matches the search string.</returns>
    public TextRange? FindNext(int beginAtOffset, bool searchBackward, out bool loopedAround)
    {
        Validates.NotNull(LookFor);
        loopedAround = false;

        int startAt = BeginOffset, endAt = EndOffset;
        int curOffs = Globals.InRange(beginAtOffset, startAt, endAt);

        _lookFor2 = MatchCase ? LookFor : LookFor.ToUpperInvariant();

        TextRange? result;
        if (searchBackward)
        {
            result = FindNextIn(startAt, curOffs, true);
            if (result is null)
            {
                loopedAround = true;
                result = FindNextIn(curOffs, endAt, true);
            }
        }
        else
        {
            result = FindNextIn(curOffs, endAt, false);
            if (result is null)
            {
                loopedAround = true;
                result = FindNextIn(startAt, curOffs, false);
            }
        }

        return result;
    }

    /// <summary>
    ///  Tells whether <paramref name="text"/> may contain a match of <see cref="LookFor"/>, as the whole word rule is not applied.
    /// </summary>
    /// <param name="text">The text to look in.</param>
    /// <returns><see langword="false"/> if <see cref="FindNext"/> cannot find a match in a document with this text.</returns>
    public bool MayMatchIn(string text)
    {
        Validates.NotNull(LookFor);
        return text.Contains(LookFor, MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchFirstCh(char a, char b, bool matchCase)
    {
        if (a == b)
        {
            return true;
        }

        if (!matchCase && a == char.ToUpperInvariant(b))
        {
            return true;
        }

        return false;
    }

    private TextRange? FindNextIn(int offset1, int offset2, bool searchBackward)
    {
        DebugHelpers.Assert(offset2 >= offset1, "offset2 >= offset1");
        Validates.NotNull(LookFor);
        Validates.NotNull(_lookFor2);
        Validates.NotNull(_document);

        offset2 -= LookFor.Length;

        // Search
        char lookForCh = _lookFor2[0];
        if (searchBackward)
        {
            for (int offset = offset2; offset >= offset1; offset--)
            {
                if (MatchFirstCh(lookForCh, _document.GetCharAt(offset), MatchCase)
                    &&
                    (IsWholeWordMatch(offset) ||
                     (!MatchWholeWordOnly && IsPartWordMatch(offset))))
                {
                    return new TextRange(offset, LookFor.Length);
                }
            }
        }
        else
        {
            for (int offset = offset1; offset <= offset2; offset++)
            {
                if (MatchFirstCh(lookForCh, _document.GetCharAt(offset), MatchCase)
                    &&
                    (IsWholeWordMatch(offset) ||
                     (!MatchWholeWordOnly && IsPartWordMatch(offset))))
                {
                    return new TextRange(offset, LookFor.Length);
                }
            }
        }

        return null;
    }

    private bool IsWholeWordMatch(int offset)
    {
        Validates.NotNull(LookFor);
        if (IsWordBoundary(offset) && IsWordBoundary(offset + LookFor.Length))
        {
            return IsPartWordMatch(offset);
        }

        return false;
    }

    private bool IsWordBoundary(int offset)
    {
        Validates.NotNull(_document);
        return offset <= 0 || offset >= _document.TextLength ||
               !IsAlphaNumeric(offset - 1) || !IsAlphaNumeric(offset);
    }

    private bool IsAlphaNumeric(int offset)
    {
        Validates.NotNull(_document);

        char c = _document.GetCharAt(offset);
        return char.IsLetterOrDigit(c) || c == '_';
    }

    private bool IsPartWordMatch(int offset)
    {
        Validates.NotNull(_document);
        Validates.NotNull(LookFor);

        string substr = _document.GetText(offset, LookFor.Length);
        if (!MatchCase)
        {
            substr = substr.ToUpperInvariant();
        }

        return substr == _lookFor2;
    }

    private void DocumentOnTextContentChanged(object? sender, EventArgs e)
    {
        ClearScanRegion();
    }
}

/// <summary>Bundles a group of markers together so that they can be cleared
/// together.</summary>
public sealed class HighlightGroup : IDisposable
{
    private readonly IDocument _document;
    private readonly TextEditorControl _editor;
    private readonly List<TextMarker> _markers = [];

    public HighlightGroup(TextEditorControl editor)
    {
        _editor = editor;
        _document = editor.Document;
    }

    #region IDisposable Members

    public void Dispose()
    {
        ClearMarkers();
        GC.SuppressFinalize(this);
    }

    #endregion

    public void AddMarker(TextMarker marker)
    {
        _markers.Add(marker);
        _document.MarkerStrategy.AddMarker(marker);
    }

    public void ClearMarkers()
    {
        foreach (TextMarker m in _markers)
        {
            _document.MarkerStrategy.RemoveMarker(m);
        }

        _markers.Clear();
        _editor.Refresh();
    }

    ~HighlightGroup()
    {
        Dispose();
    }
}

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
