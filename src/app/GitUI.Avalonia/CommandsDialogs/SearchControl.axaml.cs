using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitUI.Compat;
using GitUI.Theming;
using DrawingColor = System.Drawing.Color;
using WinFormsBorderStyle = GitExtensions.Shims.WinForms.BorderStyle;
using AvaloniaSize = Avalonia.Size;

namespace GitUI.CommandsDialogs;

// Avalonia compiled XAML cannot target an open generic class. This non-generic visual base
// is the framework-required shell; SearchControl<T> below retains the original public API.
public partial class SearchControl : UserControl
{
    public SearchControl()
    {
        InitializeComponent();
    }

    // The non-generic AXAML shell owns the private fields used by the generic search logic.
    protected TextBox SearchTextBox => txtSearchBox;

    protected ListBox SearchResultList => listBoxSearchResult;

    protected Border SearchTextBoxBorder => (Border)txtSearchBox.Parent!;
}

public partial class SearchControl<T> : SearchControl, IDisposable where T : class
{
    private readonly Func<string, IEnumerable<T>> _getCandidates;
    private readonly Action<AvaloniaSize> _onSizeChanged;
    private readonly AsyncLoader _backgroundLoader = new();
    private Popup? _searchResultPopup;
    private bool _isUpdatingTextFromCode;
    private bool _disposed;
    private DrawingColor _searchBoxBorderDefaultColor = System.Drawing.SystemColors.WindowFrame;
    private DrawingColor _searchBoxBorderHoveredColor = System.Drawing.SystemColors.Highlight;
    private DrawingColor _searchBoxBorderFocusedColor = System.Drawing.SystemColors.HotTrack;

    public event Action? OnTextEntered;

    public event Action? OnCancelled;

    public event EventHandler? TextChanged;

    // parity-scaffolding: lets tests await the exact candidate request after dismissing the suggestions.
    internal Task PendingSearch { get; private set; } = Task.CompletedTask;

    [AllowNull]
    public string Text
    {
        get => SearchTextBox.Text ?? string.Empty;
        set => SearchTextBox.Text = value;
    }

    public SearchControl(Func<string, IEnumerable<T>> getCandidates, Action<AvaloniaSize> onSizeChanged)
    {
        TextBox txtSearchBox = SearchTextBox;
        ListBox listBoxSearchResult = SearchResultList;
        txtSearchBox.LostFocus += delegate { CloseDropDownWhenLostFocus(); };
        listBoxSearchResult.LostFocus += delegate { CloseDropDownWhenLostFocus(); };

        _getCandidates = getCandidates;
        _onSizeChanged = onSizeChanged;
        WireEvents();

        // Snap the composite so the owned border never moves outside its grid row's clip.
        PixelStrokeAlignment.AlignFrame(this, alignBottom: true, trackAncestorMovement: true);
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            if (SearchBoxBorderStyle == WinFormsBorderStyle.FixedSingle)
            {
                SearchBoxBorderStyle = WinFormsBorderStyle.FixedSingle;
            }
        });
        NativeEditLayout.ObservePreferredSize(txtSearchBox, UpdateEditorHeight);
        AutoFit();

        void CloseDropDownWhenLostFocus()
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!SearchTextBox.IsKeyboardFocusWithin && !SearchResultList.IsKeyboardFocusWithin)
                {
                    CloseDropdown();
                }
            });
        }

        void UpdateEditorHeight()
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            double height = NativeEditLayout.GetPreferredHeight(SearchTextBox, scale);
            SearchTextBox.Height = SearchTextBox.MinHeight = SearchTextBoxBorder.Height = height;

            // WinForms scales the Designer minimum independently of the preferred edit height.
            MinHeight = Math.Max(height, Math.Round(23 * scale) / scale);
            if (!double.IsNaN(Height))
            {
                // An embedded search has a fixed row, even while suggestions are visible.
                Height = MinHeight;
            }
        }
    }

    public void FocusSearchBox()
    {
        SearchTextBox.Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Avalonia cannot focus an unattached control; preserve the original Select() at the attachment boundary.
        Dispatcher.UIThread.Post(
            () =>
            {
                // WinForms Select() runs during construction and does not override a later
                // explicit owner selection. Preserve that ordering when attachment is deferred.
                if (!_disposed && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
                {
                    SearchTextBox.Focus();
                }
            },
            DispatcherPriority.Input);
    }

    public void CloseDropdown()
    {
        // A focus notification posted by Avalonia can arrive after the owning control closes.
        if (_disposed)
        {
            return;
        }

        _backgroundLoader.Cancel();
        SetResultsVisible(false);
    }

    public WinFormsBorderStyle SearchBoxBorderStyle
    {
        get => SearchTextBox.BorderThickness == new Thickness(2)
            ? WinFormsBorderStyle.Fixed3D
            : SearchTextBoxBorder.BorderThickness == default ? WinFormsBorderStyle.None : WinFormsBorderStyle.FixedSingle;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            // Native TextBoxEx paints a custom border only in FixedSingle mode. Fixed3D
            // retains TextBox chrome and its two-pixel non-client inset; None has neither.
            SearchTextBox.BorderThickness = value == WinFormsBorderStyle.Fixed3D ? new Thickness(2) : default;

            // ControlPaint.DrawBorder uses one solid device pixel even when the editor is centered between pixels.
            bool fixedSingle = value == WinFormsBorderStyle.FixedSingle;
            double inset = fixedSingle ? 1 / WinFormsTextMeasurer.GetRenderScaling(this) : 0;
            RenderOptions.SetEdgeMode(SearchTextBoxBorder, fixedSingle ? EdgeMode.Aliased : default);
            SearchTextBoxBorder.BorderThickness = new Thickness(inset);
            SearchTextBox.Margin = new Thickness(-inset);

            // Avalonia draws the editor over its parent's border when their bounds match.
            SearchTextBox.Classes.Set("gitextensions-search-fixed-single", fixedSingle);
            ApplySearchBoxBorderColor();
        }
    }

    public DrawingColor SearchBoxBorderDefaultColor
    {
        get => _searchBoxBorderDefaultColor;
        set
        {
            _searchBoxBorderDefaultColor = value;
            ApplySearchBoxBorderColor();
        }
    }

    public DrawingColor SearchBoxBorderHoveredColor
    {
        get => _searchBoxBorderHoveredColor;
        set
        {
            _searchBoxBorderHoveredColor = value;
            ApplySearchBoxBorderColor();
        }
    }

    public DrawingColor SearchBoxBorderFocusedColor
    {
        get => _searchBoxBorderFocusedColor;
        set
        {
            _searchBoxBorderFocusedColor = value;
            ApplySearchBoxBorderColor();
        }
    }

    private void SearchForCandidates(IEnumerable<T> candidates)
    {
        int selectionStart = SearchTextBox.SelectionStart;
        int selectionEnd = SearchTextBox.SelectionEnd;
        IReadOnlyList<T> items = candidates.Take(20).ToList();
        SearchResultList.ItemsSource = items;

        if (items.Count > 0)
        {
            SearchResultList.SelectedIndex = 0;
        }

        SearchTextBox.SelectionStart = selectionStart;
        SearchTextBox.SelectionEnd = selectionEnd;
        AutoFit();
    }

    private void AutoFit()
    {
        if (SearchResultList.ItemCount == 0)
        {
            SetResultsVisible(false);
            return;
        }

        double renderScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        Typeface typeface = new(
            SearchTextBox.FontFamily,
            SearchTextBox.FontStyle,
            SearchTextBox.FontWeight,
            SearchTextBox.FontStretch);
        double width = 300 / renderScale;
        foreach (object? item in SearchResultList.Items)
        {
            FormattedText measuredText = new(
                Convert.ToString(item) ?? string.Empty,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                SearchTextBox.FontSize,
                foreground: null);
            width = Math.Max(width, Math.Ceiling(measuredText.WidthIncludingTrailingWhitespace * renderScale) / renderScale);
        }

        // WinForms assigns this runtime popup size in physical pixels; Avalonia sizes in DIPs.
        double lineHeight = SearchTextBox.FontSize;
        if (FontManager.Current.TryGetGlyphTypeface(typeface, out GlyphTypeface? glyphTypeface))
        {
            FontMetrics metrics = glyphTypeface.Metrics;
            lineHeight = metrics.LineSpacing * SearchTextBox.FontSize / metrics.DesignEmHeight;
        }

        // Avalonia may substitute a shorter platform font; preserve the WinForms 96-DPI default row height while allowing configured fonts to grow.
        double itemHeight = Math.Max(15 * renderScale, Math.Floor(lineHeight * renderScale)) / renderScale;
        double listHeight = Math.Min(800 / renderScale, itemHeight * (SearchResultList.ItemCount + 1))
            + (2 / renderScale);

        // The native FixedSingle ListBox rounds the client area down to complete rows.
        // Its requested Font.Height and the item font's text metrics can differ at high DPI.
        // The system ListBox reports 15, 20 and 25 physical pixels for Segoe UI 9 at 96, 120 and 144 DPI.
        double defaultRowPixels = renderScale switch
        {
            1.25 => 20,
            1.5 => 25,
            _ => 15 * renderScale,
        };
        double measuredRowPixels = WinFormsTextMeasurer.MeasureTextRenderer(SearchResultList, "0", renderScale).Height * renderScale;
        double rowPixels = Math.Max(defaultRowPixels, Math.Max(itemHeight * renderScale, Math.Round(measuredRowPixels)));
        double requestedPixels = Math.Min(800, Math.Max(Math.Ceiling(16 * renderScale), WinFormsGraphicsTextMeasurer.GetFontHeight(SearchResultList, renderScale)) * (SearchResultList.ItemCount + 1));
        double rows = Math.Max(1, Math.Floor((requestedPixels - 2) / rowPixels));
        SearchResultList.Width = width;
        SearchResultList.MaxHeight = ((rows * rowPixels) + 2) / renderScale;
        SearchResultList.Height = listHeight;

        SetResultsVisible(true);
        _onSizeChanged(new AvaloniaSize(width, listHeight + Math.Max(22, SearchTextBox.Bounds.Height)));
    }

    private void SetResultsVisible(bool visible)
    {
        // WinForms moves the list to ParentForm and brings it to the front. An embedded Avalonia
        // editor has a fixed row, so use the window overlay there. SearchWindow sizes to the inline list.
        if (visible && !double.IsNaN(Height) && _searchResultPopup is null && SearchResultList.Parent is Grid grid)
        {
            grid.Children.Remove(SearchResultList);
            _searchResultPopup = new Popup
            {
                PlacementTarget = SearchTextBox,
                Placement = PlacementMode.Bottom,
                ShouldUseOverlayLayer = true,
                Child = SearchResultList,
            };
            LogicalChildren.Add(_searchResultPopup);
        }

        SearchResultList.IsVisible = visible;
        if (_searchResultPopup is not null)
        {
            _searchResultPopup.IsOpen = visible;
        }
    }

    public T? SelectedItem => (T?)SearchResultList.SelectedItem;

    void IDisposable.Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // The generic control can remain in the native tree while its owner releases the search.
        _disposed = true;
        SearchTextBox.TextChanging -= txtSearchBox_TextChange;
        SearchTextBox.KeyDown -= txtSearchBox_KeyDown;
        SearchTextBox.KeyUp -= txtSearchBox_KeyUp;
        SearchResultList.DoubleTapped -= listBoxSearchResult_DoubleClick;
        _backgroundLoader.Dispose();
        SetResultsVisible(false);
        GC.SuppressFinalize(this);
    }

    private void txtSearchBox_TextChange(object? sender, EventArgs e)
    {
        TextChanged?.Invoke(this, e);
        if (_isUpdatingTextFromCode || _disposed)
        {
            return;
        }

        string selectedText = SearchTextBox.Text ?? string.Empty;

        PendingSearch = _backgroundLoader.LoadAsync(() => _getCandidates(selectedText), SearchForCandidates);
    }

    private void txtSearchBox_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ItemSelectedFromList();
        }
        else if (e.Key == Key.Escape)
        {
            SearchResultList.SelectedItem = null;
            CloseDropdown();
            e.Handled = true;
            OnCancelled?.Invoke();
        }
    }

    private void ItemSelectedFromList()
    {
        if (SearchResultList.SelectedItem is not null)
        {
            _isUpdatingTextFromCode = true;
            try
            {
                SearchTextBox.Text = SearchResultList.SelectedItem.ToString();
            }
            finally
            {
                _isUpdatingTextFromCode = false;
            }
        }

        CloseDropdown();
        OnTextEntered?.Invoke();
    }

    private void txtSearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            if (SearchResultList.ItemCount > 1)
            {
                SearchResultList.SelectedIndex = (SearchResultList.SelectedIndex + 1) % SearchResultList.ItemCount;
                e.Handled = true;
            }
        }

        if (e.Key == Key.Up)
        {
            if (SearchResultList.ItemCount > 1)
            {
                int newSelectedIndex = SearchResultList.SelectedIndex - 1;
                if (newSelectedIndex < 0)
                {
                    newSelectedIndex = SearchResultList.ItemCount - 1;
                }

                SearchResultList.SelectedIndex = newSelectedIndex;
                e.Handled = true;
            }
        }

        if (e.Key == Key.Enter || e.Key == Key.Escape)
        {
            e.Handled = true;
        }
    }

    private void listBoxSearchResult_DoubleClick(object? sender, TappedEventArgs e)
    {
        ItemSelectedFromList();
    }

    private void WireEvents()
    {
        TextBox txtSearchBox = SearchTextBox;
        ListBox listBoxSearchResult = SearchResultList;

        // WinForms TextChanged runs synchronously after Text is assigned. Avalonia's
        // TextChanged is deferred until rendering; TextChanging preserves the source order.
        txtSearchBox.TextChanging += txtSearchBox_TextChange;
        txtSearchBox.KeyDown += txtSearchBox_KeyDown;
        txtSearchBox.KeyUp += txtSearchBox_KeyUp;
        txtSearchBox.GotFocus += (_, _) => ApplySearchBoxBorderColor();
        txtSearchBox.LostFocus += (_, _) => ApplySearchBoxBorderColor();
        SearchTextBoxBorder.PointerEntered += (_, _) => ApplySearchBoxBorderColor();
        SearchTextBoxBorder.PointerExited += (_, _) => ApplySearchBoxBorderColor();
        listBoxSearchResult.DoubleTapped += listBoxSearchResult_DoubleClick;
    }

    private void ApplySearchBoxBorderColor()
    {
        if (SearchBoxBorderStyle != WinFormsBorderStyle.FixedSingle)
        {
            return;
        }

        DrawingColor color = SearchTextBox.IsKeyboardFocusWithin
            ? _searchBoxBorderFocusedColor
            : SearchTextBoxBorder.IsPointerOver
                ? _searchBoxBorderHoveredColor
                : _searchBoxBorderDefaultColor;

        // System.Drawing.Color preserves the native system-role identity. Resolve it at
        // the presentation boundary so Linux and macOS do not paint ambient Windows defaults.
        // A dynamic resource has no host before attachment. Use the current theme until the border can subscribe.
        if (this.IsAttachedToVisualTree() && color.IsSystemColor && AvaloniaThemeResources.MappedSystemColors.Contains(color.ToKnownColor()))
        {
            SearchTextBoxBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension(
                AvaloniaThemeResources.KnownColorPrefix + color.ToKnownColor() + "Brush");
            return;
        }

        SearchTextBoxBorder.BorderBrush = new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(
            color.IsSystemColor
                ? AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, color.ToKnownColor())
                : color));
    }
}
