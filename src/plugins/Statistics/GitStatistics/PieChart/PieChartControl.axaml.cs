using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using GitUI.Compat;
using Color = Avalonia.Media.Color;
using Point = Avalonia.Point;
using AvaloniaToolTip = Avalonia.Controls.ToolTip;

namespace GitExtensions.Plugins.GitStatistics.PieChart;

/// <summary>
///   A PieChartControl for showing statistics.
/// </summary>
public partial class PieChartControl : UserControl
{
    private double _bottomMargin;
    private Color[] _colors = PieChart3D.DefaultColors;
    private int _defaultToolTipAutoPopDelay;
    private EdgeColorType _edgeColorType = EdgeColorType.SystemColor;
    private double _edgeLineWidth = 1;
    private bool _fitChart;
    private int _highlightedIndex = -1;
    private float _initialAngle;
    private double _leftMargin;
    private PieChart3D? _pieChart;
    private double[] _relativeSliceDisplacements = [0];
    private double _rightMargin;
    private ShadowStyle _shadowStyle = ShadowStyle.GradualShadow;
    private double _sliceRelativeHeight;
    private object[]? _tags;
    private readonly DispatcherTimer _toolTipAutoPopTimer = new();
    private double _topMargin;
    private decimal[] _values = [];

    /// <summary>
    ///   Initializes the <c>PieChartControl</c>.
    /// </summary>
    public PieChartControl()
    {
        InitializeComponent();
        DesignPreview.Populate(() => SetValues([8, 5, 3]));
        SizeChanged += (_, args) => OnResize(args);

        // Avalonia has a shorter default initial delay and no AutoPopDelay.
        const int initialDelay = 500;
        AvaloniaToolTip.SetShowDelay(this, initialDelay);
        _defaultToolTipAutoPopDelay = 10 * initialDelay;
        _toolTipAutoPopTimer.Interval = TimeSpan.FromMilliseconds(_defaultToolTipAutoPopDelay);
        _toolTipAutoPopTimer.Tick += (_, _) => AvaloniaToolTip.SetIsOpen(this, false);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == AvaloniaToolTip.IsOpenProperty)
            {
                _toolTipAutoPopTimer.IsEnabled = AvaloniaToolTip.GetIsOpen(this);
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _toolTipAutoPopTimer.Stop();
            _toolTipAutoPopTimer.Interval = TimeSpan.FromMilliseconds(_defaultToolTipAutoPopDelay);
        };
    }

    /// <summary>
        ///   Gets or sets the tool tips.
        /// </summary>
        /// <value>The tool tips.</value>
    public string[]? ToolTips { get; set; }

    /// <summary>
        ///   Sets the initial angle from which pies are drawn.
        /// </summary>
    public float InitialAngle
    {
        get => _initialAngle;
        set
        {
            _initialAngle = value;
            InvalidateVisual();
        }
    }

    /// <summary>
        ///   Sets the left margin for the chart.
        /// </summary>
    public void SetLeftMargin(float value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        _leftMargin = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the right margin for the chart.
        /// </summary>
    public void SetRightMargin(float value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        _rightMargin = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the top margin for the chart.
        /// </summary>
    public void SetTopMargin(float value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        _topMargin = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the bottom margin for the chart.
        /// </summary>
    public void SetBottomMargin(float value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        _bottomMargin = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the indicator if chart should fit the bounding rectangle
        ///   exactly.
        /// </summary>
    public void SetFitChart(bool value)
    {
        _fitChart = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets values to be represented by the chart.
        /// </summary>
    public void SetValues(decimal[] value)
    {
        _values = value;

        // Avalonia defers rendering to the compositor; queued pointer input can still see the previous chart.
        _pieChart = null;
        UpdateHover(index: -1);
        InvalidateVisual();
    }

    public void SetTags(object[] value)
    {
        _tags = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets colors to be used for rendering pie slices.
        /// </summary>
    public void SetColors(Color[] value)
    {
        _colors = value.Length == 0 ? PieChart3D.DefaultColors : value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets values for slice displacements.
        /// </summary>
    public void SetSliceRelativeDisplacements(float[] value)
    {
        _relativeSliceDisplacements = value.Select(item => (double)item).ToArray();
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets pie slice relative height.
        /// </summary>
    public void SetSliceRelativeHeight(float value)
    {
        _sliceRelativeHeight = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the shadow style.
        /// </summary>
    public void SetShadowStyle(ShadowStyle value)
    {
        _shadowStyle = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the edge color type.
        /// </summary>
    public void SetEdgeColorType(EdgeColorType value)
    {
        _edgeColorType = value;
        InvalidateVisual();
    }

    /// <summary>
        ///   Sets the edge lines width.
        /// </summary>
    public void SetEdgeLineWidth(float value)
    {
        _edgeLineWidth = value;
        InvalidateVisual();
    }

    /// <summary>
    ///   Handles <c>Render</c> event.
    /// </summary>
    /// <param name = "context">
    ///   <c>DrawingContext</c> object.
    /// </param>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        OnPaint(context);
    }

    /// <summary>
    ///   Handles <c>OnPaint</c> event.
    /// </summary>
    /// <param name = "args">
    ///   <c>DrawingContext</c> object.
    /// </param>
    protected void OnPaint(DrawingContext args)
    {
        DoDraw(args);
    }

    /// <summary>
    ///   Handles <c>OnResize</c> event.
    /// </summary>
    protected void OnResize(SizeChangedEventArgs args)
    {
        _pieChart = null;
        InvalidateVisual();
    }

    /// <summary>
    ///   Sets values for the chart and draws them.
    /// </summary>
    /// <param name = "graphics">
    ///   DrawingContext object used for drawing.
    /// </param>
    protected void DoDraw(DrawingContext graphics)
    {
        _pieChart = CreateChart();
        _pieChart?.Draw(graphics);
    }

    private bool HasNonZeroValue()
    {
        return _values.Any(value => value != 0);
    }

    // Avalonia receives pointer entry and applies the original hover delay to its owner-local timer.
    protected override void OnPointerEntered(PointerEventArgs e)
        => OnMouseEnter(e);

    protected void OnMouseEnter(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _defaultToolTipAutoPopDelay = (int)_toolTipAutoPopTimer.Interval.TotalMilliseconds;
        _toolTipAutoPopTimer.Interval = TimeSpan.FromMilliseconds(short.MaxValue);
    }

    protected override void OnPointerExited(PointerEventArgs e)
        => OnMouseLeave(e);

    protected void OnMouseLeave(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        AvaloniaToolTip.SetIsOpen(this, false);
        AvaloniaToolTip.SetTip(this, null);
        _toolTipAutoPopTimer.Interval = TimeSpan.FromMilliseconds(_defaultToolTipAutoPopDelay);
        if (_highlightedIndex != -1)
        {
            _highlightedIndex = -1;
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
        => OnMouseMove(e);

    protected void OnMouseMove(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int index = FindSlice(e.GetPosition(this));
        UpdateHover(index);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
        => OnMouseDown(e);

    protected void OnMouseDown(PointerPressedEventArgs e)
    {
        int index = FindSlice(e.GetPosition(this));
        UpdateHover(index);
        if (index != -1)
        {
            SelectSlice(index);
            e.Handled = true;
        }

        base.OnPointerPressed(e);
    }

    public event EventHandler<SliceSelectedArgs>? SliceSelected;

    private PieChart3D? CreateChart()
    {
        if (_values.Length == 0 || !HasNonZeroValue())
        {
            return null;
        }

        // Handles size changes.
        double availableWidth = Bounds.Width - _leftMargin - _rightMargin;
        double availableHeight = Bounds.Height - _topMargin - _bottomMargin;

        // if the width or height if <=0 an exception would be thrown -> exit method..
        if (availableWidth <= 0 || availableHeight <= 0)
        {
            return null;
        }

        PieChart3D chart = new(
            _leftMargin,
            _topMargin,
            availableWidth,
            availableHeight,
            _values,
            _colors,
            _sliceRelativeHeight)
        {
            FitToBoundingRectangle = _fitChart,
            EdgeColorType = _edgeColorType,
            EdgeLineWidth = _edgeLineWidth,
            ShadowStyle = _shadowStyle,
            HighlightedIndex = _highlightedIndex,
        };
        chart.SetInitialAngle(InitialAngle);
        chart.SetSliceRelativeDisplacements(_relativeSliceDisplacements);
        return chart;
    }

    private int FindSlice(Point point)
    {
        _pieChart ??= CreateChart();
        return _pieChart?.FindPieSliceUnderPoint(point) ?? -1;
    }

    private void UpdateHover(int index)
    {
        if (index == -1)
        {
            AvaloniaToolTip.SetIsOpen(this, false);
        }

        AvaloniaToolTip.SetTip(this, index == -1 ? null : GetToolTip(index));
        Cursor = index == -1 ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        if (_highlightedIndex != index)
        {
            _highlightedIndex = index;
            InvalidateVisual();
        }
    }

    private string GetToolTip(int index)
        => ToolTips is not null && index < ToolTips.Length && ToolTips[index].Length > 0
            ? ToolTips[index]
            : _values[index].ToString(CultureInfo.CurrentCulture);

    private void SelectSlice(int index)
        => SliceSelected?.Invoke(
            this,
            new SliceSelectedArgs(
                _values[index],
                GetToolTip(index),
                _tags is not null && index < _tags.Length ? _tags[index] : null));
}
