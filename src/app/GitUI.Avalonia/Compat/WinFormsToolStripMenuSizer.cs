using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GitUI.Compat;

/// <summary>
/// Applies the WinForms <c>ToolStripDropDownMenu</c> 96-DPI width calculation to Avalonia menu items.
/// </summary>
internal static class WinFormsToolStripMenuSizer
{
    private const double TextRendererOverhang = 7;
    private const double DefaultImageMarginWidth = 25;
    private const double DefaultImageAndCheckMarginWidth = 47;
    private const double TextPaddingLeft = 8;
    private const double TextPaddingRight = 9;
    private const double ArrowWidth = 10;
    private const double ArrowPaddingRight = 8;
    private const double DropDownLayoutBorder = 1;
    private const string FilterMenuClass = "gitextensions-filter-menu";
    private const string ContextCaptionClass = "gitextensions-context-menu-caption";
    private const string SystemRendererClass = "gitextensions-filter-menu-system-renderer";
    private static readonly ConditionalWeakTable<MenuItem, ShortcutDisplay> ShortcutDisplays = new();
    private static readonly ConditionalWeakTable<MenuFlyout, ToolbarDropDownScope> ToolbarDropDowns = new();
    private static readonly ConditionalWeakTable<Control, DisabledRowSelection> DisabledRows = new();

    /// <summary>
    ///  Lets a caption use the shared shortcut column when the row has no shortcut text.
    /// </summary>
    public static IValueConverter CaptionColumnSpan { get; } =
        new FuncValueConverter<string, int>(shortcut => string.IsNullOrEmpty(shortcut) ? 2 : 1);

    /// <summary>
    ///  Applies the source top ToolStrip's directional item-edge dropdown anchor.
    /// </summary>
    /// <param name="flyout">The retained source dropdown.</param>
    /// <param name="owner">The source item supplying direction and bounds.</param>
    internal static void ApplyToolbarDropDownPlacement(MenuFlyout flyout, TemplatedControl owner)
    {
        // ToolStrip's BelowRight extends right from the item's left edge; BelowLeft
        // mirrors that anchor. Avalonia's popup positioner already mirrors logical
        // anchors for RTL, so choosing a second right anchor would reverse it twice.
        flyout.Placement = PlacementMode.BottomEdgeAlignedLeft;

        // ToolStripDropDownItem overlaps its owner by one device pixel. ScriptsEngine.SplitButton
        // shows its ContextMenuStrip at (0, Height), below the entire button.
        flyout.VerticalOffset = HasStandaloneContextMenu(owner) ? 0 : -1 / WinFormsTextMeasurer.GetRenderScaling(owner);
    }

    private static bool HasStandaloneContextMenu(TemplatedControl owner)
        => owner.Classes.Contains("gitextensions-script-split-button");

    // Avalonia's toolbar buttons do not propagate the strip layout to their flyouts.
    // Configure only standard menus and leave hosted dropdowns with their own presenter.
    internal static void UpdateToolbarDropDown(TemplatedControl owner, FlyoutBase? flyout, object? previous = null)
    {
        if (previous is WinFormsMenuFlyout old && ToolbarDropDowns.TryGetValue(old, out ToolbarDropDownScope? scope)
            && ReferenceEquals(scope.Owner, owner))
        {
            ClearToolbarDropDown(old);
        }

        if (flyout is WinFormsMenuFlyout menu && ((ILogical)owner).IsAttachedToLogicalTree)
        {
            ConfigureToolbarDropDown(menu, owner);
        }
    }

    /// <summary>
    ///  Opts a retained toolbar menu into its source owner's font and native item metrics.
    /// </summary>
    /// <param name="flyout">The retained source dropdown.</param>
    /// <param name="owner">The source item supplying typography and direction.</param>
    internal static void ConfigureToolbarDropDown(MenuFlyout flyout, TemplatedControl owner)
    {
        if (ToolbarDropDowns.TryGetValue(flyout, out ToolbarDropDownScope? current))
        {
            if (ReferenceEquals(current.Owner, owner))
            {
                return;
            }

            ClearToolbarDropDown(flyout);
        }

        ToolbarDropDowns.Add(flyout, new ToolbarDropDownScope(flyout, owner));
    }

    /// <summary>
    ///  Releases only values and subscriptions owned by this toolbar-menu opt-in.
    /// </summary>
    /// <param name="flyout">The retained dropdown leaving its source owner.</param>
    internal static void ClearToolbarDropDown(MenuFlyout flyout)
    {
        if (ToolbarDropDowns.TryGetValue(flyout, out ToolbarDropDownScope? current))
        {
            ToolbarDropDowns.Remove(flyout);
            current.Dispose();
        }
    }

    public static void SetShortcutDisplayString(MenuItem item, string? displayString)
    {
        ShortcutDisplays.Remove(item);
        if (!string.IsNullOrEmpty(displayString))
        {
            ShortcutDisplays.Add(item, new ShortcutDisplay(displayString));
        }
    }

    internal static string? GetShortcutDisplayString(MenuItem item)
        => ShortcutDisplays.TryGetValue(item, out ShortcutDisplay? display) ? display.Value : null;

    internal static void ApplySubmenu(MenuItem item)
    {
        Apply(item);
        Dispatcher.UIThread.Post(() => Apply(item), DispatcherPriority.Loaded);
    }

    // ToolStrip paints the leading border over the root canvas. The submenu
    // border already occupies that pixel. Both owners then have the same image and
    // text columns, with the font's TextRenderer overhang inside the text rectangle.
    internal static void SetToolbarMetrics(ResourceDictionary resources, NativeToolStripDropDownLayout.Group group)
    {
        double scale = group.Scale;
        double pixel = 1 / scale;
        double textStart = group.RightToLeft ? group.ItemWidth - group.TextRectangle.Right : group.TextRectangle.Left;
        double textInset = (textStart - group.ImageMarginWidth + group.TextPadding.Left) * pixel;
        double separatorHeight = NativeFilterToolStripDropDownPanel.SeparatorHeight * pixel;
        double separatorInset = (DropDownLayoutBorder - NativeFilterToolStripDropDownPanel.SeparatorMargin) * pixel;
        SetMetric(resources, "GitExtensionsToolbarMenuInset", new Thickness(pixel, 0, 0, 0));
        SetMetric(resources, "GitExtensionsToolbarMenuCaptionMargin", new Thickness(textInset, 0, 0, 0));
        SetMetric(resources, "GitExtensionsToolbarMenuSubmenuPadding", new Thickness(0, pixel));
        SetMetric(resources, "GitExtensionsToolbarMenuSeparatorHeight", separatorHeight);
        SetMetric(resources, "GitExtensionsToolbarMenuSeparatorInset", new Thickness(separatorInset, 0, 0, 0));
        SetMetric(resources, "GitExtensionsToolbarMenuSeparatorMargin", new Thickness((textStart - DropDownLayoutBorder) * pixel, separatorHeight / 2, 0, 0));
        SetMetric(resources, "GitExtensionsToolbarMenuSeparatorStroke", pixel);

        // A ToolStrip submenu starts at the last (border) pixel of its parent.
        SetMetric(resources, "MenuFlyoutSubItemPopupHorizontalOffset", 0d);
        SetCheckMetrics(resources, group);
    }

    private static void SetCheckMetrics(IResourceDictionary resources, NativeToolStripDropDownLayout.Group group)
    {
        double scale = group.Scale;
        double pixel = 1 / scale;

        // The check frame adds two device pixels on either side of the image.
        // The item's scaled top and bottom padding also inset its vertical edges.
        double checkWidth = (group.ImageRectangle.Width + 4) * pixel;
        SetMetric(resources, "GitExtensionsMenuCheckWidth", checkWidth);
        SetMetric(resources, "GitExtensionsMenuCheckHeight", checkWidth - (2 * (Math.Round(scale) - 1) * pixel));
    }

    private static void SetMetric(IResourceDictionary resources, string key, object value)
    {
        if (!resources.ContainsKey(key) || !value.Equals(resources[key]))
        {
            resources[key] = value;
        }
    }

    internal static void ApplyContextMenu(WinFormsControls.ContextMenuStrip menu, double scale)
    {
        // The parameterless ToolStripDropDownMenu constructor keeps physical menu columns.
        // Generated submenus use the owner constructor and scale those columns with the item.
        NativeToolStripDropDownLayout.Group group = new(menu, [.. menu.Items.OfType<Control>()], null, null, scale);
        double pixel = 1 / scale;
        double imageMargin = group.ImageMarginWidth * pixel;
        SetCheckMetrics(menu.Resources, group);
        menu.Classes.Set("gitextensions-context-single-gradient", group.ImageMarginWidth <= 2 * Math.Round(12 * scale));
        menu.Resources["GitExtensionsNativeContextMenuImageMarginWidth"] = imageMargin;
        menu.Resources["GitExtensionsDropDownStrokeThickness"] = new Thickness(pixel);
        menu.Resources["GitExtensionsContextMenuItemsMargin"] = new Thickness(-pixel, pixel, 0, pixel);
        menu.Resources["GitExtensionsContextMenuSeparatorHeight"] = 6 * pixel;
        menu.Resources["GitExtensionsContextMenuSeparatorMargin"] = new Thickness(imageMargin + (TextPaddingLeft * pixel), 0, pixel, 0);
        menu.Resources["GitExtensionsContextMenuArrowWidth"] = ArrowWidth * pixel;
        menu.Resources["GitExtensionsContextMenuArrowMargin"] = new Thickness(0, pixel, ArrowPaddingRight * pixel, pixel);
        menu.Resources["GitExtensionsContextMenuRowHeight"] = group.ItemSize.Height;
        menu.Resources["GitExtensionsContextMenuRowWidth"] = group.ItemSize.Width;

        // The generic menu template already reserves its shared 24-DIP icon column.
        double leading = imageMargin + ((TextPaddingLeft + group.TextPadding.Left) * pixel) - 24;
        double trailing = (TextPaddingRight + ArrowWidth + ArrowPaddingRight + group.TextPadding.Right) * pixel;
        menu.Resources["GitExtensionsContextMenuCaptionMargin"] = new Thickness(leading, 0, 0, 0);
        double submenuLeading = DefaultImageMarginWidth + TextPaddingLeft + WinFormsTextMeasurer.GetTextRendererPadding(menu).Left - 24;
        menu.Resources["GitExtensionsContextSubmenuCaptionMargin"] = new Thickness(submenuLeading, 0, 0, 0);
        menu.Resources["GitExtensionsContextMenuShortcutMargin"] = new Thickness(group.TextPadding.Left * pixel, 0, trailing, 0);
    }

    public static void Apply(ItemsControl owner)
    {
        Apply(owner, [.. owner.Items.OfType<MenuItem>()], owner is ContextMenu or MenuItem);
    }

    public static void Apply(MenuFlyout flyout, TemplatedControl owner)
    {
        Apply(owner, [.. flyout.Items.OfType<MenuItem>()], false);
    }

    public static double Apply(MenuFlyout flyout, TemplatedControl owner, MenuItem excludedItem)
        => Apply(owner, [.. flyout.Items.OfType<MenuItem>().Where(item => item != excludedItem)], false);

    private static double Apply(TemplatedControl owner, MenuItem[] menuItems, bool hasLayoutBorder)
    {
        if (menuItems.Length == 0)
        {
            return 0;
        }

        // ToolStripDropDownMenu.ShowImageMargin defaults to true. Its layout always reserves
        // one measured tab before the shortcut column, even when an item's shortcut is empty.
        double tabWidth = MeasureText(owner, "\t");
        double maximumTextAndShortcutWidth = 0;
        int textHeight = 0;
        foreach (MenuItem item in menuItems)
        {
            // ToolStripDropDownMenu uses the widest line and the tallest caption for the whole group.
            Avalonia.Size caption = WinFormsTextMeasurer.MeasureSize(
                item.FontFamily, item.FontStyle, item.FontWeight, item.FontSize, GetDisplayText(item.Header), singleLine: false);
            maximumTextAndShortcutWidth = Math.Max(maximumTextAndShortcutWidth,
                caption.Width + TextRendererOverhang + tabWidth + GetShortcutWidth(item));
            textHeight = Math.Max(textHeight, (int)Math.Ceiling(caption.Height));
            if (item.Header is string text && text.Contains('\n'))
            {
                textHeight = Math.Max(textHeight, NativeToolStripDropDownLayout.Group.MeasureCaptionHeight(item));
            }
        }

        int itemHeight = NativeToolStripDropDownLayout.Group.GetItemHeight(textHeight, out _);

        // ToolStripDropDownMenu reserves 46 DIPs for the two margins and adds its border.
        bool showCheckMargin = owner is WinFormsControls.ToolStripDropDownItem { ShowCheckMargin: true };
        double imageMarginWidth = showCheckMargin ? DefaultImageAndCheckMarginWidth : DefaultImageMarginWidth;
        double itemWidth = Math.Ceiling(imageMarginWidth
            + TextPaddingLeft
            + maximumTextAndShortcutWidth
            + TextPaddingRight
            + ArrowWidth
            + ArrowPaddingRight)
            - (hasLayoutBorder ? DropDownLayoutBorder : 0);

        foreach (MenuItem item in menuItems)
        {
            item.Width = itemWidth;
            item.Height = itemHeight;
            item.Classes.Set("gitextensions-separate-check-margin", showCheckMargin);

            if (ShortcutDisplays.TryGetValue(item, out ShortcutDisplay? display))
            {
                item.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .FirstOrDefault(textBlock => textBlock.Name == "PART_InputGestureText")
                    ?.SetCurrentValue(TextBlock.TextProperty, display.Value);
            }
        }

        // Avalonia paints each separator independently of the surrounding ToolStrip image margin.
        if (owner is MenuItem parent)
        {
            foreach (Separator separator in parent.Items.OfType<Separator>())
            {
                separator.Classes.Set("gitextensions-separate-check-margin", showCheckMargin);
            }
        }

        return itemWidth;
    }

    private static double MeasureText(TemplatedControl owner, string text)
        => WinFormsTextMeasurer.Measure(owner, text) + TextRendererOverhang;

    private static double GetShortcutWidth(MenuItem item)
    {
        string shortcut = NativeToolStripDropDownLayout.Group.GetShortcut(item);
        return string.IsNullOrEmpty(shortcut) ? 0 : MeasureText(item, shortcut);
    }

    private static string GetDisplayText(object? header)
    {
        string source = header?.ToString() ?? string.Empty;
        if (!source.Contains('_', StringComparison.Ordinal))
        {
            return source;
        }

        Span<char> buffer = source.Length <= 256 ? stackalloc char[source.Length] : new char[source.Length];
        int output = 0;
        bool mnemonicRemoved = false;
        for (int index = 0; index < source.Length; index++)
        {
            if (source[index] != '_')
            {
                buffer[output++] = source[index];
                continue;
            }

            if (index + 1 < source.Length && source[index + 1] == '_')
            {
                buffer[output++] = '_';
                index++;
            }
            else if (mnemonicRemoved)
            {
                buffer[output++] = '_';
            }
            else
            {
                mnemonicRemoved = true;
            }
        }

        return new string(buffer[..output]);
    }

    private sealed class ShortcutDisplay(string value)
    {
        public string Value { get; } = value;
    }

    // MenuFlyoutPresenter can also be the presenter of an opted-in toolbar. Both routes
    // use the same tracker so retiring the toolbar scope clears its current selection.
    internal static IDisposable TrackDisabledRows(SelectingItemsControl owner, Control surface)
        => DisabledRows.GetValue(surface, target => new DisabledRowSelection(owner, target));

    private sealed class DisabledRowSelection : IDisposable
    {
        private readonly SelectingItemsControl _owner;
        private readonly Control _surface;
        private MenuItem? _selected;
        private bool _tracking;
        private bool _disposed;

        public DisabledRowSelection(SelectingItemsControl owner, Control surface)
        {
            _owner = owner;
            _surface = surface;
            surface.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            surface.PointerExited += OnPointerExited;
            surface.DetachedFromVisualTree += OnDetached;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisabledRows.Remove(_surface);
            _surface.RemoveHandler(InputElement.PointerMovedEvent, OnPointerMoved);
            _surface.PointerExited -= OnPointerExited;
            _surface.DetachedFromVisualTree -= OnDetached;
            ClearSelection();
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Dispose();

        private void OnPointerExited(object? sender, PointerEventArgs e) => ClearSelection();

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_disposed || _tracking || e.Source is not Visual source
                || (!ReferenceEquals(source, _surface) && !_surface.IsVisualAncestorOf(source)))
            {
                return;
            }

            // ToolStripMenuItem supports disabled hot tracking. Avalonia excludes disabled
            // rows from pointer hit testing, so use their actual bounds in this popup only.
            MenuItem? disabled = null;
            foreach (object? entry in _owner.Items)
            {
                if (entry is MenuItem { IsEffectivelyEnabled: false, IsVisible: true } item
                    && _surface.IsVisualAncestorOf(item)
                    && new Rect(item.Bounds.Size).Contains(e.GetPosition(item)))
                {
                    disabled = item;
                    break;
                }
            }

            if (ReferenceEquals(disabled, _selected))
            {
                return;
            }

            _tracking = true;
            try
            {
                ClearSelection();
                if (!_disposed && disabled is { IsEffectivelyEnabled: false, IsVisible: true }
                    && _owner.Items.Contains(disabled) && _surface.IsVisualAncestorOf(disabled))
                {
                    _selected = disabled;
                    disabled.DetachedFromVisualTree += OnItemDetached;
                    disabled.PropertyChanged += OnItemChanged;
                    _owner.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, disabled);
                    if (!ReferenceEquals(_selected, disabled) && ReferenceEquals(_owner.SelectedItem, disabled))
                    {
                        // Selection notifications can remove the item or close the popup
                        // before the container finishes publishing its new selection.
                        _owner.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, null);
                    }
                }
            }
            finally
            {
                _tracking = false;
            }
        }

        private void OnItemDetached(object? sender, VisualTreeAttachmentEventArgs e) => ClearSelection();

        private void OnItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if ((e.Property == Control.IsVisibleProperty && _selected is { IsVisible: false })
                || (e.Property == InputElement.IsEffectivelyEnabledProperty && _selected is { IsEffectivelyEnabled: true }))
            {
                ClearSelection();
            }
        }

        private void ClearSelection()
        {
            if (_selected is not MenuItem disabled)
            {
                return;
            }

            _selected = null;
            disabled.DetachedFromVisualTree -= OnItemDetached;
            disabled.PropertyChanged -= OnItemChanged;
            if (ReferenceEquals(_owner.SelectedItem, disabled))
            {
                _owner.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, null);
            }

            // A removed self-container can retain its selected bit after the popup has detached.
            if (disabled.IsSelected && (disabled.Parent is null || ReferenceEquals(disabled.Parent, _owner)))
            {
                disabled.SetCurrentValue(MenuItem.IsSelectedProperty, false);
            }
        }
    }

    private sealed class ToolbarDropDownScope : IDisposable
    {
        private readonly MenuFlyout _flyout;
        private readonly TemplatedControl _owner;
        private readonly ToolbarRows _rows;
        private readonly bool _hadPresenterClass;
        private MenuFlyoutPresenter? _presenter;
        private TopLevel? _contextWindow;
        private ResourceDictionary? _contextResources;
        private IDisposable? _transientDismissal;
        private IDisposable? _transientMnemonics;
        private IDisposable? _disabledSelection;
        private IDisposable? _showModeValue;
        private Key? _handledOpenKey;
        private bool _queued;
        private bool _disposed;
        private bool _keyboardOpening;

        public ToolbarDropDownScope(MenuFlyout flyout, TemplatedControl owner)
        {
            _flyout = flyout;
            _owner = owner;
            _hadPresenterClass = flyout.FlyoutPresenterClasses.Contains(FilterMenuClass);
            flyout.FlyoutPresenterClasses.Add(FilterMenuClass);
            ApplyToolbarDropDownPlacement(flyout, owner);
            flyout.Opening += OnOpening;
            flyout.Opened += OnOpened;
            flyout.Closed += OnClosed;
            _rows = new ToolbarRows(owner, flyout.Items, QueueApply);
            owner.PropertyChanged += OnOwnerChanged;
            owner.AddHandler(InputElement.KeyDownEvent, OnOwnerKeyDown, RoutingStrategies.Tunnel);
            owner.AddHandler(InputElement.KeyUpEvent, OnOwnerKeyUp, RoutingStrategies.Tunnel);
        }

        public TemplatedControl Owner => _owner;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _flyout.Opening -= OnOpening;
            _flyout.Opened -= OnOpened;
            _flyout.Closed -= OnClosed;
            DetachPresenter();
            _owner.PropertyChanged -= OnOwnerChanged;
            _owner.RemoveHandler(InputElement.KeyDownEvent, OnOwnerKeyDown);
            _owner.RemoveHandler(InputElement.KeyUpEvent, OnOwnerKeyUp);
            _handledOpenKey = null;
            _showModeValue?.Dispose();
            _showModeValue = null;
            _rows.Dispose();

            if (!_hadPresenterClass)
            {
                _flyout.FlyoutPresenterClasses.Remove(FilterMenuClass);
            }
        }

        private void OnOpening(object? sender, EventArgs args)
        {
            Apply();
            _showModeValue?.Dispose();
            _showModeValue = null;
            if (_disposed)
            {
                return;
            }

            // ShowDropDown/MouseDown do not select a row. ToolStripDropDownItem's
            // keyboard route selects the first enabled row after opening instead.
            IDisposable? value = _flyout.SetValue(PopupFlyoutBase.ShowModeProperty,
                _keyboardOpening ? FlyoutShowMode.Standard : FlyoutShowMode.Transient, BindingPriority.Template);
            if (_disposed)
            {
                value?.Dispose();
            }
            else
            {
                _showModeValue = value;
            }
        }

        private void OnOpened(object? sender, EventArgs args)
        {
            Apply();
            if (!_disposed && _flyout.Popup.Child is MenuFlyoutPresenter presenter && !ReferenceEquals(_presenter, presenter))
            {
                DetachPresenter();
                _presenter = presenter;
                if (TopLevel.GetTopLevel(_owner) is TopLevel window)
                {
                    _contextWindow = window;
                    window.ScalingChanged += OnContextScalingChanged;
                    _contextResources = new ResourceDictionary();
                    SetMenuMetrics();
                    presenter.Resources.MergedDictionaries.Add(_contextResources);
                }

                _disabledSelection = TrackDisabledRows(presenter, presenter);

                if (_flyout.ShowMode == FlyoutShowMode.Transient)
                {
                    _transientDismissal = MenuPopup.HandleDismissalFromOwner(_owner, presenter, DismissTransientMenu);
                    if (_contextWindow is { } root && _flyout is WinFormsMenuFlyout { Mnemonics: { } handler })
                    {
                        _transientMnemonics = handler.TrackOwnerInput(root, presenter, IsActive);
                    }

                    bool IsActive() => OwnsFlyout() && _flyout.IsOpen
                        && _flyout.ShowMode == FlyoutShowMode.Transient
                        && ReferenceEquals(_flyout.Popup.Child, presenter)
                        && ReferenceEquals(_presenter, presenter)
                        && ReferenceEquals(TopLevel.GetTopLevel(_owner), _contextWindow);
                }
            }
        }

        private void OnClosed(object? sender, EventArgs args)
        {
            if (_flyout.IsOpen)
            {
                return;
            }

            // Native dropdown closure clears its item selection. Hide() does not call
            // MenuFlyoutPresenter.Close(), which normally resets Avalonia's selection.
            if (_presenter is MenuFlyoutPresenter presenter && presenter.SelectedItem is MenuItem selected
                && _rows.Contains(selected))
            {
                presenter.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, null);
                if (!_flyout.IsOpen && selected.IsSelected)
                {
                    selected.SetCurrentValue(MenuItem.IsSelectedProperty, false);
                }
            }

            if (!_flyout.IsOpen)
            {
                DetachPresenter();
            }
        }

        private bool OwnsFlyout()
            => !_disposed && _owner.IsEffectivelyEnabled && _owner switch
            {
                SplitButton split => ReferenceEquals(split.Flyout, _flyout),
                DropDownButton dropDown => ReferenceEquals(dropDown.Flyout, _flyout),
                _ => false,
            };

        private bool DismissTransientMenu()
        {
            if (!_flyout.IsOpen || !OwnsFlyout())
            {
                return false;
            }

            _flyout.Hide();
            return true;
        }

        private void OnOwnerKeyDown(object? sender, KeyEventArgs args)
        {
            if (!OwnsFlyout() || args.KeyModifiers != KeyModifiers.None
                || (args.Key is not (Key.Down or Key.Up)
                    && !(_owner is DropDownButton && (args.Key is Key.Enter or Key.Space))))
            {
                return;
            }

            args.Handled = true;
            _handledOpenKey = args.Key;
            bool wasOpen = _flyout.IsOpen;
            _keyboardOpening = true;
            try
            {
                _flyout.ShowAt(_owner);
                if (wasOpen && OwnsFlyout() && _flyout.IsOpen
                    && _flyout.Popup.Child is MenuFlyoutPresenter presenter && ReferenceEquals(_presenter, presenter))
                {
                    _flyout.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsVisible && item.IsEffectivelyEnabled)
                        ?.Focus(NavigationMethod.Directional);
                }
            }
            finally
            {
                _keyboardOpening = false;
            }
        }

        private void OnOwnerKeyUp(object? sender, KeyEventArgs args)
        {
            if (!OwnsFlyout())
            {
                return;
            }

            if (_handledOpenKey == args.Key)
            {
                _handledOpenKey = null;
                args.Handled = true;
            }
            else if (_owner is SplitButton
                && ((args.Key == Key.F4 && args.KeyModifiers == KeyModifiers.None)
                    || (args.Key == Key.Down && args.KeyModifiers == KeyModifiers.Alt)))
            {
                // The original FormBrowse queued F4/WM_SYSKEY Alt+Down routes do
                // not open these menus; Fluent's split-button KeyUp openers must not add one.
                args.Handled = true;
            }
        }

        private void OnContextScalingChanged(object? sender, EventArgs args)
        {
            QueueApply();
        }

        private void SetMenuMetrics()
        {
            if (_contextResources is not ResourceDictionary resources || _contextWindow is null || _presenter is null)
            {
                return;
            }

            double scale = _contextWindow.RenderScaling;
            bool system = NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(_presenter);
            double pixel = 1 / scale;
            SetMetric(resources, "GitExtensionsDropDownStrokeThickness", new Thickness(system && !HasStandaloneContextMenu(_owner) ? 1 : pixel));
            if (_flyout.Items.OfType<MenuItem>().FirstOrDefault()?.GetValue(NativeFilterToolStripDropDownPanel.GroupProperty)
                is { ContextMenuScale: null } group)
            {
                SetToolbarMetrics(resources, group);
            }
        }

        private void DetachPresenter()
        {
            if (_contextWindow is not null && _contextResources is not null)
            {
                _contextWindow.ScalingChanged -= OnContextScalingChanged;
                _contextWindow = null;
                _presenter?.Resources.MergedDictionaries.Remove(_contextResources);
                _contextResources = null;
            }

            _transientDismissal?.Dispose();
            _transientDismissal = null;
            _transientMnemonics?.Dispose();
            _transientMnemonics = null;
            _disabledSelection?.Dispose();
            _disabledSelection = null;
            _presenter = null;
        }

        private void OnOwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TemplatedControl.FontFamilyProperty
                || args.Property == TemplatedControl.FontSizeProperty
                || args.Property == TemplatedControl.FontStyleProperty
                || args.Property == TemplatedControl.FontWeightProperty
                || args.Property == Control.FlowDirectionProperty)
            {
                QueueApply();
            }
        }

        private void QueueApply()
        {
            if (_disposed || _queued || !_flyout.IsOpen)
            {
                return;
            }

            _queued = true;

            // Inherited fonts can change during style-frame enumeration. Replace
            // disposable values only once the framework has finished that evaluation.
            Dispatcher.UIThread.Post(() =>
            {
                _queued = false;
                if (!_disposed && _flyout.IsOpen)
                {
                    Apply();
                }
            }, DispatcherPriority.Loaded);
        }

        private void Apply()
        {
            if (!_disposed)
            {
                ApplyToolbarDropDownPlacement(_flyout, _owner);
                _rows.Apply(WinFormsTextMeasurer.GetRenderScaling(_owner));
                SetMenuMetrics();
            }
        }
    }

    // Each submenu has its own widest caption and effective parent font. Only the
    // root flyout owns placement, keyboard handling and dismissal.
    private sealed class ToolbarRows : IDisposable
    {
        private readonly TemplatedControl _owner;
        private readonly ItemCollection _source;
        private readonly Action _queueApply;
        private readonly Dictionary<MenuItem, ItemScope> _items = [];
        private (FontFamily Family, double Size, FontStyle Style, FontWeight Weight, FlowDirection Direction)? _font;
        private bool _updating;
        private bool _disposed;

        public ToolbarRows(TemplatedControl owner, ItemCollection source, Action queueApply)
        {
            _owner = owner;
            _source = source;
            _queueApply = queueApply;
            _source.CollectionChanged += OnItemsChanged;
        }

        public bool Contains(MenuItem item) => _items.ContainsKey(item);

        public void Dispose()
        {
            _disposed = true;
            _source.CollectionChanged -= OnItemsChanged;
            ItemScope[] scopes = _items.Values.ToArray();
            _items.Clear();
            foreach (ItemScope scope in scopes)
            {
                scope.Dispose();
            }
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            foreach (MenuItem removed in _items.Keys.Where(item => !_source.Contains(item)).ToArray())
            {
                if (_items.Remove(removed, out ItemScope? scope))
                {
                    scope.Dispose();
                }
            }

            _queueApply();
        }

        private void OnItemChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TemplatedControl.FontFamilyProperty
                || args.Property == TemplatedControl.FontSizeProperty
                || args.Property == TemplatedControl.FontStyleProperty
                || args.Property == TemplatedControl.FontWeightProperty
                || args.Property == Control.FlowDirectionProperty
                || args.Property == MenuItem.HeaderProperty
                || args.Property == MenuItem.InputGestureProperty
                || args.Property == ItemsControl.ItemCountProperty
                || (HasStandaloneContextMenu(_owner) && (args.Property == MenuItem.IconProperty
                    || args.Property == MenuItem.ToggleTypeProperty))
                || args.Property == Control.IsVisibleProperty
                || args.Property == Control.MarginProperty
                || args.Property == NativeToolStripDropDownMenuItem.UseSystemVisualStyleProperty)
            {
                _queueApply();
            }
        }

        public void Apply(double scale)
        {
            if (_disposed || _updating)
            {
                return;
            }

            _updating = true;
            try
            {
                (FontFamily Family, double Size, FontStyle Style, FontWeight Weight, FlowDirection Direction) font =
                    (_owner.FontFamily, _owner.FontSize, _owner.FontStyle, _owner.FontWeight, _owner.FlowDirection);
                bool fontChanged = _font != font;
                foreach (MenuItem item in _source.OfType<MenuItem>().ToArray())
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (!_source.Contains(item))
                    {
                        continue;
                    }

                    if (!_items.TryGetValue(item, out ItemScope? scope))
                    {
                        scope = new(item, OnItemChanged);
                        if (_disposed || !_source.Contains(item))
                        {
                            scope.Dispose();
                            continue;
                        }

                        _items.Add(item, scope);
                        scope.ApplyFont(item, font);
                    }
                    else if (fontChanged)
                    {
                        scope.ApplyFont(item, font);
                    }

                    scope.UpdateRendererClass();
                }

                if (_disposed)
                {
                    return;
                }

                _font = font;
                Control[] controls = _source.OfType<Control>().ToArray();

                // A standalone, caption-only ContextMenuStrip has a fixed empty image column.
                // Keep generated submenus, check columns and scaled images on their own path.
                bool captions = HasStandaloneContextMenu(_owner)
                    && controls.All(control => control is MenuItem { Header: string, Icon: null, ToggleType: MenuItemToggleType.None, ItemCount: 0 });
                bool professional = !captions && controls.OfType<MenuItem>().FirstOrDefault() is MenuItem first
                    && !NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(first);
                NativeToolStripDropDownLayout.Group metrics = new(_owner, controls, null, null,
                    contextMenuScale: captions ? scale : null, toolbarScale: professional ? scale : null);
                foreach ((MenuItem item, ItemScope scope) in _items.ToArray())
                {
                    if (!_disposed && _source.Contains(item))
                    {
                        scope.ApplySize(item, metrics, hasLayoutBorder: _owner is MenuItem);
                        scope.ApplyShortcut();
                        scope.ApplySubmenu(_queueApply, scale);
                    }
                }
            }
            finally
            {
                _updating = false;
            }
        }

        private sealed class ItemScope : IDisposable
        {
            private readonly List<IDisposable?> _fontValues = [];
            private readonly List<IDisposable?> _sizeValues = [];
            private readonly MenuItem _item;
            private readonly EventHandler<AvaloniaPropertyChangedEventArgs> _onChanged;
            private readonly bool _hadFilterClass;
            private readonly bool _hadSystemRendererClass;
            private readonly bool _hadContextCaptionClass;
            private ToolbarRows? _submenu;
            private IDisposable? _groupValue;
            private IDisposable? _shortcutValue;
            private TextBlock? _shortcutText;
            private string? _shortcutDisplay;
            private Avalonia.Size? _size;
            private bool _disposed;

            public ItemScope(MenuItem item, EventHandler<AvaloniaPropertyChangedEventArgs> onChanged)
            {
                _item = item;
                _onChanged = onChanged;
                _hadFilterClass = item.Classes.Contains(FilterMenuClass);
                _hadSystemRendererClass = item.Classes.Contains(SystemRendererClass);
                _hadContextCaptionClass = item.Classes.Contains(ContextCaptionClass);
                item.Classes.Add(FilterMenuClass);
                item.PropertyChanged += OnPropertyChanged;
                item.TemplateApplied += OnTemplateApplied;
            }

            public void UpdateRendererClass()
            {
                if (!_disposed && !_hadSystemRendererClass)
                {
                    _item.Classes.Set(SystemRendererClass, NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(_item));
                }
            }

            public void ApplyFont(MenuItem item, (FontFamily Family, double Size, FontStyle Style, FontWeight Weight, FlowDirection Direction) font)
            {
                Release(_fontValues);
                SetValue(item, TemplatedControl.FontFamilyProperty, font.Family, _fontValues);
                SetValue(item, TemplatedControl.FontSizeProperty, font.Size, _fontValues);
                SetValue(item, TemplatedControl.FontStyleProperty, font.Style, _fontValues);
                SetValue(item, TemplatedControl.FontWeightProperty, font.Weight, _fontValues);
                SetValue(item, Control.FlowDirectionProperty, font.Direction, _fontValues);
            }

            public void ApplyShortcut()
            {
                if (_disposed)
                {
                    return;
                }

                TextBlock? text = _item.GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(part => part.Name == "PART_InputGestureText" && ReferenceEquals(part.TemplatedParent, _item));
                string? display = GetShortcutDisplayString(_item);
                if (ReferenceEquals(text, _shortcutText) && display == _shortcutDisplay)
                {
                    return;
                }

                ClearShortcut();
                if (_disposed || text is null || display is null)
                {
                    return;
                }

                // Fluent formats arrow names differently from the source hotkey formatter.
                // Keep the measured source caption on its actual text part and release only
                // this override when the menu leaves the source-shaped adapter.
                IDisposable? value = text.SetValue(TextBlock.TextProperty, display, BindingPriority.Template);
                if (_disposed || !ReferenceEquals(text.TemplatedParent, _item))
                {
                    value?.Dispose();
                }
                else
                {
                    _shortcutValue = value;
                    _shortcutText = text;
                    _shortcutDisplay = display;
                }
            }

            public void ApplySubmenu(Action queueApply, double scale)
            {
                // ToolStripDropDownItem already sizes its own children, including
                // the separate check and image columns on the Pull action submenu.
                if (!_disposed && _item is not WinFormsControls.ToolStripDropDownItem && _item.ItemCount != 0)
                {
                    _submenu ??= new ToolbarRows(_item, _item.Items, queueApply);
                    _submenu.Apply(scale);
                }
            }

            public void ApplySize(MenuItem item, NativeToolStripDropDownLayout.Group metrics, bool hasLayoutBorder)
            {
                IDisposable? previousGroupValue = _groupValue;
                _groupValue = null;
                previousGroupValue?.Dispose();
                if (_disposed)
                {
                    return;
                }

                IDisposable? groupValue = item.SetValue(NativeFilterToolStripDropDownPanel.GroupProperty, metrics, BindingPriority.Template);
                if (_disposed)
                {
                    groupValue?.Dispose();
                    return;
                }

                _groupValue = groupValue;
                item.GetVisualAncestors().OfType<NativeFilterToolStripDropDownPanel>().FirstOrDefault()?.InvalidateMeasure();
                if (!_disposed && !_hadContextCaptionClass)
                {
                    item.Classes.Set(ContextCaptionClass, metrics.ContextMenuScale.HasValue);
                }

                Avalonia.Size size = metrics.ItemSize;
                if (hasLayoutBorder)
                {
                    size = new Avalonia.Size(size.Width - (DropDownLayoutBorder / metrics.Scale), size.Height);
                }

                if (!_disposed && _size != size)
                {
                    Release(_sizeValues);

                    // ToolStripMenuItem.AutoSize replaces even its initially assigned size.
                    // Lease that displayed size above Avalonia's local values until the row leaves its owner.
                    SetValue(item, MenuItem.WidthProperty, size.Width, _sizeValues, BindingPriority.Animation);
                    SetValue(item, MenuItem.HeightProperty, size.Height, _sizeValues, BindingPriority.Animation);
                    _size = size;
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _item.PropertyChanged -= OnPropertyChanged;
                _item.TemplateApplied -= OnTemplateApplied;
                _submenu?.Dispose();
                ClearShortcut();
                IDisposable? groupValue = _groupValue;
                _groupValue = null;
                groupValue?.Dispose();
                Release(_fontValues);
                Release(_sizeValues);
                if (!_hadFilterClass)
                {
                    _item.Classes.Remove(FilterMenuClass);
                }

                if (!_hadSystemRendererClass)
                {
                    _item.Classes.Remove(SystemRendererClass);
                }

                if (!_hadContextCaptionClass)
                {
                    _item.Classes.Remove(ContextCaptionClass);
                }
            }

            private void ClearShortcut()
            {
                IDisposable? value = _shortcutValue;
                _shortcutValue = null;
                _shortcutText = null;
                _shortcutDisplay = null;
                value?.Dispose();
            }

            private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
            {
                if (args.Property == TemplatedControl.TemplateProperty)
                {
                    ClearShortcut();
                }

                _onChanged(sender, args);
            }

            private void OnTemplateApplied(object? sender, TemplateAppliedEventArgs args)
            {
                // Complete template construction before publishing a value whose callback
                // may replace that template again or retire this scope synchronously.
                Dispatcher.UIThread.Post(ApplyShortcut, DispatcherPriority.Loaded);
            }

            private void SetValue<T>(MenuItem item, StyledProperty<T> property, T value, List<IDisposable?> values, BindingPriority priority = BindingPriority.Template)
            {
                if (_disposed)
                {
                    return;
                }

                IDisposable? owned = item.SetValue(property, value, priority);
                if (_disposed)
                {
                    // A synchronous callback may remove/rebind the row before SetValue
                    // returns. Do not retain a value after its owning scope has retired.
                    owned?.Dispose();
                }
                else
                {
                    values.Add(owned);
                }
            }

            private static void Release(List<IDisposable?> values)
            {
                IDisposable?[] released = values.ToArray();
                values.Clear();
                foreach (IDisposable? value in released)
                {
                    value?.Dispose();
                }
            }
        }
    }
}
