using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using ResourceManager;
using DrawingPoint = System.Drawing.Point;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.UserControls.RevisionGrid;

internal partial class FormQuickItemSelector : GitExtensionsForm
{
    private const short MaxVisibleItemsWithoutScroll = 8;
    private const short MaxRefLength = 100;

    public FormQuickItemSelector()
    {
        InitializeComponent();
        lbxRefs.DoubleTapped += lbxRefs_MouseDoubleClick;
        AcceptButton = btnAction;
        btnAction.Click += (_, _) => AcceptSelection();
        InitializeComplete();
    }

    // The WinForms designer names the base form FormQuickGitRefSelector.
    public override void AddTranslationItems(ITranslation translation)
        => AvaloniaTranslationUtils.AddTranslationItemsFromFields(nameof(FormQuickGitRefSelector), this, translation);

    public override void TranslateItems(ITranslation translation)
        => AvaloniaTranslationUtils.TranslateItemsFromFields(nameof(FormQuickGitRefSelector), this, translation);

    /// <summary>
    /// Gets the item selected by the user.
    /// </summary>
    public object? SelectedItem => (lbxRefs.SelectedItem as ListBoxItem)?.Tag;

    public DrawingPoint Location
    {
        get => new(Position.X, Position.Y);
        set => Position = new PixelPoint(value.X, value.Y);
    }

    protected void Init(IReadOnlyList<ItemData> items, string buttonText, int selectedIndex = 0)
    {
        btnAction.Content = buttonText;
        if (items.Count == 0)
        {
            DialogResult = WinFormsShims.DialogResult.Cancel;
            return;
        }

        List<ListBoxItem> rows = [];
        double longestItemWidth = lbxRefs.MinWidth;
        foreach (ItemData item in items)
        {
            // assume that the branch names or tags are never longer than MaxRefLength symbols long
            // if they are (sanity!) - don't resize past beyond certain limit
            string label = item.Label.Length > MaxRefLength ? item.Label[..MaxRefLength] : item.Label;
            longestItemWidth = Math.Max(longestItemWidth, WinFormsTextMeasurer.Measure(lbxRefs, label));
            rows.Add(new ListBoxItem { Content = item.Label, Tag = item.Item });
        }

        lbxRefs.ItemsSource = rows;

        // Framework constraint: Avalonia bounds the scroll viewport using the native row measurement.
        // What is this magic number "MaxVisibleItemsWithoutScroll + 0.5"?
        //
        // We are limiting number of visible items in the listbox before enabling vscroll, this is to reduce the risk of not fitting on user's screen.
        // When listbox.IntegralHeight=true, the listbox automatically calculates its size and only show full items (i.e. you can't render it
        // at 20px high if the ItemHeight=13px, it can only be 13, 26, 39 etc (NB: slightly more if you account for the furniture)).
        // listbox.PreferredHeight returns the height of the listbox showing all items.
        //
        // For some strange reason, MaxVisibleItemsWithoutScroll*listbox.ItemHeight renders the listbox showing MaxVisibleItemsWithoutScroll-1 items.
        //
        // To fix this, trick the listbox and set its height to show MaxVisibleItemsWithoutScroll+0.5
        // this internally forces it to re-calculates its bounds and then to calculate its preferred height.
        double rowHeight = Math.Ceiling(WinFormsTextMeasurer.MeasureSize(lbxRefs, "0").Height);
        lbxRefs.MaxHeight = (MaxVisibleItemsWithoutScroll + 0.5) * rowHeight;

        // resize the form to look nice
        // constrain the listbox min width, otherwise the button may not have enough space
        lbxRefs.Width = Math.Ceiling(longestItemWidth);
        if (selectedIndex >= 0 && selectedIndex < rows.Count)
        {
            lbxRefs.SelectedIndex = selectedIndex;
        }

        lbxRefs.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ProcessCmdKey(KeysMapper.ToKeys(e)))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected bool ProcessCmdKey(WinFormsShims.Keys keyData)
    {
        if (keyData == WinFormsShims.Keys.Escape)
        {
            DialogResult = WinFormsShims.DialogResult.Cancel;
            if (IsVisible)
            {
                Close();
            }

            return true;
        }

        return false;
    }

    private void lbxRefs_MouseDoubleClick(object? sender, TappedEventArgs e)
        => AcceptSelection();

    private void AcceptSelection()
    {
        if (SelectedItem is not null)
        {
            DialogResult = WinFormsShims.DialogResult.OK;
        }
    }

    internal sealed class ItemData
    {
        public string Label { get; }
        public object Item { get; }

        public ItemData(string label, object item)
        {
            Label = label;
            Item = item;
        }
    }
}
