using Avalonia.Controls;
using Avalonia.Controls.Documents;

namespace GitUI.Compat;

internal sealed class GridSplitterTarget : IPersistedSplitter
{
    private readonly Grid _splitter;
    private readonly GridSplitter _handle;
    private readonly bool _columns;
    private readonly int _index;
    private readonly int _splitterWidth;
    private readonly bool _usesFontScaledDefault;
    private double _distance;
    private double _referenceSize;
    private double _referenceDistance;
    private GridLength _leading;
    private GridLength _trailing;
    private bool _panel1Collapsed;
    private bool _panel2Collapsed;
    private readonly Dictionary<Control, bool> _visibility = [];

    public GridSplitterTarget(Grid splitter, FixedPanel fixedPanel, int? designFontWidth = null)
    {
        _splitter = splitter;
        FixedPanel = fixedPanel;
        _handle = splitter.Children.OfType<GridSplitter>().Single();
        _columns = _handle.ResizeDirection == GridResizeDirection.Columns
            || (_handle.ResizeDirection == GridResizeDirection.Auto && Grid.GetColumn(_handle) > 0);
        _index = _columns ? Grid.GetColumn(_handle) : Grid.GetRow(_handle);
        if (_index <= 0)
        {
            throw new InvalidOperationException("A persisted GridSplitter must follow its leading pane.");
        }

        _leading = GetLength(_index - 1);
        _trailing = GetLength(_index + 1);
        _splitterWidth = Convert.ToInt32(GetLength(_index).Value);
        _distance = _leading.IsAbsolute ? _leading.Value : 0;
        _splitter.SizeChanged += (_, _) => Resize();
        _handle.DragCompleted += (_, _) =>
        {
            _referenceSize = SplitterSize;
            _referenceDistance = SplitterDistance;
        };
        if (_columns)
        {
            splitter.ColumnDefinitions[_index - 1].MinWidth = Math.Max(25, splitter.ColumnDefinitions[_index - 1].MinWidth);
            splitter.ColumnDefinitions[_index + 1].MinWidth = Math.Max(25, splitter.ColumnDefinitions[_index + 1].MinWidth);
        }
        else
        {
            splitter.RowDefinitions[_index - 1].MinHeight = Math.Max(25, splitter.RowDefinitions[_index - 1].MinHeight);
            splitter.RowDefinitions[_index + 1].MinHeight = Math.Max(25, splitter.RowDefinitions[_index + 1].MinHeight);
        }

        if (designFontWidth is int designWidth && _columns && FixedPanel == FixedPanel.Panel1 && _leading.IsAbsolute)
        {
            _usesFontScaledDefault = true;
            double designDistance = _leading.Value;
            WinFormsTextMeasurer.ObserveRenderScaling(splitter, RefreshDesignerDistance);
            splitter.PropertyChanged += (_, e) =>
            {
                if (TopLevel.GetTopLevel(splitter) is not null && (e.Property == TextElement.FontFamilyProperty || e.Property == TextElement.FontSizeProperty
                    || e.Property == TextElement.FontStyleProperty || e.Property == TextElement.FontWeightProperty))
                {
                    RefreshDesignerDistance();
                }
            };
            if (TopLevel.GetTopLevel(splitter) is not null)
            {
                RefreshDesignerDistance();
            }

            void RefreshDesignerDistance()
            {
                bool collapsed = _panel1Collapsed || _panel2Collapsed;
                if (_referenceSize > 0 || (!collapsed && GetLength(_index - 1) != _leading))
                {
                    return;
                }

                double scale = WinFormsTextMeasurer.GetRenderScaling(splitter);
                int unit = WinFormsTextMeasurer.GetFontAutoScaleWidth(splitter, scale);
                _distance = Math.Round((float)designDistance * (unit / (float)designWidth)) / scale;
                _leading = new GridLength(_distance);
                if (!collapsed)
                {
                    SetLength(_index - 1, _leading);
                }
            }
        }
    }

    public double SplitterSize => _columns ? _splitter.Bounds.Width : _splitter.Bounds.Height;
    public FixedPanel FixedPanel { get; }
    public int SplitterWidth => _splitterWidth;
    public int Panel1MinSize => Convert.ToInt32(_columns
        ? _splitter.ColumnDefinitions[_index - 1].MinWidth : _splitter.RowDefinitions[_index - 1].MinHeight);
    public int Panel2MinSize => Convert.ToInt32(_columns
        ? _splitter.ColumnDefinitions[_index + 1].MinWidth : _splitter.RowDefinitions[_index + 1].MinHeight);
    public float FontSize => (float)(_splitter.GetValue(TextElement.FontSizeProperty) * 72 / 96);

    public double SplitterDistance
    {
        get => _panel1Collapsed || _panel2Collapsed
            ? _distance
            : _columns ? _splitter.ColumnDefinitions[_index - 1].ActualWidth : _splitter.RowDefinitions[_index - 1].ActualHeight;
        set
        {
            _distance = value;
            _referenceSize = SplitterSize;
            _referenceDistance = value;
            double trailing = Math.Max(0, SplitterSize - SplitterWidth - value);
            _leading = FixedPanel == FixedPanel.Panel2 ? new GridLength(1, GridUnitType.Star) : new GridLength(value);
            _trailing = FixedPanel == FixedPanel.Panel2 ? new GridLength(trailing) : new GridLength(1, GridUnitType.Star);
            ApplyLayout();
        }
    }

    public bool Panel1Collapsed
    {
        get => _panel1Collapsed;
        set => SetCollapsed(value, panel1: true);
    }

    public bool Panel2Collapsed
    {
        get => _panel2Collapsed;
        set => SetCollapsed(value, panel1: false);
    }

    internal static void SetPanelPadding(Grid splitter, int pixels)
    {
        WinFormsTextMeasurer.ObserveRenderScaling(splitter, () =>
        {
            // The panel frame and its content are siblings so both retain their grid row on collapse.
            Avalonia.Thickness padding = new(pixels / WinFormsTextMeasurer.GetRenderScaling(splitter));
            foreach (Control child in splitter.Children)
            {
                if (child is Border frame)
                {
                    frame.BorderThickness = padding;
                }
                else if (child is Grid panel)
                {
                    panel.Margin = padding;
                }
            }
        });
    }

    private void Resize()
    {
        if (FixedPanel != FixedPanel.None || _panel1Collapsed || _panel2Collapsed || SplitterSize <= 0)
        {
            return;
        }

        if (_referenceSize <= 0)
        {
            _referenceSize = SplitterSize;
            _referenceDistance = SplitterDistance;
            return;
        }

        _distance = Math.Clamp(Math.Floor(_referenceDistance * SplitterSize / _referenceSize), Panel1MinSize, Math.Max(Panel1MinSize, SplitterSize - Panel2MinSize - SplitterWidth));
        _leading = new GridLength(_distance);
        ApplyLayout();
    }

    private GridLength GetLength(int index) => _columns ? _splitter.ColumnDefinitions[index].Width : _splitter.RowDefinitions[index].Height;

    private void SetLength(int index, GridLength length)
    {
        if (_columns)
        {
            _splitter.ColumnDefinitions[index].Width = length;
        }
        else
        {
            _splitter.RowDefinitions[index].Height = length;
        }
    }

    private void SetCollapsed(bool value, bool panel1)
    {
        if ((panel1 ? _panel1Collapsed : _panel2Collapsed) == value)
        {
            return;
        }

        if (value && (panel1 ? _panel2Collapsed : _panel1Collapsed))
        {
            SetCollapsed(false, !panel1);
        }

        if (!_panel1Collapsed && !_panel2Collapsed)
        {
            // A keyboard adjustment can change the grid length without a drag completion.
            if (_usesFontScaledDefault && GetLength(_index - 1) != _leading)
            {
                _referenceSize = SplitterSize;
                _referenceDistance = SplitterDistance;
            }

            _distance = SplitterDistance;
            _leading = GetLength(_index - 1);
            _trailing = GetLength(_index + 1);
        }

        if (panel1)
        {
            _panel1Collapsed = value;
        }
        else
        {
            _panel2Collapsed = value;
        }

        int panelIndex = panel1 ? _index - 1 : _index + 1;
        foreach (Control child in _splitter.Children.Where(child => (_columns ? Grid.GetColumn(child) : Grid.GetRow(child)) == panelIndex))
        {
            if (value)
            {
                _visibility[child] = child.IsVisible;
                child.IsVisible = false;
            }
            else if (_visibility.Remove(child, out bool visible))
            {
                child.IsVisible = visible;
            }
        }

        ApplyLayout();
        Resize();
    }

    private void ApplyLayout()
    {
        if (_columns)
        {
            _splitter.ColumnDefinitions[_index - 1].MinWidth = _panel1Collapsed ? 0 : 25;
            _splitter.ColumnDefinitions[_index + 1].MinWidth = _panel2Collapsed ? 0 : 25;
        }
        else
        {
            _splitter.RowDefinitions[_index - 1].MinHeight = _panel1Collapsed ? 0 : 25;
            _splitter.RowDefinitions[_index + 1].MinHeight = _panel2Collapsed ? 0 : 25;
        }

        SetLength(_index - 1, _panel1Collapsed ? new GridLength(0) : _panel2Collapsed ? new GridLength(1, GridUnitType.Star) : _leading);
        SetLength(_index + 1, _panel2Collapsed ? new GridLength(0) : _panel1Collapsed ? new GridLength(1, GridUnitType.Star) : _trailing);
        bool visible = !_panel1Collapsed && !_panel2Collapsed;
        SetLength(_index, new GridLength(visible ? _splitterWidth : 0));
        _handle.IsVisible = visible;
    }
}
