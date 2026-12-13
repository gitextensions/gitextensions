using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitExtUtils;
using GitUI.Models;

namespace GitUI.UserControls;

internal abstract class OutputHistoryControllerBase : IDisposable
{
    private readonly OutputHistoryControl _outputHistoryControl;
    protected IOutputHistoryProvider _outputHistoryProvider;
    protected TextEditor _textBox;
    private int _historyRequest;
    private bool _disposed;

    internal OutputHistoryControllerBase(IOutputHistoryProvider outputHistoryProvider, OutputHistoryControl outputHistoryControl)
    {
        _outputHistoryProvider = outputHistoryProvider;
        _outputHistoryControl = outputHistoryControl;
        _textBox = outputHistoryControl.TextBox;

        // AvaloniaEdit raises a routed URI event from the text view.
        _textBox.TextArea.TextView.AddHandler(VisualLineLinkText.OpenUriEvent, LinkClicked);
        outputHistoryControl.tsmiClear.Click += ClearHistory;
        outputHistoryControl.tsmiCopy.Click += CopyToClipboard;

        _outputHistoryProvider.HistoryChanged += Update;
        Update(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _outputHistoryControl.tsmiClear.Click -= ClearHistory;
        _outputHistoryControl.tsmiCopy.Click -= CopyToClipboard;
        _textBox.TextArea.TextView.RemoveHandler(VisualLineLinkText.OpenUriEvent, LinkClicked);
        _outputHistoryProvider.HistoryChanged -= Update;
    }

    internal abstract bool FocusAndToggleIfPanel();

    private static void LinkClicked(object? sender, OpenUriRoutedEventArgs e)
    {
        e.Handled = true;
        OsShellUtil.OpenUrlInDefaultBrowser(e.Uri.OriginalString);
    }

    private void Update(object? sender, EventArgs args)
    {
        // Native dispatcher posts from separate Git workers can arrive after a newer Clear or Update.
        int request = Interlocked.Increment(ref _historyRequest);
        string history = _outputHistoryProvider.History;
        _textBox.InvokeAndForget(() =>
        {
            if (_disposed || request != Volatile.Read(ref _historyRequest))
            {
                return;
            }

            _textBox.Text = history;
            _textBox.CaretOffset = history.Length;
            _textBox.ScrollToEnd();
        });
    }

    private void ClearHistory(object? sender, EventArgs args)
        => _outputHistoryProvider.ClearHistory();

    private void CopyToClipboard(object? sender, EventArgs args)
    {
        string text = _textBox.SelectedText;
        if (string.IsNullOrEmpty(text))
        {
            text = _textBox.Text ?? string.Empty;
        }

        ClipboardUtil.TrySetText(text);
    }
}
