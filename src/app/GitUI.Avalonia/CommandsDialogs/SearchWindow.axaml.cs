using Avalonia;
using Avalonia.Controls;
using GitUI.Compat;
using ResourceManager;
using AvaloniaSize = Avalonia.Size;
using Form = GitUI.Compat.WinFormsControls.Form;

namespace GitUI.CommandsDialogs;

// Avalonia compiled XAML cannot target an open generic class. This non-generic visual base
// is the framework-required shell; SearchWindow<T> below retains the original public API.
[Untranslated]
public partial class SearchWindow : Form
{
    public SearchWindow()
        : this(initializeComplete: true)
    {
    }

    protected SearchWindow(bool initializeComplete)
    {
        InitializeComponent();
        if (initializeComplete)
        {
            InitializeComplete();
        }
    }

    protected ContentControl SearchControlHost => tableLayoutPanel1.Children
        .OfType<ContentControl>()
        .Single(control => Grid.GetRow(control) == 1);

    protected Grid SearchTableLayoutPanel => tableLayoutPanel1;

    protected Label SearchPromptLabel => lblEnterFileName;
}

public partial class SearchWindow<T> : SearchWindow where T : class
{
    private readonly SearchControl<T> _searchControl;

    public SearchWindow(Func<string, IEnumerable<T>> getCandidates)
        : base(initializeComplete: false)
    {
        _searchControl = new SearchControl<T>(getCandidates, OnChildSizeChanged);
        _searchControl.OnTextEntered += Close;
        _searchControl.OnCancelled += Close;
        SearchControlHost.Content = _searchControl;
        InitializeComplete();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _searchControl.FocusSearchBox();
    }

    protected override void OnClosed(EventArgs e)
    {
        ((IDisposable)_searchControl).Dispose();
        base.OnClosed(e);
    }

    private void OnChildSizeChanged(AvaloniaSize newSize)
    {
        double labelHeight = Math.Max(24, SearchPromptLabel.Bounds.Height);
        SearchTableLayoutPanel.Width = newSize.Width;

        // WinForms AutoSize retains the TableLayoutPanel's native three-pixel leading extent.
        Width = newSize.Width + 3;

        // WinForms AutoSize uses the list's actual integral height after the resize.
        _searchControl.Measure(new AvaloniaSize(newSize.Width, double.PositiveInfinity));
        SearchTableLayoutPanel.Height = Math.Min(newSize.Height, _searchControl.DesiredSize.Height) + labelHeight;
        Height = SearchTableLayoutPanel.Height + 3;
    }

    public T? SelectedItem => _searchControl.SelectedItem;
}
