using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Applies the source dropdown's image, text, arrow and hosted-control layout to an opted-in menu.
/// </summary>
internal sealed class NativeToolStripDropDownLayout : IDisposable
{
    private static readonly AttachedProperty<Group?> GroupProperty =
        AvaloniaProperty.RegisterAttached<NativeToolStripDropDownLayout, Control, Group?>("Group", inherits: true);

    private readonly TemplatedControl _owner;
    private readonly MenuFlyout _menu;
    private readonly MenuItem _filterHost;
    private readonly TextBox _filter;
    private readonly Dictionary<MenuItem, ItemScope> _scopes = [];
    private readonly List<IDisposable?> _defaultFontValues;
    private readonly List<Group> _groups = [];
    private bool _updating;
    private bool _queued;
    private bool _disposed;

    public NativeToolStripDropDownLayout(TemplatedControl owner, MenuFlyout menu, MenuItem filterHost, TextBox filter)
    {
        _owner = owner;
        _menu = menu;
        _filterHost = filterHost;
        _filter = filter;

        // ToolStrip has its own default menu font, not the enclosing Form's ambient font.
        // A real native-strip owner or an authored local/conditional font still takes precedence.
        FontFamily defaultFamily = AvaloniaFontSettings.UiFamily;
        _defaultFontValues = SetFont(owner, defaultFamily, AvaloniaFontSettings.DefaultUiFontSize, FontStyle.Normal, FontWeight.Normal);
        _defaultFontValues.AddRange(SetFont(filter, defaultFamily, AvaloniaFontSettings.DefaultUiFontSize, FontStyle.Normal, FontWeight.Normal));
        owner.PropertyChanged += OnPropertyChanged;
        filter.PropertyChanged += OnPropertyChanged;
    }

    internal Group Root => _groups[0];

    internal static Group? GetGroup(Control control) => control.GetValue(GroupProperty);

    public void Apply(bool setFilterWidth)
    {
        if (_disposed || _updating)
        {
            return;
        }

        _updating = true;
        try
        {
            HashSet<MenuItem> current = [.. EnumerateItems(_menu.Items.OfType<MenuItem>())];
            foreach (MenuItem item in _scopes.Keys.Where(item => !current.Contains(item)).ToArray())
            {
                Release(item);
            }

            _groups.Clear();
            AddGroup(_owner, _menu.Items.OfType<Control>().ToArray(), root: true);
            if (setFilterWidth)
            {
                // WorkingDirectoryToolStripSplitButton.FillDropDown sets the actual hosted
                // TextBox width to the widest source row minus DpiUtil.Scale(60).
                _filter.Width = Math.Max(0, Root.ItemWidth - 60);
            }

            double filterHeight = WinFormsGraphicsTextMeasurer.GetFontHeight(_filter) + 4 + 3;
            _filter.Height = filterHeight;
            _filterHost.Height = filterHeight + _filter.Margin.Top + _filter.Margin.Bottom;
            _filterHost.Width = _filter.Width + _filter.Margin.Left + _filter.Margin.Right;
            foreach (Group group in _groups)
            {
                foreach (Control control in group.Items)
                {
                    control.SetValue(GroupProperty, group);
                    if (control is MenuItem item && item != _filterHost)
                    {
                        ItemScope scope = _scopes[item];
                        DisposeValues(scope.SizeValues);
                        scope.SizeValues =
                        [
                            item.SetValue(MenuItem.WidthProperty, (double)group.ItemWidth, BindingPriority.Template),
                            item.SetValue(MenuItem.HeightProperty, (double)group.ItemHeight, BindingPriority.Template),
                        ];
                    }

                    control.InvalidateMeasure();
                    control.GetVisualAncestors().OfType<NativeToolStripDropDownPanel>().FirstOrDefault()?.InvalidateMeasure();
                }
            }
        }
        finally
        {
            _updating = false;
        }
    }

    public void Clear()
    {
        _updating = true;
        try
        {
            foreach (MenuItem item in _scopes.Keys.ToArray())
            {
                Release(item);
            }

            foreach (Group group in _groups)
            {
                foreach (Control item in group.Items)
                {
                    item.ClearValue(GroupProperty);
                }
            }

            _groups.Clear();
        }
        finally
        {
            _updating = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _owner.PropertyChanged -= OnPropertyChanged;
        _filter.PropertyChanged -= OnPropertyChanged;
        Clear();
        DisposeValues(_defaultFontValues);
    }

    internal static Size MeasureSourceText(TemplatedControl owner, string text)
        => WinFormsTextMeasurer.MeasureTextRenderer(owner, text);

    private void AddGroup(TemplatedControl owner, Control[] items, bool root)
    {
        foreach (MenuItem item in items.OfType<MenuItem>())
        {
            if (!_scopes.TryGetValue(item, out ItemScope? scope))
            {
                scope = new ItemScope();
                _scopes.Add(item, scope);
                item.PropertyChanged += OnPropertyChanged;
            }

            DisposeValues(scope.FontValues);
            scope.FontValues = SetFont(item, owner.FontFamily, owner.FontSize, owner.FontStyle, owner.FontWeight);
            scope.FontValues.Add(item.SetValue(Control.FlowDirectionProperty, owner.FlowDirection, BindingPriority.Template));
        }

        Group group = new(owner, items, root ? _filterHost : null, root ? _filter : null);
        _groups.Add(group);
        foreach (MenuItem item in items.OfType<MenuItem>().Where(item => item.Items.Count > 0))
        {
            AddGroup(item, item.Items.OfType<Control>().ToArray(), root: false);
        }
    }

    private void Release(MenuItem item)
    {
        item.PropertyChanged -= OnPropertyChanged;
        ItemScope scope = _scopes[item];
        DisposeValues(scope.FontValues);
        DisposeValues(scope.SizeValues);
        item.ClearValue(GroupProperty);
        _scopes.Remove(item);
    }

    private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (_updating || _disposed || _queued)
        {
            return;
        }

        if (args.Property != TemplatedControl.FontFamilyProperty
            && args.Property != TemplatedControl.FontSizeProperty
            && args.Property != TemplatedControl.FontStyleProperty
            && args.Property != TemplatedControl.FontWeightProperty
            && args.Property != Control.FlowDirectionProperty
            && args.Property != MenuItem.HeaderProperty
            && args.Property != MenuItem.InputGestureProperty
            && args.Property != Visual.IsVisibleProperty
            && args.Property != Layoutable.MarginProperty)
        {
            return;
        }

        _queued = true;

        // Font changes can arrive inside Avalonia's style-frame enumeration. Replacing
        // owned value scopes there is unsafe; process them after that enumeration returns.
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            if (!_disposed && _menu.Items.Count > 1)
            {
                Apply(setFilterWidth: false);
            }
        }, DispatcherPriority.Loaded);
    }

    private static List<IDisposable?> SetFont(TemplatedControl item, FontFamily family, double size, FontStyle style, FontWeight weight)
        =>
        [
            item.SetValue(TemplatedControl.FontFamilyProperty, family, BindingPriority.Template),
            item.SetValue(TemplatedControl.FontSizeProperty, size, BindingPriority.Template),
            item.SetValue(TemplatedControl.FontStyleProperty, style, BindingPriority.Template),
            item.SetValue(TemplatedControl.FontWeightProperty, weight, BindingPriority.Template),
        ];

    private static void DisposeValues(IEnumerable<IDisposable?> values)
    {
        foreach (IDisposable? value in values)
        {
            value?.Dispose();
        }
    }

    private static IEnumerable<MenuItem> EnumerateItems(IEnumerable<MenuItem> items)
    {
        foreach (MenuItem item in items)
        {
            yield return item;
            foreach (MenuItem child in EnumerateItems(item.Items.OfType<MenuItem>()))
            {
                yield return child;
            }
        }
    }

    private sealed class ItemScope
    {
        public List<IDisposable?> FontValues { get; set; } = [];

        public List<IDisposable?> SizeValues { get; set; } = [];
    }

    internal sealed class Group
    {
        private readonly Dictionary<MenuItem, Thickness> _itemTextPadding = [];
        private readonly Dictionary<MenuItem, int> _shortcutHeights = [];

        public Group(TemplatedControl owner, Control[] items, MenuItem? filterHost, TextBox? filter, double? contextMenuScale = null, double? toolbarScale = null)
        {
            // ContextMenuStrip(IContainer) takes the parameterless ToolStripDropDownMenu
            // path. Its columns stay at 96 DPI while text and item padding use DeviceDpi.
            // A Professional toolbar scales the columns as well, but still paints
            // its one-pixel border over the canvas and uses physical row margins.
            ContextMenuScale = contextMenuScale;
            Scale = contextMenuScale ?? toolbarScale ?? 1;
            double scale = Scale;
            Items = items;
            FilterHost = filterHost;
            Filter = filter;
            RightToLeft = owner.FlowDirection == FlowDirection.RightToLeft;
            int textWidth = 0;
            int textHeight = 0;
            TextBlock menuFont = CreateFontMetrics(owner, scale);
            TextPadding = WinFormsTextMeasurer.GetTextRendererPadding(menuFont);

            // ContextMenuStrip uses an unexpanded tab. Hosted selectors and split-button flyouts use the full tab stop.
            int tabWidth = owner is ContextMenu
                ? (int)(TextPadding.Left + TextPadding.Right)
                : (int)Math.Ceiling(Measure(owner, menuFont, "\t").Width);
            foreach (MenuItem item in items.OfType<MenuItem>().Where(item => item != filterHost))
            {
                // ItemsSource rows can still be detached when ContextMenu opens. Resolve inherited font values before sizing.
                TemplatedControl? parent = owner is ContextMenu { ItemsSource: not null } && item.Parent is null ? owner : null;
                TextBlock label = CreateFontMetrics(item, scale, parent);
                Size caption = Measure(item, label, ToSourceText(item.Header as string ?? string.Empty));
                string shortcutText = GetShortcut(item);
                Size shortcut = Measure(item, label, shortcutText);
                textWidth = Math.Max(textWidth, (int)Math.Ceiling(caption.Width + tabWidth + shortcut.Width));
                textHeight = Math.Max(textHeight, (int)Math.Ceiling(Math.Max(caption.Height, shortcut.Height)));

                textHeight = Math.Max(textHeight, MeasureCaptionHeight(item, label));
                _itemTextPadding.Add(item, WinFormsTextMeasurer.GetTextRendererPadding(label));
                _shortcutHeights.Add(item, (int)Math.Ceiling(shortcut.Height));
            }

            // ToolStripDropDownMenu also considers non-menu-item Bounds.Width. In this
            // consumer that is the retained hosted input, including its previous fill width.
            if (filter is not null)
            {
                textWidth = Math.Max(textWidth, (int)Math.Ceiling(filter.Width));
            }

            // The source has a 16px default check/image, image padding 2, text padding
            // (8,1,9,1), a 10px arrow with 8 trailing pixels, and a 25px image gutter.
            int imageSize = toolbarScale.HasValue || (contextMenuScale.HasValue && items.OfType<MenuItem>().Any(item => item.Icon is not null))
                ? Math.Max(16, (int)Math.Round(16 * scale))
                : 16;
            int imageLeft = 1 + Column(4);
            ImageMarginWidth = imageSize + (2 * Column(4)) + 1;
            int leading = ImageMarginWidth + Column(8);
            ItemWidth = leading + textWidth + Column(9) + Column(10) + Column(8);
            ItemHeight = GetItemHeight(textHeight, out int textRectangleHeight, scale, imageSize, Column(2), Column(1));
            int height = ItemHeight - (2 * (int)Math.Round(scale));
            int textX = leading;
            if (RightToLeft)
            {
                textX = ItemWidth - (textX + textWidth);
            }

            int textY = contextMenuScale.HasValue
                ? (ItemHeight - textRectangleHeight + 1) / 2
                : ((height - textRectangleHeight) / 2) + (textRectangleHeight % 2);
            TextRectangle = new Rect(textX, textY, textWidth, textRectangleHeight);
            ImageRectangle = new Rect(RightToLeft ? ItemWidth - imageLeft - imageSize : imageLeft, (ItemHeight - imageSize) / 2, imageSize, imageSize);
            ArrowRectangle = new Rect(RightToLeft ? Column(8) : ItemWidth - Column(8) - Column(10), (ItemHeight - height) / 2, Column(10), height);
            Padding = RightToLeft ? new Thickness(1, 2, ImageMarginWidth + Column(9), 2) : new Thickness(leading, 2, 1, 2);

            int Column(int units) => (int)Math.Round(units * (toolbarScale ?? 1));

            Size Measure(TemplatedControl control, TextBlock font, string text)
                => contextMenuScale.HasValue || toolbarScale.HasValue
                    ? WinFormsTextMeasurer.MeasureTextRenderer(font, text)
                    : MeasureSourceText(control, text);
        }

        public Control[] Items { get; }

        public MenuItem? FilterHost { get; }

        public TextBox? Filter { get; }

        public bool RightToLeft { get; }

        public double? ContextMenuScale { get; }

        public double Scale { get; }

        // Source rectangles and dimensions remain integers until the layout boundary.
        public Size ItemSize => new Size(ItemWidth, ItemHeight) / Scale;

        public int ImageMarginWidth { get; }

        public int ItemWidth { get; }

        public int ItemHeight { get; }

        public Rect TextRectangle { get; }

        public Rect ImageRectangle { get; }

        public Rect ArrowRectangle { get; }

        public Thickness Padding { get; }

        public Thickness TextPadding { get; }

        public int PopupWidth => ItemWidth + 1;

        public Thickness GetTextPadding(MenuItem item) => _itemTextPadding[item];

        public Thickness GetShortcutPadding(MenuItem item)
        {
            Thickness padding = GetTextPadding(item);
            return new Thickness(padding.Left, Math.Max(0, ((int)TextRectangle.Height - _shortcutHeights[item]) / 2), padding.Right, 0);
        }

        internal static int MeasureCaptionHeight(MenuItem item)
            => MeasureCaptionHeight(item, CreateFontMetrics(item, 1));

        private static int MeasureCaptionHeight(MenuItem item, TextBlock label)
        {
            // GDI's text rectangle can be shorter than the lines Avalonia actually draws.
            label.Text = item.Header as string;
            label.Measure(Size.Infinity);
            return (int)Math.Ceiling(label.DesiredSize.Height);
        }

        internal static int GetItemHeight(int textHeight, out int textRectangleHeight, double scale = 1, int imageSize = 16,
            int imagePadding = 2, int textPadding = 1)
        {
            int height = Math.Max(textHeight + (2 * textPadding), imageSize + (2 * imagePadding));
            textRectangleHeight = height - (2 * textPadding);

            // ToolStripMenuItem.DefaultPadding scales each one-pixel side separately.
            return height + (height % 2) + (2 * (int)Math.Round(scale));
        }

        internal static string GetShortcut(MenuItem item)
            => WinFormsToolStripMenuSizer.GetShortcutDisplayString(item)
                ?? ToolStripKeyGestureConverter.GetWindowsShortcut(item.InputGesture)
                ?? item.InputGesture?.ToString()
                ?? string.Empty;

        private static TextBlock CreateFontMetrics(TemplatedControl owner, double scale, TemplatedControl? parent = null)
            => new()
            {
                FontFamily = parent is null || owner.IsSet(TemplatedControl.FontFamilyProperty) ? owner.FontFamily : parent.FontFamily,
                FontSize = (parent is null || owner.IsSet(TemplatedControl.FontSizeProperty) ? owner.FontSize : parent.FontSize) * scale,
                FontStyle = parent is null || owner.IsSet(TemplatedControl.FontStyleProperty) ? owner.FontStyle : parent.FontStyle,
                FontWeight = parent is null || owner.IsSet(TemplatedControl.FontWeightProperty) ? owner.FontWeight : parent.FontWeight,
            };

        private static string ToSourceText(string text)
        {
            StringBuilder source = new(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character == '_')
                {
                    if (index + 1 < text.Length && text[index + 1] == '_')
                    {
                        source.Append('_');
                        index++;
                    }
                    else
                    {
                        source.Append('&');
                    }
                }
                else
                {
                    source.Append(character);
                    if (character == '&')
                    {
                        source.Append('&');
                    }
                }
            }

            return source.ToString();
        }
    }
}
