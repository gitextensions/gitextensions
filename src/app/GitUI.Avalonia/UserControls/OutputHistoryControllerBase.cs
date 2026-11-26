using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitExtUtils;
using GitUI.Models;

namespace GitUI.UserControls;

internal abstract class OutputHistoryControllerBase : IDisposable
{
    protected IOutputHistoryProvider _outputHistoryProvider;
    protected TextEditor _textBox;

    internal OutputHistoryControllerBase(IOutputHistoryProvider outputHistoryProvider, OutputHistoryControl outputHistoryControl)
    {
        _outputHistoryProvider = outputHistoryProvider;
        _textBox = outputHistoryControl.TextBox;

        // AvaloniaEdit raises a routed URI event from the text view.
        _textBox.TextArea.TextView.AddHandler(VisualLineLinkText.OpenUriEvent, LinkClicked);
        outputHistoryControl.tsmiClear.Click += (_, _) => _outputHistoryProvider.ClearHistory();
        outputHistoryControl.tsmiCopy.Click += CopyToClipboard;

        _outputHistoryProvider.HistoryChanged += Update;
        Update(this, EventArgs.Empty);
    }

    public void Dispose()
    {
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
        string history = _outputHistoryProvider.History;
        _textBox.InvokeAndForget(() =>
        {
            _textBox.Text = history;
            _textBox.CaretOffset = history.Length;
            _textBox.ScrollToEnd();
        });
    }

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
