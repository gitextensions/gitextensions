using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Color = Avalonia.Media.Color;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Preserves the horizontal ToolStrip's item ownership and split-stack overflow layout.
/// </summary>
/// <remarks>
///  WinForms items retain their Owner while their current parent changes to ToolStripOverflow.
///  The logical Items stay here; visual-only presenters move the actual controls without
///  cloning commands, rewriting their visibility, or losing their owner font and resources.
///  This adapter implements the horizontal toolbar layout used by the port.
/// </remarks>
public sealed class NativeToolStrip : Control, IDisposable
{
    private const int DefaultHeight = 25;
    private const int DefaultWidth = 100;
    private const int OverflowWidth = 16;
    private const int VisualStyleGripWidth = 5;
    private const int ItemImageSize = 16;
    private const int ItemBorderSize = 2;
    private const int SplitButtonArrowWidth = 11;
    private const int SplitButtonDividerWidth = 1;
    private const int StandardButtonWidth = 23;
    private const int SeparatorWidth = 6;
    private const double DefaultMenuFontSize = AvaloniaFontSettings.DefaultUiFontSize;
    private static readonly FontFamily DefaultMenuFontFamily = AvaloniaFontSettings.UiFamily;
    private static readonly Thickness ControlHostMainMargin = new(1, 0, 1, 0);
    private static readonly Thickness ControlHostOverflowMargin = new(2);

    // Effective REBAR/GRIPPER part paint, verified independently over black and
    // white by the native renderer. These are composite roles, not DDB alpha.
    private static readonly IBrush SystemGripLight = new SolidColorBrush(Color.FromArgb(178, 255, 255, 255));
    private static readonly IBrush SystemGripMiddle = new SolidColorBrush(Color.FromArgb(197, 220, 220, 220));
    private static readonly IBrush SystemGripShadow = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0));
    private readonly NativeToolStripPresenter _mainPresenter;
    private readonly NativeToolStripOverflowPresenter _overflowPresenter;
    private readonly Popup _popup;
    private readonly Dictionary<Control, Size> _preferredSizes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Control, NativeToolStripItemPlacement> _placements = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Control, IDisposable?[]> _autoSizeValues = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Control, (double Width, IDisposable? Value)> _scaledWidthValues = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Control, (bool Overflow, IDisposable? Value)> _controlHostMarginValues = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Control> _pendingControlHostMargins = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Control, ToolTipHoverState> _toolTipHover = new(ReferenceEqualityComparer.Instance);
    private IDisposable?[] _overflowValues = [];
    private IDisposable? _overflowDismissal;
    private Button _overflowButton;
    private bool _measuring;
    private bool _disposed;

    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<FontStyle> FontStyleProperty = TextElement.FontStyleProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<FontWeight> FontWeightProperty = TextElement.FontWeightProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<Thickness> PaddingProperty = Border.PaddingProperty.AddOwner<NativeToolStrip>();
    public static readonly StyledProperty<bool> UseSystemVisualStyleProperty =
        AvaloniaProperty.Register<NativeToolStrip, bool>(nameof(UseSystemVisualStyle), true);
    public static readonly StyledProperty<bool> GripVisibleProperty =
        AvaloniaProperty.Register<NativeToolStrip, bool>(nameof(GripVisible), true);
    public static readonly StyledProperty<IBrush?> GripDarkBrushProperty =
        AvaloniaProperty.Register<NativeToolStrip, IBrush?>(nameof(GripDarkBrush));
    public static readonly StyledProperty<IBrush?> GripLightBrushProperty =
        AvaloniaProperty.Register<NativeToolStrip, IBrush?>(nameof(GripLightBrush));
    public static readonly AttachedProperty<bool> ItemAutoSizeProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("ItemAutoSize", true);
    public static readonly AttachedProperty<double> ItemHeightProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, double>("ItemHeight", 22);
    public static readonly AttachedProperty<double> ItemPreferredHeightProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, double>("ItemPreferredHeight", double.NaN);
    public static readonly AttachedProperty<bool> ItemAlignTrailingProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("ItemAlignTrailing");
    public static readonly AttachedProperty<NativeToolStripItemOverflow> ItemOverflowProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, NativeToolStripItemOverflow>("ItemOverflow");
    public static readonly AttachedProperty<bool> ItemIsControlHostProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("ItemIsControlHost");
    public static readonly AttachedProperty<bool> ItemIsSeparatorProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("ItemIsSeparator");
    public static readonly AttachedProperty<bool> ItemUseNativeButtonSizeProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("ItemUseNativeButtonSize");
    public static readonly AttachedProperty<bool> FreezeDropDownOwnerPaintProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStrip, Control, bool>("FreezeDropDownOwnerPaint");

    static NativeToolStrip()
    {
        AffectsRender<NativeToolStrip>(BackgroundProperty, UseSystemVisualStyleProperty,
            GripVisibleProperty, GripDarkBrushProperty, GripLightBrushProperty, FlowDirectionProperty);
        InputElement.PointerPressedEvent.AddClassHandler<ToolTip>(ToolTipPointerPressed, RoutingStrategies.Tunnel);
    }

    public NativeToolStrip()
    {
        // ToolStrip.Font uses ToolStripManager's menu default, not its Form's configured font.
        // The original Browse's unassigned menu font remains the system menu font at 9pt at every configured
        // form-font size. Avalonia resolves the family normally on each desktop platform.
        SetCurrentValue(FontFamilyProperty, DefaultMenuFontFamily);
        SetCurrentValue(FontSizeProperty, DefaultMenuFontSize);
        SetCurrentValue(FontStyleProperty, FontStyle.Normal);
        SetCurrentValue(FontWeightProperty, FontWeight.Normal);
        ClipToBounds = true;
        _mainPresenter = new NativeToolStripPresenter();
        VisualChildren.Add(_mainPresenter);
        _overflowPresenter = new NativeToolStripOverflowPresenter(this);
        _popup = new Popup
        {
            Child = _overflowPresenter,
            Placement = PlacementMode.BottomEdgeAlignedRight,
            IsLightDismissEnabled = true,

            // The source closes its overflow and child menu without swallowing
            // the outside control's original click.
            OverlayDismissEventPassThrough = true,
        };

        // PopupRoot receives its control theme through the Popup's logical owner.
        // A detached Popup can request IsOpen while leaving its presenter unstyled
        // and unarranged, even when its placement target has a visual root.
        LogicalChildren.Add(_popup);
        _popup.Opened += Popup_Opened;
        _popup.Closed += Popup_Closed;

        _overflowButton = new Button
        {
            Classes = { "gitextensions-toolbar-button", "gitextensions-toolbar-overflow" },
            Width = OverflowWidth,
            MinWidth = OverflowWidth,

            // The native chevron spans the owner's complete height; shared command
            // button margins must not inset this generated overflow control.
            Margin = new Thickness(0),
            Height = double.NaN,
            MinHeight = 0,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Content = "»",
        };
        AttachOverflowButton(_overflowButton);
        Items.CollectionChanged += Items_CollectionChanged;
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
        {
            foreach (ToolbarComboBox combo in Items.OfType<ToolbarComboBox>())
            {
                ReleaseAutoSize(combo);
            }

            InvalidateMeasure();
        });
    }

    /// <summary>
    ///  Raised when the source item preferred sizes change the owner's preferred size.
    /// </summary>
    public event EventHandler? PreferredSizeChanged;

    /// <summary>
    ///  Gets the stable logical collection, including items currently in the overflow.
    /// </summary>
    [Content]
    public AvaloniaList<Control> Items { get; } = new() { ResetBehavior = ResetBehavior.Remove };

    /// <summary>
    ///  Gets the original Avalonia collection alias for existing toolbar consumers.
    /// </summary>
    public AvaloniaList<Control> Children => Items;

    /// <summary>
    ///  Gets or sets the owner's independently assigned menu font family.
    /// </summary>
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    /// <summary>
    ///  Gets or sets the owner's menu font size in device-independent pixels.
    /// </summary>
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }

    /// <summary>
    ///  Gets or sets the owner's menu font style.
    /// </summary>
    public FontStyle FontStyle { get => GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }

    /// <summary>
    ///  Gets or sets the owner's menu font weight.
    /// </summary>
    public FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }

    /// <summary>
    ///  Gets or sets the inherited item foreground.
    /// </summary>
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>
    ///  Gets or sets the owner's background.
    /// </summary>
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    /// <summary>
    ///  Gets or sets the source owner's display padding.
    /// </summary>
    public Thickness Padding { get => GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

    /// <summary>
    ///  Gets or sets the original ToolStrip renderer selection.
    /// </summary>
    public bool UseSystemVisualStyle { get => GetValue(UseSystemVisualStyleProperty); set => SetValue(UseSystemVisualStyleProperty, value); }

    /// <summary>
    ///  Gets or sets whether the source grip is painted and reserves display space.
    /// </summary>
    public bool GripVisible { get => GetValue(GripVisibleProperty); set => SetValue(GripVisibleProperty, value); }

    /// <summary>
    ///  Gets or sets the Professional renderer's raw SystemColors.ControlText grip role.
    /// </summary>
    public IBrush? GripDarkBrush { get => GetValue(GripDarkBrushProperty); set => SetValue(GripDarkBrushProperty, value); }

    /// <summary>
    ///  Gets or sets the Professional renderer's ColorTable.GripLight role.
    /// </summary>
    public IBrush? GripLightBrush { get => GetValue(GripLightBrushProperty); set => SetValue(GripLightBrushProperty, value); }

    /// <summary>
    ///  Gets or sets the source ToolStrip translation text.
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    ///  Gets the unconstrained source owner preferred size.
    /// </summary>
    public Size PreferredSize { get; private set; }

    /// <summary>
    ///  Gets whether the current split-stack layout has overflow items.
    /// </summary>
    public bool HasOverflow => OverflowItems.Count > 0;

    /// <summary>
    ///  Gets whether the actual overflow popup is open.
    /// </summary>
    public bool IsOverflowOpen => _popup.IsOpen;

    /// <summary>
    ///  Gets the source-order items whose current placement is overflow.
    /// </summary>
    public IReadOnlyList<Control> OverflowItems { get; private set; } = [];

    /// <summary>
    ///  Gets the current overflow visual parent.
    /// </summary>
    public Control OverflowContent => _overflowPresenter;

    /// <summary>
    ///  Gets or sets the named overflow button without replacing source command items.
    /// </summary>
    public Button OverflowButton
    {
        get => _overflowButton;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(value, _overflowButton))
            {
                return;
            }

            CloseOverflow();
            _mainPresenter.Remove(_overflowButton);
            _overflowButton.Click -= OverflowButton_Click;
            ReleaseOverflowValues();
            LogicalChildren.Remove(_overflowButton);
            _overflowButton = value;
            AttachOverflowButton(value);
            InvalidateMeasure();
        }
    }

    /// <summary>
    ///  Gets whether the source item stretches to its main owner's display height.
    /// </summary>
    public static bool GetItemAutoSize(Control control) => control.GetValue(ItemAutoSizeProperty);

    /// <summary>
    ///  Sets whether the source item stretches to its main owner's display height.
    /// </summary>
    public static void SetItemAutoSize(Control control, bool value) => control.SetValue(ItemAutoSizeProperty, value);

    /// <summary>
    ///  Gets the source height of an item whose AutoSize is false.
    /// </summary>
    public static double GetItemHeight(Control control) => control.GetValue(ItemHeightProperty);

    /// <summary>
    ///  Sets the source height of an item whose AutoSize is false.
    /// </summary>
    public static void SetItemHeight(Control control, double value) => control.SetValue(ItemHeightProperty, value);

    /// <summary>
    ///  Gets an original item-specific preferred height independent of its stretched bounds.
    /// </summary>
    public static double GetItemPreferredHeight(Control control) => control.GetValue(ItemPreferredHeightProperty);

    /// <summary>
    ///  Sets an original item-specific preferred height independent of its stretched bounds.
    /// </summary>
    public static void SetItemPreferredHeight(Control control, double value) => control.SetValue(ItemPreferredHeightProperty, value);

    /// <summary>
    ///  Gets whether the source item is aligned to the trailing edge of the strip.
    /// </summary>
    public static bool GetItemAlignTrailing(Control control) => control.GetValue(ItemAlignTrailingProperty);

    /// <summary>
    ///  Sets whether the source item is aligned to the trailing edge of the strip.
    /// </summary>
    public static void SetItemAlignTrailing(Control control, bool value) => control.SetValue(ItemAlignTrailingProperty, value);

    /// <summary>
    ///  Gets the source overflow policy.
    /// </summary>
    public static NativeToolStripItemOverflow GetItemOverflow(Control control) => control.GetValue(ItemOverflowProperty);

    /// <summary>
    ///  Sets the source overflow policy.
    /// </summary>
    public static void SetItemOverflow(Control control, NativeToolStripItemOverflow value) => control.SetValue(ItemOverflowProperty, value);

    /// <summary>
    ///  Gets whether the item represents an original ToolStripControlHost.
    /// </summary>
    public static bool GetItemIsControlHost(Control control) => control.GetValue(ItemIsControlHostProperty);

    /// <summary>
    ///  Sets whether the item preserves the source hosted-control font and parent-specific margins.
    /// </summary>
    public static void SetItemIsControlHost(Control control, bool value) => control.SetValue(ItemIsControlHostProperty, value);

    /// <summary>
    ///  Gets whether the item represents an original ToolStripSeparator.
    /// </summary>
    public static bool GetItemIsSeparator(Control control) => control.GetValue(ItemIsSeparatorProperty);

    /// <summary>
    ///  Sets whether the source separator is omitted from the overflow's displayed items.
    /// </summary>
    public static void SetItemIsSeparator(Control control, bool value) => control.SetValue(ItemIsSeparatorProperty, value);

    /// <summary>
    ///  Gets whether an autosized source ToolStripButton uses its native image/text preferred size.
    /// </summary>
    public static bool GetItemUseNativeButtonSize(Control control) => control.GetValue(ItemUseNativeButtonSizeProperty);

    /// <summary>
    ///  Sets native preferred sizing for a source-owned ToolStripButton without changing generic buttons.
    /// </summary>
    public static void SetItemUseNativeButtonSize(Control control, bool value) => control.SetValue(ItemUseNativeButtonSizeProperty, value);

    /// <summary>
    ///  Gets whether the source ToolStripEx retains its pre-opening owner state paint.
    /// </summary>
    public static bool GetFreezeDropDownOwnerPaint(Control control) => control.GetValue(FreezeDropDownOwnerPaintProperty);

    /// <summary>
    ///  Sets the source ToolStripEx dropdown owner's pre-opening state-paint contract.
    /// </summary>
    public static void SetFreezeDropDownOwnerPaint(Control control, bool value) => control.SetValue(FreezeDropDownOwnerPaintProperty, value);

    /// <summary>
    ///  Gets the current source split-stack placement without changing item visibility.
    /// </summary>
    public NativeToolStripItemPlacement GetItemPlacement(Control control)
        => _placements.GetValueOrDefault(control);

    /// <summary>
    ///  Gets the source current parent; the logical owner remains this strip.
    /// </summary>
    public Control? GetCurrentParent(Control control)
        => GetItemPlacement(control) switch
        {
            NativeToolStripItemPlacement.Main => this,
            NativeToolStripItemPlacement.Overflow => _overflowPresenter,
            _ => null,
        };

    internal TimeSpan GetOverflowToolTipDelay(Control control)
    {
        _toolTipHover.TryGetValue(control, out ToolTipHoverState? hover);
        if (Avalonia.Controls.ToolTip.GetIsOpen(control) || hover?.HasActiveHint == true)
        {
            return TimeSpan.Zero;
        }

        TimeSpan elapsed = hover is not null ? Stopwatch.GetElapsedTime(hover.EnteredAt) : TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(Math.Max(0, Avalonia.Controls.ToolTip.GetShowDelay(control) - elapsed.TotalMilliseconds));
    }

    internal long GetToolTipHoverEpoch(Control control)
        => _toolTipHover.GetValueOrDefault(control)?.EnteredAt ?? 0;

    /// <summary>
    ///  Opens the wrapped overflow with the same item instances.
    /// </summary>
    public void ShowOverflow()
    {
        if (!HasOverflow || _disposed || !IsEffectivelyVisible)
        {
            return;
        }

        _overflowPresenter.SetItems(OverflowItems);
        _overflowPresenter.InvalidateMeasure();
        _popup.PlacementTarget = OverflowButton;
        _popup.Placement = FlowDirection == FlowDirection.RightToLeft
            ? PlacementMode.BottomEdgeAlignedLeft : PlacementMode.BottomEdgeAlignedRight;
        _popup.IsOpen = true;
    }

    /// <summary>
    ///  Closes the overflow without modifying the source item collection.
    /// </summary>
    public void CloseOverflow() => _popup.IsOpen = false;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseOverflow();
        _popup.Opened -= Popup_Opened;
        _popup.Closed -= Popup_Closed;
        _popup.Child = null;
        LogicalChildren.Remove(_popup);
        Items.CollectionChanged -= Items_CollectionChanged;
        foreach (Control item in Items)
        {
            DetachItem(item);
        }

        _overflowPresenter.SetItems([]);
        _mainPresenter.SetItems([]);
        _overflowButton.Click -= OverflowButton_Click;
        ReleaseOverflowValues();
        LogicalChildren.Remove(_overflowButton);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background ?? Brushes.Transparent, new Rect(Bounds.Size));
        RenderGrip(context);
        base.Render(context);
    }

    private void RenderGrip(DrawingContext context)
    {
        if (!GripVisible)
        {
            return;
        }

        // GripEnabled=false in ToolStripEx disables dragging, not painting. Keep
        // the existing source reserve and paint directly, without an input child.
        int height = (int)Pixel(Bounds.Height);
        bool rightToLeft = FlowDirection == FlowDirection.RightToLeft;
        double left = rightToLeft ? Math.Max(0, Pixel(Bounds.Width) - VisualStyleGripWidth) : 0;
        using (context.PushClip(new Rect(left, 0, VisualStyleGripWidth, height)))
        {
            if (UseSystemVisualStyle)
            {
                // ToolStripSystemRenderer rounds its vertical part height to4.
                // Native REBAR/GRIPPER metadata specifies a5x4 tile, no margins.
                int renderedHeight = Math.Max(0, ((height - 2) / 4) * 4);
                int top = Math.Max(0, (height - renderedHeight - 2) / 2);
                for (int y = top; y < top + renderedHeight; y += 4)
                {
                    context.FillRectangle(SystemGripLight, new Rect(left + 1, y, 2, 1));
                    context.FillRectangle(SystemGripLight, new Rect(left + 1, y + 1, 1, 1));
                    context.FillRectangle(SystemGripMiddle, new Rect(left + 2, y + 1, 1, 1));
                    context.FillRectangle(SystemGripShadow, new Rect(left + 3, y + 1, 1, 1));
                }

                return;
            }

            // ToolStripProfessionalRenderer: GripPadding=4, two-pixel dots every4.
            int count = Math.Max(0, (height - 8) / 4);
            int lightX = (VisualStyleGripWidth / 2) - (rightToLeft ? 1 : 0);
            int darkX = lightX + (rightToLeft ? 1 : -1);
            for (int index = 0; index < count; index++)
            {
                int y = 5 + (index * 4);
                context.FillRectangle(GripLightBrush ?? Brushes.Transparent, new Rect(left + lightX, y, 2, 2));
                context.FillRectangle(GripDarkBrush ?? Brushes.Transparent, new Rect(left + darkX, y - 1, 2, 2));
            }
        }
    }

    protected override bool BypassFlowDirectionPolicies => true;

    protected override Size MeasureOverride(Size availableSize)
    {
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        double menuTextHeight = WinFormsTextMeasurer.GetSystemMenuTextHeight(scale);
        _measuring = true;
        try
        {
            foreach (Control item in Items)
            {
                double fixedHeight = GetItemHeight(item);
                if (item is ToolbarComboBox && !GetItemAutoSize(item))
                {
                    // The hosted native ComboBox has an intrinsic preferred height, even when
                    // the source ToolStripComboBox item has a shorter explicit Bounds.Height.
                    fixedHeight = menuTextHeight + (8 / scale);
                }

                ApplyItemAutoSize(item, fixedHeight);
                ApplyControlHostMargin(item, GetItemPlacement(item) == NativeToolStripItemPlacement.Overflow);
                ApplyScaledFixedWidth(item, scale);
                item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Thickness margin = item.Margin;
                double preferredHeight = GetItemPreferredHeight(item);
                double preferredWidth = item.DesiredSize.Width - margin.Left - margin.Right;
                if (_scaledWidthValues.TryGetValue(item, out var scaledWidth))
                {
                    // The fixed chrome widths were already rounded in device pixels.
                    preferredWidth = scaledWidth.Width;
                }
                else
                {
                    preferredWidth = GetScaledItemWidth(item, Pixel(preferredWidth), scale);
                }

                _preferredSizes[item] = new Size(preferredWidth,
                    GetItemAutoSize(item)
                        ? Pixel(double.IsNaN(preferredHeight) ? item.DesiredSize.Height - margin.Top - margin.Bottom : preferredHeight)
                        : fixedHeight);
                if (GetItemAutoSize(item) && item is Label { Content: string caption } label)
                {
                    // ToolStripLabel preferred text includes TextRenderer's native
                    // overhang, unlike the framework Label's natural caption allocation.
                    string display = TranslationCompat.GetConvertMnemonics(label)
                        ? AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(caption) : caption;
                    Size measured = WinFormsTextMeasurer.MeasureDisplayText(label, display);
                    _preferredSizes[item] = new Size(Pixel(measured.Width + label.Padding.Left + label.Padding.Right),
                        Pixel(double.IsNaN(preferredHeight) ? measured.Height + label.Padding.Top + label.Padding.Bottom : preferredHeight));
                }

                if (GetItemAutoSize(item) && GetItemUseNativeButtonSize(item) && item is IconButton button)
                {
                    // ToolStripButton's image/text layout has its own border allowance,
                    // independent of the generic Avalonia button template's preferred size.
                    string text = button.Classes.Contains("gitextensions-icon-only") ? string.Empty : button.Content as string ?? string.Empty;
                    string display = TranslationCompat.GetConvertMnemonics(button)
                        ? AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(text) : text;
                    Size measured = display.Length == 0 ? default
                        : WinFormsTextMeasurer.MeasureDisplayText(button, display);
                    double imageSize = button.Icon is null ? 0 : ItemImageSize;
                    _preferredSizes[item] = new Size(Math.Max(StandardButtonWidth, Pixel(measured.Width + imageSize + (2 * ItemBorderSize))),
                        Pixel(Math.Max(measured.Height, imageSize) + (2 * ItemBorderSize)));
                }

                if (scale != 1)
                {
                    Size size = _preferredSizes[item];
                    _preferredSizes[item] = new Size(size.Width, GetNativeItemHeight(item, size.Height, scale, menuTextHeight));
                }
            }
        }
        finally
        {
            _measuring = false;
        }

        Control[] participating = Items.Where(item => item.IsVisible).ToArray();
        double width = participating.Length == 0 ? Math.Max(0, DefaultWidth - Padding.Left - Padding.Right) : 0;
        double height = (DefaultHeight / scale) - Padding.Top - Padding.Bottom;
        foreach (Control item in participating.Where(item => GetItemOverflow(item) != NativeToolStripItemOverflow.Always))
        {
            Size itemSize = _preferredSizes[item];

            // GetPreferredSizeHorizontal uses the item's current parent margin. A hosted
            // ComboBox in the overflow therefore contributes its popup margin even while
            // that popup is closed; the owner row follows those actual preferred dimensions.
            Thickness margin = item.Margin;
            width += itemSize.Width + margin.Left + margin.Right;
            height = Math.Max(height, itemSize.Height + RoundDeviceMargin(margin.Top, scale) + RoundDeviceMargin(margin.Bottom, scale));
        }

        width += participating.Any(item => GetItemOverflow(item) == NativeToolStripItemOverflow.Always) ? OverflowWidth : 2;
        Size preferred = new(width + (GripVisible ? VisualStyleGripWidth : 0) + Padding.Left + Padding.Right,
            Math.Max(0, height) + Padding.Top + Padding.Bottom);
        if (PreferredSize != preferred)
        {
            PreferredSize = preferred;
            InvalidateArrange();
            PreferredSizeChanged?.Invoke(this, EventArgs.Empty);
        }

        _mainPresenter.Measure(availableSize);
        return new Size(Math.Min(preferred.Width, availableSize.Width), preferred.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double scale = WinFormsTextMeasurer.GetRenderScaling(this);
        double width = Pixel(finalSize.Width);
        double height = Math.Round(finalSize.Height * scale) / scale;
        bool rightToLeft = FlowDirection == FlowDirection.RightToLeft;
        double gripWidth = GripVisible ? VisualStyleGripWidth : 0;
        Rect display = new(Padding.Left + (rightToLeft ? 0 : gripWidth), Padding.Top,
            Math.Max(0, width - Padding.Left - Padding.Right - gripWidth),
            Math.Max(0, height - Padding.Top - Padding.Bottom));
        CalculatePlacements(display.Width);
        bool currentParentMarginChanged = false;
        _measuring = true;
        try
        {
            foreach (Control item in Items)
            {
                currentParentMarginChanged |= ApplyControlHostMargin(item, GetItemPlacement(item) == NativeToolStripItemPlacement.Overflow);
            }
        }
        finally
        {
            _measuring = false;
        }

        if (currentParentMarginChanged)
        {
            // Closed overflow items have no visual parent to propagate Margin's measure
            // invalidation. The source owner still recalculates its current preferred size.
            InvalidateMeasure();
        }

        Control[] main = Items.Where(item => item.IsVisible && GetItemPlacement(item) == NativeToolStripItemPlacement.Main).ToArray();
        Control[] overflow = Items.Where(item => item.IsVisible && GetItemPlacement(item) == NativeToolStripItemPlacement.Overflow).ToArray();
        OverflowItems = overflow;
        OverflowButton.IsVisible = overflow.Length > 0;
        if (!HasOverflow)
        {
            CloseOverflow();
        }

        _overflowPresenter.SetItems(_popup.IsOpen ? overflow : []);
        _mainPresenter.SetItems(HasOverflow ? [.. main, OverflowButton] : main);
        double left = rightToLeft && HasOverflow ? Math.Max(display.Left, OverflowWidth) : display.Left;
        double right = !rightToLeft && HasOverflow ? Math.Min(display.Right, width - OverflowWidth) : display.Right;
        foreach (Control item in main)
        {
            Thickness margin = item.Margin;
            Size source = _preferredSizes[item];
            double top = RoundDeviceMargin(margin.Top, scale);
            double bottom = RoundDeviceMargin(margin.Bottom, scale);
            double itemHeight = GetItemAutoSize(item) ? Math.Max(0, display.Height - top - bottom) : source.Height;
            double y = GetItemAutoSize(item) ? display.Top + top : display.Top + ((int)((display.Height - itemHeight) * scale / 2) / scale);
            bool alignRight = rightToLeft != GetItemAlignTrailing(item);
            double itemX;
            if (alignRight)
            {
                itemX = right - margin.Right - source.Width;
                right = itemX - margin.Left;
            }
            else
            {
                itemX = left + margin.Left;
                left = itemX + source.Width + margin.Right;
            }

            _mainPresenter.SetBounds(item, new Rect(itemX, y, source.Width, itemHeight));
        }

        if (HasOverflow)
        {
            _mainPresenter.SetBounds(OverflowButton, new Rect(rightToLeft ? 0 : Math.Max(0, width - OverflowWidth), 0, OverflowWidth, height));
        }

        _mainPresenter.Arrange(new Rect(finalSize));
        _overflowPresenter.InvalidateMeasure();
        return finalSize;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible)
        {
            CloseOverflow();
        }
        else if (change.Property == UseSystemVisualStyleProperty)
        {
            _overflowPresenter.UpdateRenderer();
        }

        if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty
            || change.Property == FontStyleProperty || change.Property == FontWeightProperty
            || change.Property == FlowDirectionProperty || change.Property == PaddingProperty
            || change.Property == GripVisibleProperty)
        {
            if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty
                || change.Property == FontStyleProperty || change.Property == FontWeightProperty)
            {
                _measuring = true;
                try
                {
                    foreach (Control item in Items)
                    {
                        ReleaseAutoSize(item);
                    }
                }
                finally
                {
                    _measuring = false;
                }
            }

            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseOverflow();
        base.OnDetachedFromVisualTree(e);
    }

    internal Size GetItemPreferredSize(Control item) => _preferredSizes.GetValueOrDefault(item);

    private static double RoundDeviceMargin(double margin, double scale) => Math.Round(margin * scale) / scale;

    private static double GetNativeItemHeight(Control item, double preferredHeight, double scale, double menuTextHeight)
    {
        if (GetItemIsSeparator(item))
        {
            // ToolStripSeparator.GetPreferredSize returns a fixed 6 by 23 device pixels.
            return 23 / scale;
        }

        if (GetItemAutoSize(item) && item is ContentControl content && item.Classes.Contains("gitextensions-toolbar-button"))
        {
            string caption = item.Classes.Contains("gitextensions-icon-only") ? string.Empty : content.Content as string ?? string.Empty;
            double textHeight = 0;
            if (caption.Length != 0)
            {
                bool defaultFont = content.FontFamily == DefaultMenuFontFamily && content.FontSize == DefaultMenuFontSize
                    && content.FontStyle == FontStyle.Normal && content.FontWeight == FontWeight.Normal;
                textHeight = defaultFont ? menuTextHeight
                    : Math.Round(WinFormsTextMeasurer.MeasureTextRenderer(content, AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(caption), scale).Height * scale) / scale;
            }

            double imageHeight = Math.Round(ItemImageSize * scale) / scale;
            return Math.Max(textHeight, imageHeight) + ((2 * ItemBorderSize) / scale);
        }

        return Math.Round(preferredHeight * scale) / scale;
    }

    private static double Pixel(double value) => Math.Max(0, Math.Ceiling(value));

    internal static NativeToolStrip? GetOpenOverflowOwner(Control control)
        => control.FindLogicalAncestorOfType<NativeToolStrip>() is { IsOverflowOpen: true } strip ? strip : null;

    private static void ToolTipPointerPressed(ToolTip tip, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(tip).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && GetOpenOverflowOwner(tip) is { } strip)
        {
            // A native hint-covered press dismisses both menus without invoking the
            // obscured command. Keep the actual hint hit and its event untouched.
            strip.CloseOverflow();
        }
    }

    private void AttachOverflowButton(Button button)
    {
        LogicalChildren.Add(button);

        // ToolStripOverflowButton opens on the owner's left mouse-down; the
        // framework Press mode leaves its first release inert. Its named Button
        // and existing keyboard/access-key Click route remain the same instances.
        _overflowValues =
        [
            button.SetValue(Button.ClickModeProperty, ClickMode.Press, BindingPriority.StyleTrigger),
            button.SetValue(HeightProperty, double.NaN, BindingPriority.StyleTrigger),
            button.SetValue(MinHeightProperty, 0d, BindingPriority.StyleTrigger),
            button.SetValue(VerticalAlignmentProperty, Avalonia.Layout.VerticalAlignment.Stretch, BindingPriority.StyleTrigger),
            button.SetValue(HorizontalAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Stretch, BindingPriority.StyleTrigger),
        ];
        button.Click += OverflowButton_Click;
        _popup.PlacementTarget = button;

        // The chevron remains interactive underneath light dismissal so a second
        // press closes its open dropdown rather than being swallowed by the overlay.
        _popup.OverlayInputPassThroughElement = button;
    }

    private void ReleaseOverflowValues()
    {
        foreach (IDisposable? value in _overflowValues)
        {
            value?.Dispose();
        }

        _overflowValues = [];
    }

    private void OverflowButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_popup.IsOpen)
        {
            CloseOverflow();
        }
        else
        {
            ShowOverflow();
        }
    }

    private void Popup_Opened(object? sender, EventArgs e)
        => _overflowDismissal = MenuPopup.HandleDismissalFromOwner(this, _overflowPresenter, DismissOverflowFromOwner);

    private void Popup_Closed(object? sender, EventArgs e)
    {
        _overflowDismissal?.Dispose();
        _overflowDismissal = null;
        _overflowPresenter.SetItems([]);
    }

    private bool DismissOverflowFromOwner()
    {
        if (!_popup.IsOpen)
        {
            return false;
        }

        foreach (Control item in OverflowItems)
        {
            FlyoutBase? flyout = item switch
            {
                DropDownButton button => button.Flyout,
                SplitButton button => button.Flyout,
                _ => null,
            };
            if (flyout is PopupFlyoutBase { IsOpen: true } child)
            {
                child.Hide();
                return true;
            }
        }

        CloseOverflow();
        return true;
    }

    private void Items_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (Control item in e.OldItems)
            {
                if (!Items.Contains(item))
                {
                    DetachItem(item);
                }
            }
        }

        if (e.NewItems is not null)
        {
            foreach (Control item in e.NewItems)
            {
                if (!LogicalChildren.Contains(item))
                {
                    LogicalChildren.Add(item);
                    item.PropertyChanged += Item_PropertyChanged;
                    item.AddHandler(Button.ClickEvent, Item_Click, RoutingStrategies.Bubble);
                    item.AddHandler(SplitButton.ClickEvent, Item_Click, RoutingStrategies.Bubble);
                }
            }
        }

        InvalidateMeasure();
        InvalidateArrange();
    }

    private void DetachItem(Control item)
    {
        _mainPresenter.Remove(item);
        _overflowPresenter.Remove(item);
        item.PropertyChanged -= Item_PropertyChanged;
        item.RemoveHandler(Button.ClickEvent, Item_Click);
        item.RemoveHandler(SplitButton.ClickEvent, Item_Click);
        LogicalChildren.Remove(item);
        _preferredSizes.Remove(item);
        _placements.Remove(item);
        _pendingControlHostMargins.Remove(item);
        _toolTipHover.Remove(item);
        ReleaseAutoSize(item);
        ReleaseScaledFixedWidth(item);
        ReleaseControlHostMargin(item);
    }

    // An undocked ToolStrip sizes its items individually in device pixels before stacking them.
    internal static void ConfigureOverlay(Border toolbar, ComboBox comboBox)
    {
        double rightGap = toolbar.Margin.Right;
        double comboWidth = comboBox.Width;
        WinFormsTextMeasurer.ObserveRenderScaling(toolbar, UpdateLayoutMetrics);

        // Overlay commands are ToolStrip items, so a pointer press must not move focus to a button
        // that disappears on pointer exit. Hosted controls still take focus normally.
        toolbar.GettingFocus += (_, e) =>
        {
            if (e.NavigationMethod == NavigationMethod.Pointer && e.NewFocusedElement is Button button && button.Parent == toolbar.Child)
            {
                e.TryCancel();
            }
        };

        void UpdateLayoutMetrics()
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(toolbar);
            double height = Math.Round(DefaultHeight * scale);
            double top = Math.Round(scale);
            double bottom = Math.Round(2 * scale);

            // The location offset, fixed host width and separator thickness are already device pixels.
            toolbar.Margin = new Thickness(0, 0, rightGap / scale, 0);
            toolbar.Height = height / scale;

            // GetPreferredSizeHorizontal reserves two pixels in addition to the trailing padding.
            toolbar.Padding = new Thickness(0, 0, (Math.Round(2 * scale) + Math.Round(scale)) / scale, 0);
            comboBox.Width = comboWidth / scale;
            comboBox.Height = comboBox.MinHeight = height / scale;
            comboBox.Margin = new Thickness(top / scale, 0, top / scale, 0);
            foreach (Control item in ((StackPanel)toolbar.Child!).Children)
            {
                if (item is Separator)
                {
                    item.Width = GetSeparatorWidth(scale);
                    item.Height = height / scale;
                }
                else if (item is Button)
                {
                    item.Width = item.MinWidth = GetStandardButtonWidth(scale);
                    item.Height = item.MinHeight = (height - top - bottom) / scale;
                    item.Margin = new Thickness(0, top / scale, 0, bottom / scale);
                }
            }
        }
    }

    // A fixed-image ToolStrip stacks individually rounded physical item sizes.
    internal static void ConfigureFixedImageToolbar(StackPanel toolbar)
    {
        WinFormsTextMeasurer.ObserveRenderScaling(toolbar, UpdateLayoutMetrics);

        void UpdateLayoutMetrics()
        {
            double scale = WinFormsTextMeasurer.GetRenderScaling(toolbar);
            double top = Math.Round(scale);
            double bottom = Math.Round(2 * scale);
            double image = Math.Round(ItemImageSize * scale);
            double itemHeight = Math.Max(DefaultHeight - 3, image + (2 * ItemBorderSize));
            toolbar.Height = (itemHeight + top + bottom) / scale;
            foreach (Control item in toolbar.Children)
            {
                if (item is Separator)
                {
                    item.Width = GetSeparatorWidth(scale);
                    item.Height = toolbar.Height;
                    continue;
                }

                double? width = item switch
                {
                    IconSplitButton => (image / scale) + GetSplitButtonChromeWidth(scale),
                    IconDropDownButton dropdown => NativeToolStripDropDownButtonContent.GetPreferredSize(dropdown, scale).Width,
                    Button => GetStandardButtonWidth(scale),
                    _ => null,
                };
                if (width is not double itemWidth)
                {
                    continue;
                }

                item.Width = item.MinWidth = itemWidth;
                item.Height = item.MinHeight = itemHeight / scale;
                item.Margin = new Thickness(0, top / scale, 0, bottom / scale);
            }
        }
    }

    internal static int GetSplitButtonDropDownWidth(double scale) => (int)Math.Round(SplitButtonArrowWidth * scale);

    internal static double GetSplitButtonDividerWidth(double scale) => SplitButtonDividerWidth / scale;

    private static double GetStandardButtonWidth(double scale) => Math.Round(StandardButtonWidth * scale) / scale;

    private static double GetSeparatorWidth(double scale) => SeparatorWidth / scale;

    private static double GetSplitButtonChromeWidth(double scale)
        => (GetSplitButtonDropDownWidth(scale) + (2 * ItemBorderSize) + SplitButtonDividerWidth) / scale;

    private static double GetScaledItemWidth(Control item, double width, double scale)
    {
        if (scale == 1 || !GetItemAutoSize(item))
        {
            return width;
        }

        if (GetItemIsSeparator(item))
        {
            // ToolStripSeparator keeps its preferred thickness in device pixels.
            return width / scale;
        }

        if (item is NativeToolStripSplitButton { UseNativeToolStripLayout: true })
        {
            // WinForms scales the drop-down arrow and keeps the item borders and
            // divider as device pixels. The primary content still follows the host DPI.
            int fixedWidth = (2 * ItemBorderSize) + SplitButtonDividerWidth;
            return Math.Max(0, width - SplitButtonArrowWidth - fixedWidth + GetSplitButtonChromeWidth(scale));
        }

        if (item is IconDropDownButton { UseNativeToolStripLayout: true } dropdown)
        {
            return NativeToolStripDropDownButtonContent.GetPreferredSize(dropdown, scale).Width;
        }

        return width;
    }

    private void ApplyScaledFixedWidth(Control item, double scale)
    {
        double width = item.Width;
        double scaledWidth = GetScaledItemWidth(item, width, scale);
        if (double.IsNaN(width) || width == scaledWidth)
        {
            ReleaseScaledFixedWidth(item);
            return;
        }

        if (_scaledWidthValues.TryGetValue(item, out var existing) && existing.Width == scaledWidth)
        {
            return;
        }

        ReleaseScaledFixedWidth(item);
        IDisposable? value = item.SetValue(MaxWidthProperty, scaledWidth, BindingPriority.StyleTrigger);
        _scaledWidthValues[item] = (scaledWidth, value);
    }

    private void ReleaseScaledFixedWidth(Control item)
    {
        if (_scaledWidthValues.Remove(item, out var constraint))
        {
            constraint.Value?.Dispose();
        }
    }

    private void ApplyItemAutoSize(Control item, double fixedHeight)
    {
        if (_autoSizeValues.ContainsKey(item))
        {
            return;
        }

        List<IDisposable?> values =
        [
            item.SetValue(HeightProperty, GetItemAutoSize(item) ? double.NaN : fixedHeight, BindingPriority.StyleTrigger),
            item.SetValue(MinHeightProperty, 0d, BindingPriority.StyleTrigger),
            item.SetValue(VerticalAlignmentProperty, Avalonia.Layout.VerticalAlignment.Stretch, BindingPriority.StyleTrigger),
            item.SetValue(HorizontalAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Stretch, BindingPriority.StyleTrigger),
        ];
        if (item is NativeToolStripSplitButton or IconDropDownButton)
        {
            // ToolStripEx disables its HWND redraw during DropDownOpening. Retain the
            // owner's pre-opening state paint, without introducing a bitmap snapshot.
            values.Add(item.SetValue(FreezeDropDownOwnerPaintProperty, true, BindingPriority.StyleTrigger));
        }

        if (item is TemplatedControl control)
        {
            // The source item inherits ToolStrip.Font, not the application's generic
            // control-font style. ToolStripComboBox constructs its own menu-default
            // font independently of an assigned owner font. Local fonts retain precedence.
            bool controlHost = GetItemIsControlHost(item);
            values.Add(control.SetValue(TemplatedControl.FontFamilyProperty, controlHost ? DefaultMenuFontFamily : FontFamily, BindingPriority.StyleTrigger));
            values.Add(control.SetValue(TemplatedControl.FontSizeProperty, controlHost ? DefaultMenuFontSize : FontSize, BindingPriority.StyleTrigger));
            values.Add(control.SetValue(TemplatedControl.FontStyleProperty, controlHost ? FontStyle.Normal : FontStyle, BindingPriority.StyleTrigger));
            values.Add(control.SetValue(TemplatedControl.FontWeightProperty, controlHost ? FontWeight.Normal : FontWeight, BindingPriority.StyleTrigger));
        }

        _autoSizeValues[item] = values.ToArray();
    }

    private void ReleaseAutoSize(Control item)
    {
        if (_autoSizeValues.Remove(item, out IDisposable?[]? values))
        {
            foreach (IDisposable? value in values)
            {
                value?.Dispose();
            }
        }
    }

    private bool ApplyControlHostMargin(Control item, bool overflow)
    {
        if (!GetItemIsControlHost(item))
        {
            return false;
        }

        if (!_controlHostMarginValues.TryGetValue(item, out (bool Overflow, IDisposable? Value) current))
        {
            current = (false, item.SetValue(MarginProperty, ControlHostMainMargin, BindingPriority.StyleTrigger));
            _controlHostMarginValues[item] = current;
        }

        if (current.Overflow == overflow)
        {
            return false;
        }

        // Source CurrentParent changes even before the overflow is shown. Its public
        // margin also contributes to the owner's next preferred-size measurement.
        Thickness previousMargin = item.Margin;
        current.Value?.Dispose();
        _controlHostMarginValues[item] = (overflow,
            item.SetValue(MarginProperty, overflow ? ControlHostOverflowMargin : ControlHostMainMargin, BindingPriority.StyleTrigger));
        return previousMargin != item.Margin;
    }

    private void ReleaseControlHostMargin(Control item)
    {
        if (_controlHostMarginValues.Remove(item, out (bool Overflow, IDisposable? Value) current))
        {
            current.Value?.Dispose();
        }
    }

    private void Item_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is Control owner && (owner is NativeToolStripSplitButton or IconDropDownButton))
        {
            if (e.Property == IsPointerOverProperty)
            {
                if (owner.IsPointerOver)
                {
                    _toolTipHover[owner] = new ToolTipHoverState(Stopwatch.GetTimestamp());
                }
                else
                {
                    _toolTipHover.Remove(owner);
                }
            }
            else if (e.Property == Avalonia.Controls.ToolTip.IsOpenProperty && owner.IsPointerOver && Avalonia.Controls.ToolTip.GetIsOpen(owner))
            {
                if (!_toolTipHover.TryGetValue(owner, out ToolTipHoverState? hover))
                {
                    hover = new ToolTipHoverState(Stopwatch.GetTimestamp());
                    _toolTipHover.Add(owner, hover);
                }

                // Native ToolStrip retains its active tooltip item until mouse leave,
                // including after the window auto-pops or an explicit Hide request.
                hover.HasActiveHint = true;
            }
        }

        if (_measuring || sender is not Control item || e.Property == BoundsProperty)
        {
            return;
        }

        if (e.Property == ItemAutoSizeProperty || e.Property == ItemHeightProperty || e.Property == ItemIsControlHostProperty)
        {
            _measuring = true;
            try
            {
                ReleaseAutoSize(item);
                if (e.Property == ItemIsControlHostProperty)
                {
                    ReleaseControlHostMargin(item);
                }
            }
            finally
            {
                _measuring = false;
            }
        }

        if (e.Property == MarginProperty && GetItemIsControlHost(item))
        {
            ResetControlHostMarginAfterPropertyChange(item);
        }

        if (e.Property != IsPointerOverProperty && e.Property != IsFocusedProperty)
        {
            InvalidateMeasure();
            InvalidateArrange();
        }
    }

    private void ResetControlHostMarginAfterPropertyChange(Control item)
    {
        if (!_pendingControlHostMargins.Add(item))
        {
            return;
        }

        // A margin notification can arrive inside Avalonia's style-frame iteration.
        // Dispose value entries only after that evaluation has returned.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_pendingControlHostMargins.Remove(item) || _disposed || !Items.Contains(item))
            {
                return;
            }

            _measuring = true;
            try
            {
                ReleaseControlHostMargin(item);
            }
            finally
            {
                _measuring = false;
            }

            InvalidateMeasure();
        });
    }

    private void Item_Click(object? sender, RoutedEventArgs e)
    {
        if (!_popup.IsOpen || sender is not Control item || GetItemPlacement(item) != NativeToolStripItemPlacement.Overflow)
        {
            return;
        }

        // ToolStripSplitButton.DismissWhenClicked remains false while its own drop-down
        // is open. Preserve that command's existing Flyout rather than closing its parent.
        if (item is SplitButton { Flyout.IsOpen: true } || item is DropDownButton { Flyout.IsOpen: true })
        {
            return;
        }

        CloseOverflow();
    }

    private void CalculatePlacements(double availableWidth)
    {
        _placements.Clear();
        double currentWidth = 0;
        bool overflowRequired = false;
        int backward = -1;
        for (int forward = 0; forward < Items.Count; forward++)
        {
            Control item = Items[forward];
            if (!item.IsVisible)
            {
                continue;
            }

            if (GetItemOverflow(item) == NativeToolStripItemOverflow.Always)
            {
                overflowRequired = true;
                _placements[item] = NativeToolStripItemPlacement.Overflow;
                continue;
            }

            if (GetItemPlacement(item) == NativeToolStripItemPlacement.Overflow)
            {
                continue;
            }

            currentWidth += ItemWidth(item);
            double overflowWidth = overflowRequired ? OverflowWidth : 0;
            if (currentWidth <= availableWidth - overflowWidth)
            {
                continue;
            }

            double required = currentWidth + overflowWidth - availableWidth;
            double recovered = 0;
            backward = backward < 0 ? Items.Count - 1 : backward - 1;
            for (; backward >= 0; backward--)
            {
                Control candidate = Items[backward];
                if (!candidate.IsVisible)
                {
                    continue;
                }

                if (GetItemOverflow(candidate) == NativeToolStripItemOverflow.AsNeeded
                    && GetItemPlacement(candidate) != NativeToolStripItemPlacement.Overflow)
                {
                    if (backward <= forward)
                    {
                        recovered += ItemWidth(candidate);
                    }

                    _placements[candidate] = NativeToolStripItemPlacement.Overflow;
                    if (!overflowRequired)
                    {
                        required += OverflowWidth;
                        overflowRequired = true;
                    }
                }

                // The source backward walker deliberately uses strict greater-than.
                if (recovered > required)
                {
                    break;
                }
            }

            currentWidth -= recovered;
        }

        foreach (Control item in Items.Where(item => item.IsVisible))
        {
            if (GetItemPlacement(item) == NativeToolStripItemPlacement.None)
            {
                _placements[item] = NativeToolStripItemPlacement.Main;
            }
        }
    }

    private double ItemWidth(Control item)
    {
        Thickness margin = item.Margin;
        return _preferredSizes[item].Width + margin.Left + margin.Right;
    }

    private sealed class ToolTipHoverState(long enteredAt)
    {
        internal long EnteredAt { get; } = enteredAt;

        internal bool HasActiveHint { get; set; }
    }
}

/// <summary>
///  Defines the source ToolStrip item overflow policy.
/// </summary>
public enum NativeToolStripItemOverflow
{
    /// <summary>
    ///  Moves the item only when the source split-stack layout requires space.
    /// </summary>
    AsNeeded,

    /// <summary>
    ///  Always places the item in the overflow.
    /// </summary>
    Always,

    /// <summary>
    ///  Keeps the item on the main owner.
    /// </summary>
    Never,
}

/// <summary>
///  Identifies the source current parent placement.
/// </summary>
public enum NativeToolStripItemPlacement
{
    /// <summary>
    ///  The item does not participate in the current layout.
    /// </summary>
    None,

    /// <summary>
    ///  The item is displayed on the main owner.
    /// </summary>
    Main,

    /// <summary>
    ///  The item belongs to the wrapped overflow.
    /// </summary>
    Overflow,
}

internal class NativeToolStripPresenter : Control
{
    private readonly Dictionary<Control, Rect> _bounds = new(ReferenceEqualityComparer.Instance);

    protected override bool BypassFlowDirectionPolicies => true;

    public void SetItems(IReadOnlyList<Control> items)
    {
        foreach (Control existing in VisualChildren.OfType<Control>().Where(item => !items.Contains(item)).ToArray())
        {
            Remove(existing);
        }

        for (int index = 0; index < items.Count; index++)
        {
            Control item = items[index];
            if (item.GetVisualParent() is NativeToolStripPresenter previous && !ReferenceEquals(previous, this))
            {
                previous.Remove(item);
            }

            if (!VisualChildren.Contains(item))
            {
                VisualChildren.Insert(index, item);
            }
            else if (VisualChildren.IndexOf(item) != index)
            {
                VisualChildren.Move(VisualChildren.IndexOf(item), index);
            }
        }
    }

    public void Remove(Control item)
    {
        VisualChildren.Remove(item);
        _bounds.Remove(item);
    }

    public void SetBounds(Control item, Rect bounds)
    {
        if (!_bounds.TryGetValue(item, out Rect previous) || previous != bounds)
        {
            _bounds[item] = bounds;

            // Item rectangles can change while this presenter's own arranged size stays unchanged.
            InvalidateArrange();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => default;

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (Control item in VisualChildren.OfType<Control>())
        {
            if (_bounds.TryGetValue(item, out Rect bounds))
            {
                Thickness margin = item.Margin;
                item.Arrange(new Rect(bounds.X - margin.Left, bounds.Y - margin.Top,
                    bounds.Width + margin.Left + margin.Right, bounds.Height + margin.Top + margin.Bottom));
            }
        }

        return finalSize;
    }
}

internal sealed class NativeToolStripOverflowPresenter : NativeToolStripPresenter
{
    private const int PreferredWidthConstraint = 200;
    private readonly NativeToolStrip _owner;
    private readonly Thickness _sourcePadding = new(1, 2, 1, 2);
    private IReadOnlyList<Control> _items = [];

    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<NativeToolStripOverflowPresenter>();
    public static readonly StyledProperty<IBrush?> BorderBrushProperty = Border.BorderBrushProperty.AddOwner<NativeToolStripOverflowPresenter>();

    static NativeToolStripOverflowPresenter()
    {
        AffectsRender<NativeToolStripOverflowPresenter>(BackgroundProperty, BorderBrushProperty);
    }

    public NativeToolStripOverflowPresenter(NativeToolStrip owner)
    {
        _owner = owner;
        UpdateRenderer();
        KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Key == Key.Escape)
            {
                _owner.CloseOverflow();
                e.Handled = true;
            }
        };
    }

    internal void UpdateRenderer()
    {
        // Professional paints the overflow as a dropdown, while System uses the control colors.
        this[!BackgroundProperty] = new DynamicResourceExtension(_owner.UseSystemVisualStyle
            ? "GitExtensionsKnownColorControlBrush" : "GitExtensionsMenuRenderedBackgroundBrush");
        this[!BorderBrushProperty] = new DynamicResourceExtension(_owner.UseSystemVisualStyle
            ? "GitExtensionsKnownColorControlDarkBrush" : "GitExtensionsMenuRenderedBorderBrush");
    }

    public new void SetItems(IReadOnlyList<Control> items)
    {
        // ToolStripOverflow's DisplayedItems excludes separators while their source
        // Items membership and Overflow placement remain unchanged.
        _items = items.Where(item => !NativeToolStrip.GetItemIsSeparator(item)).ToArray();
        base.SetItems(_items);
    }

    public override void Render(DrawingContext context)
    {
        IBrush background = GetValue(BackgroundProperty) ?? Brushes.Transparent;
        IBrush border = GetValue(BorderBrushProperty) ?? Brushes.Transparent;
        context.FillRectangle(background, new Rect(Bounds.Size));
        context.FillRectangle(border, new Rect(0, 0, Bounds.Width, 1));
        context.FillRectangle(border, new Rect(0, Math.Max(0, Bounds.Height - 1), Bounds.Width, 1));
        context.FillRectangle(border, new Rect(0, 0, 1, Bounds.Height));
        context.FillRectangle(border, new Rect(Math.Max(0, Bounds.Width - 1), 0, 1, Bounds.Height));
        base.Render(context);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // ToolStripOverflow.GetPreferredSize sets the proposed width to 200 device pixels at every DPI.
        double width = (PreferredWidthConstraint / WinFormsTextMeasurer.GetRenderScaling(_owner)) - _sourcePadding.Left - _sourcePadding.Right;

        // FlowLayout.GetPreferredSize makes a second pass if an oversized first item
        // exceeded its constraint, so even an item wider than the constraint fits.
        Size first = LayoutRows(width, arrange: false);
        Size measured = first.Width > width
            ? LayoutRows(first.Width, arrange: false) : first;
        return measured + new Size(_sourcePadding.Left + _sourcePadding.Right, _sourcePadding.Top + _sourcePadding.Bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(Math.Max(0, finalSize.Width - _sourcePadding.Left - _sourcePadding.Right), arrange: true);
        return base.ArrangeOverride(finalSize);
    }

    private Size LayoutRows(double width, bool arrange)
    {
        double x = 0;
        double y = 0;
        double rowHeight = 0;
        double widest = 0;
        foreach (Control item in _items)
        {
            Size size = _owner.GetItemPreferredSize(item);
            Thickness margin = item.Margin;
            double requiredWidth = size.Width + margin.Left + margin.Right;
            double requiredHeight = size.Height + margin.Top + margin.Bottom;
            if (x > 0 && x + requiredWidth > width)
            {
                widest = Math.Max(widest, x);
                x = 0;
                y += rowHeight;
                rowHeight = 0;
            }

            if (arrange)
            {
                double sourceX = _sourcePadding.Left + x + margin.Left;
                if (_owner.FlowDirection == FlowDirection.RightToLeft)
                {
                    // FlowLayout.ContainerProxy translates against DisplayRect.Right;
                    // it does not add the display rectangle's leading inset back in.
                    sourceX = _sourcePadding.Left + width - sourceX - size.Width;
                }

                SetBounds(item, new Rect(sourceX, _sourcePadding.Top + y + margin.Top, size.Width, size.Height));
            }

            x += requiredWidth;
            rowHeight = Math.Max(rowHeight, requiredHeight);
        }

        return new Size(Math.Max(widest, x), y + rowHeight);
    }
}
