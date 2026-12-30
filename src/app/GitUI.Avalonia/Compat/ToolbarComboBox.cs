using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
/// An editable toolbar combo retaining the Fluent ComboBox behavior with a compact desktop
/// drop-down column that cannot be changed through an Avalonia style setter.
/// </summary>
public class ToolbarComboBox : ComboBox
{
    private const int BranchDropDownMinWidth = 200;
    private const int BranchDropDownMaxWidth = 600;
    private Popup? _popup;
    private TextBox? _editor;
    private IDisposable? _popupWidthValue;
    private IDisposable? _popupMaximumWidthValue;
    private (int Minimum, int Maximum)? _resizeBounds;
    private bool _resizeQueued;
    private int _selectionTextDepth;

    /// <summary>
    ///  Defines the source ComboBox's explicitly sized dropdown width.
    /// </summary>
    public static readonly StyledProperty<double> DropDownWidthProperty =
        AvaloniaProperty.Register<ToolbarComboBox, double>(nameof(DropDownWidth), double.NaN);

    static ToolbarComboBox()
    {
        // ToolStripComboBox.DefaultMargin applies before any owner is measured.
        // A metadata default lets the native owner's dropdown margin and explicit
        // consumer assignments keep their original higher-priority behavior.
        MarginProperty.OverrideDefaultValue<ToolbarComboBox>(new Thickness(1, 0, 1, 0));
    }

    public ToolbarComboBox()
    {
        Classes.Add("gitextensions-toolbar-input");
        DropDownOpened += (_, _) => QueueResizeDropDownWidth();

        // Align the host and its clip together when the containing panel starts on a half pixel.
        PixelStrokeAlignment.AlignFrame(this, trackAncestorMovement: true);
        Resources["GitExtensionsToolbarComboFrameThickness"] = new Thickness(1);
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            // The native ComboBox has one device pixel of frame, independent of its FlatStyle.
            double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(this);
            Resources["GitExtensionsToolbarComboFrameThickness"] = new Thickness(pixel);
            if (Classes.Contains("gitextensions-popup-combo"))
            {
                // FlatStyle.Popup also has a one-device-pixel arrow divider.
                Resources["GitExtensionsToolbarComboArrowMargin"] = new Thickness(0, pixel, pixel, pixel);
                Resources["GitExtensionsToolbarComboArrowDivider"] = new Thickness(pixel, 0, 0, 0);
            }
        });
    }

    /// <summary>
    ///  Occurs when the hosted editor updates text, independently of selection text changes.
    /// </summary>
    public event EventHandler? TextUpdate;

    /// <summary>
    ///  Gets or sets the source dropdown width independently of the compact editor width.
    /// </summary>
    public double DropDownWidth
    {
        get => GetValue(DropDownWidthProperty);
        set => SetValue(DropDownWidthProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    internal void ScaleSize()
    {
        double designerWidth = Width;
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            // DpiUtil.Scale(Size) truncates before AdjustForDpiScaling rounds the hosted width.
            // The native combo determines its own height independently of the requested size.
            double scale = WinFormsTextMeasurer.GetRenderScaling(this);
            int width = (int)(designerWidth * scale);
            Width = Math.Round(width * scale) / scale;
        });
    }

    /// <summary>
    ///  Applies the source ComboBoxExtensions Graphics.MeasureString width calculation.
    /// </summary>
    /// <param name="minWidth">The source minimum dropdown width in logical pixels.</param>
    /// <param name="maxWidth">The source maximum dropdown width in logical pixels.</param>
    public void ResizeDropDownWidth(int minWidth = BranchDropDownMinWidth, int maxWidth = BranchDropDownMaxWidth)
    {
        _resizeBounds = (minWidth, maxWidth);
        int width = 0;
        foreach (object? item in Items)
        {
            string caption = item?.ToString() ?? string.Empty;
            int measured = (int)WinFormsGraphicsTextMeasurer.MeasureSize(this, caption).Width;

            // Avalonia draws the list border and item padding inside the measured width.
            // Keep the source measurement, but also fit the shaped line between those insets.
            const int ListInsets = 2 * (1 + 3);
            double line = WinFormsGraphicsTextMeasurer.MeasurePortableSize(caption, FontFamily, FontStyle, FontWeight, FontSize).Width;
            width = Math.Max(width, Math.Max(measured, (int)Math.Ceiling(line) + ListInsets));
            if (width >= maxWidth)
            {
                break;
            }
        }

        double scrollBarWidth = _popup?.Child?.GetVisualDescendants().OfType<ScrollBar>()
            .Where(scrollBar => scrollBar.Orientation == Orientation.Vertical && scrollBar.IsVisible)
            .Select(scrollBar => scrollBar.Bounds.Width).DefaultIfEmpty(0).Max() ?? 0;
        DropDownWidth = Math.Min(Math.Max(width + (int)scrollBarWidth, minWidth), maxWidth);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        _popupWidthValue?.Dispose();
        _popupMaximumWidthValue?.Dispose();
        _popupWidthValue = null;
        _popupMaximumWidthValue = null;
        base.OnApplyTemplate(e);

        _popup = e.NameScope.Find<Popup>("PART_Popup");
        UpdateDropDownWidth();

        _editor = e.NameScope.Find<TextBox>("PART_EditableTextBox");
        Grid? layout = _editor?.GetVisualParent<Grid>();
        if (layout is not null && layout.ColumnDefinitions.Count > 1)
        {
            layout.ColumnDefinitions[1].Width = new GridLength(16);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        bool selectionText = change.Property == SelectedItemProperty || change.Property == ItemsSourceProperty;
        bool editorUpdate = change.Property == TextProperty && _selectionTextDepth == 0
            && _editor is not null && _editor.Text == change.GetNewValue<string?>();
        if (selectionText)
        {
            _selectionTextDepth++;
        }

        try
        {
            base.OnPropertyChanged(change);
        }
        finally
        {
            if (selectionText)
            {
                _selectionTextDepth--;
            }
        }

        if (editorUpdate)
        {
            // Avalonia funnels editor and selection text through one property. Native
            // ComboBox.TextUpdate belongs only to the former; replacing ItemsSource
            // during a selection text update would clear the just-selected source row.
            TextUpdate?.Invoke(this, EventArgs.Empty);
        }

        if (change.Property == DropDownWidthProperty)
        {
            UpdateDropDownWidth();
        }
        else if (change.Property == FontFamilyProperty
            || change.Property == FontSizeProperty
            || change.Property == FontStyleProperty
            || change.Property == FontWeightProperty)
        {
            QueueResizeDropDownWidth();
        }
    }

    private void QueueResizeDropDownWidth()
    {
        if (_resizeQueued || _resizeBounds is null)
        {
            return;
        }

        _resizeQueued = true;

        // Native control-host typography is applied during owner layout. The actual
        // popup's scrollbar is also unavailable before layout; measure those values
        // after the framework has applied them, without changing the editor's width.
        Dispatcher.UIThread.Post(() =>
        {
            _resizeQueued = false;
            if (_resizeBounds is { } bounds)
            {
                ResizeDropDownWidth(bounds.Minimum, bounds.Maximum);
            }
        }, DispatcherPriority.Loaded);
    }

    private void UpdateDropDownWidth()
    {
        _popupWidthValue?.Dispose();
        _popupMaximumWidthValue?.Dispose();
        _popupWidthValue = null;
        _popupMaximumWidthValue = null;
        if (_popup is not null && double.IsFinite(DropDownWidth) && DropDownWidth > 0)
        {
            // The source editor is 100px wide while its list has an independent width.
            // Keep the existing popup/input template and constrain only its native list.
            _popupWidthValue = _popup.SetValue(WidthProperty, DropDownWidth, BindingPriority.Template);
            _popupMaximumWidthValue = _popup.SetValue(MaxWidthProperty, DropDownWidth, BindingPriority.Template);
        }
    }
}
