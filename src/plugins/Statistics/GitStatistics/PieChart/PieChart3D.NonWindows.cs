using Avalonia;
using Avalonia.Media;
using GitExtensions.Extensibility;
using GitExtUtils.GitUI.Theming;
using GitUI.Theming;
using Microsoft;
using Color = Avalonia.Media.Color;
using DrawingColor = System.Drawing.Color;
using Point = Avalonia.Point;
using RectangleF = System.Drawing.RectangleF;
using Size = Avalonia.Size;
using SizeF = System.Drawing.SizeF;

namespace GitExtensions.Plugins.GitStatistics.PieChart;

/// <summary>
///   Object representing a pie chart.
/// </summary>
public class PieChart3D
{
    private const double FullCircle = 360;
    private const double HalfCircle = 180;
    private const double DegreesToRadians = Math.PI / HalfCircle;

    internal static readonly Color[] DefaultColors =
    [
        Colors.Red,
        Colors.Green,
        Colors.Blue,
        Colors.Yellow,
        Colors.Purple,
        Colors.Olive,
        Colors.Navy,
        Colors.Aqua,
        Colors.Lime,
        Colors.Maroon,
        Colors.Teal,
        Colors.Fuchsia,
    ];

    private Rect _bounds;

    /// <summary>
    ///   Initial angle from which chart is drawn.
    /// </summary>
    protected double InitialAngle;

    /// <summary>
    ///   Array of ordered pie slices constituting the chart, starting from
    ///   270 degrees axis.
    /// </summary>
    protected PieSlice[] PieSlices = [];

    /// <summary>
    ///   Array of colors used for rendering.
    /// </summary>
    protected Color[] SliceColors = [];

    /// <summary>
    ///   Array of relative displacements from the common center.
    /// </summary>
    protected double[] SliceRelativeDisplacements = [0];

    /// <summary>
    ///   Slice relative height.
    /// </summary>
    protected double SliceRelativeHeight;

    /// <summary>
    ///   Array of values to be presented by the chart.
    /// </summary>
    protected decimal[] Values = [];

    /// <summary>
    ///   Initializes an empty instance of <c>PieChart3D</c>.
    /// </summary>
    protected PieChart3D()
    {
        SliceColors = [.. DefaultColors];
        HighlightedIndex = -1;
        FitToBoundingRectangle = true;
        ShadowStyle = ShadowStyle.NoShadow;
        EdgeLineWidth = 1F;
        EdgeColorType = EdgeColorType.SystemColor;
    }

    /// <summary>
    ///   Initializes an instance of a flat <c>PieChart3D</c> with
    ///   specified bounds, values to chart and relative thickness.
    /// </summary>
    /// <param name = "xBoundingRect">
    ///   x-coordinate of the upper-left corner of the rectangle that
    ///   bounds the chart.
    /// </param>
    /// <param name = "yBoundingRect">
    ///   y-coordinate of the upper-left corner of the rectangle that
    ///   bounds the chart.
    /// </param>
    /// <param name = "widthBoundingRect">
    ///   Width of the rectangle that bounds the chart.
    /// </param>
    /// <param name = "heightBoundingRect">
    ///   Height of the rectangle that bounds the chart.
    /// </param>
    /// <param name = "values">
    ///   An array of <c>decimal</c> values to chart.
    /// </param>
    public PieChart3D(float xBoundingRect, float yBoundingRect, float widthBoundingRect, float heightBoundingRect,
                      decimal[] values) : this()
    {
        _bounds = new Rect(xBoundingRect, yBoundingRect, widthBoundingRect, heightBoundingRect);
        SetValues(values);
    }

    /// <summary>
    ///   Initializes an instance of <c>PieChart3D</c> with specified
    ///   bounds, values to chart and relative thickness.
    /// </summary>
    /// <param name = "xBoundingRect">
    ///   x-coordinate of the upper-left corner of the rectangle bounding
    ///   the chart.
    /// </param>
    /// <param name = "yBoundingRect">
    ///   y-coordinate of the upper-left corner of the rectangle bounding
    ///   the chart.
    /// </param>
    /// <param name = "widthBoundingRect">
    ///   Width of the rectangle bounding the chart.
    /// </param>
    /// <param name = "heightBoundingRect">
    ///   Height of the rectangle bounding the chart.
    /// </param>
    /// <param name = "values">
    ///   An array of <c>decimal</c> values to chart.
    /// </param>
    /// <param name = "sliceRelativeHeight">
    ///   Thickness of the pie slice to chart relative to the height of the
    ///   bounding rectangle.
    /// </param>
    public PieChart3D(float xBoundingRect, float yBoundingRect, float widthBoundingRect, float heightBoundingRect,
                      decimal[] values, float sliceRelativeHeight)
        : this(xBoundingRect, yBoundingRect, widthBoundingRect, heightBoundingRect, values)
    {
        SliceRelativeHeight = sliceRelativeHeight;
    }

    /// <summary>
    ///   Initializes a new instance of <c>PieChart3D</c> with given bounds,
    ///   array of values and pie slice thickness.
    /// </summary>
    /// <param name = "boundingRectangle">
    ///   Bounding rectangle.
    /// </param>
    /// <param name = "values">
    ///   Array of values to initialize with.
    /// </param>
    // The rectangle supplies its height separately from its vertical origin.
    public PieChart3D(RectangleF boundingRectangle, decimal[] values, float sliceRelativeHeight)
        : this(
            boundingRectangle.X, boundingRectangle.Y, boundingRectangle.Width, boundingRectangle.Height, values,
            sliceRelativeHeight)
    {
    }

    /// <summary>
    ///   Initializes a new instance of <c>PieChart3D</c> with given bounds,
    ///   array of values and relative pie slice height.
    /// </summary>
    /// <param name = "xBoundingRect">
    ///   x-coordinate of the upper-left corner of the rectangle bounding
    ///   the chart.
    /// </param>
    /// <param name = "yBoundingRect">
    ///   y-coordinate of the upper-left corner of the rectangle bounding
    ///   the chart.
    /// </param>
    /// <param name = "widthBoundingRect">
    ///   Width of the rectangle bounding the chart.
    /// </param>
    /// <param name = "heightBoundingRect">
    ///   Height of the rectangle bounding the chart.
    /// </param>
    /// <param name = "values">
    ///   An array of <c>decimal</c> values to chart.
    /// </param>
    /// <param name = "sliceColors">
    ///   An array of colors used to render slices.
    /// </param>
    /// <param name = "sliceRelativeHeight">
    ///   Thickness of the slice to chart relative to the height of the
    ///   bounding rectangle.
    /// </param>
    public PieChart3D(
        double xBoundingRect,
        double yBoundingRect,
        double widthBoundingRect,
        double heightBoundingRect,
        decimal[] values,
        Color[] sliceColors,
        double sliceRelativeHeight)
    {
        _bounds = new Rect(xBoundingRect, yBoundingRect, widthBoundingRect, heightBoundingRect);

        // Sets values to be displayed on the chart.
        Values = values;

        // Sets colors used for individual pie slices.
        SliceColors = sliceColors;

        // Sets slice height, relative to the top ellipse semi-axis. Must be less than or equal to 0.5.
        SliceRelativeHeight = Math.Max(0, sliceRelativeHeight);
    }

    /// <summary>
    ///   Initializes a new instance of <c>PieChart3D</c> with given bounds,
    ///   array of values and corresponding colors.
    /// </summary>
    /// <param name = "boundingRectangle">
    ///   Bounding rectangle.
    /// </param>
    /// <param name = "values">
    ///   Array of values to chart.
    /// </param>
    /// <param name = "sliceColors">
    ///   Colors used for rendering individual slices.
    /// </param>
    /// <param name = "sliceRelativeHeight">
    ///   Pie slice relative height.
    /// </param>
    public PieChart3D(RectangleF boundingRectangle, decimal[] values, Color[] sliceColors, float sliceRelativeHeight)
        : this(boundingRectangle, values, sliceRelativeHeight)
    {
        SliceColors = sliceColors;
    }

    /// <summary>
    ///   Sets slice edge color mode. If set to <c>PenColor</c> (default),
    ///   then value set by <c>EdgeColor</c> property is used.
    /// </summary>
    public EdgeColorType EdgeColorType { protected get; set; } = EdgeColorType.SystemColor;

    /// <summary>
    ///   Sets slice edge line width. If not set, default value is 1.
    /// </summary>
    public double EdgeLineWidth { protected get; set; } = 1;

    /// <summary>
    ///   Gets or sets the width of the bounding rectangle.
    /// </summary>
    public float Width
    {
        get => (float)_bounds.Width;
        set => _bounds = new Rect(_bounds.X, _bounds.Y, value, _bounds.Height);
    }

    /// <summary>
    ///   Gets or sets the height of the bounding rectangle.
    /// </summary>
    public float Height
    {
        get => (float)_bounds.Height;
        set => _bounds = new Rect(_bounds.X, _bounds.Y, _bounds.Width, value);
    }

    /// <summary>
    ///   Gets the y-coordinate of the bounding rectangle top edge.
    /// </summary>
    public float Top => Y;

    /// <summary>
    ///   Gets the y-coordinate of the bounding rectangle bottom edge.
    /// </summary>
    public float Bottom => Y + Height;

    /// <summary>
    ///   Gets the x-coordinate of the bounding rectangle left edge.
    /// </summary>
    public float Left => X;

    /// <summary>
    ///   Gets the x-coordinate of the bounding rectangle right edge.
    /// </summary>
    public float Right => X + Width;

    /// <summary>
    ///   Gets or sets the x-coordinate of the upper-left corner of the
    ///   bounding rectangle.
    /// </summary>
    public float X => (float)_bounds.X;

    /// <summary>
    ///   Gets or sets the y-coordinate of the upper-left corner of the
    ///   bounding rectangle.
    /// </summary>
    public float Y => (float)_bounds.Y;

    /// <summary>
    ///   Sets the shadowing style used.
    /// </summary>
    public ShadowStyle ShadowStyle { protected get; set; } = ShadowStyle.GradualShadow;

    /// <summary>
    ///   Sets the flag that controls if chart is fit to bounding rectangle
    ///   exactly.
    /// </summary>
    public bool FitToBoundingRectangle { protected get; set; }

    public int HighlightedIndex { protected get; set; } = -1;

    /// <summary>
    ///   Finds the largest displacement.
    /// </summary>
    protected double LargestDisplacement
        => Math.Max(0, SliceRelativeDisplacements.Take(Values.Length).DefaultIfEmpty(0).Max());

    /// <summary>
    ///   Gets the top ellipse size.
    /// </summary>
    protected Size TopEllipseSize
    {
        get
        {
            double factor = 1 + LargestDisplacement;
            double widthTopEllipse = _bounds.Width / factor;
            double heightTopEllipse = _bounds.Height / factor * (1 - SliceRelativeHeight);
            return new Size(widthTopEllipse, heightTopEllipse);
        }
    }

    /// <summary>
    ///   Gets the ellipse defined by largest displacement.
    /// </summary>
    protected Size LargestDisplacementEllipseSize
    {
        get
        {
            double factor = LargestDisplacement;
            Size ellipseSize = TopEllipseSize;
            return new Size(ellipseSize.Width * factor, ellipseSize.Height * factor);
        }
    }

    /// <summary>
    ///   Calculates the pie height.
    /// </summary>
    protected double PieHeight => _bounds.Height / (1 + LargestDisplacement) * SliceRelativeHeight;

    internal int SliceCount => PieSlices.Length;

    internal Color GetSliceColor(int index) => PieSlices.Single(slice => slice.Index == index).Color;

    internal Color GetEdgeColor(int index)
        => CreatePen(PieSlices.Single(slice => slice.Index == index).Color)?.Brush is ISolidColorBrush brush
            ? brush.Color
            : Colors.Transparent;

    public void SetValues(decimal[] values)
    {
        Requires.NotNullOrEmpty(values, nameof(values));

        Values = values;
    }

    public void SetColors(Color[] value)
    {
        SliceColors = value;
    }

    /// <summary>
    ///   Sets slice height, relative to the top ellipse semi-axis. Must be
    ///   less than or equal to 0.5.
    /// </summary>
    public void SetSliceRelativeHeight(float value)
    {
        DebugHelpers.Assert(value <= 0.5F, "value <= 0.5F");
        SliceRelativeHeight = value;
    }

    /// <summary>
    ///   Sets the slice displacement relative to the ellipse semi-axis.
    ///   Must be less than 1.
    /// </summary>
    public void SetSliceRelativeDisplacement(float value)
    {
        DebugHelpers.Assert(IsDisplacementValid(value), "IsDisplacementValid(value)");
        SliceRelativeDisplacements = [value];
    }

    /// <summary>
    ///   Sets the slice displacement relative to the ellipse semi-axis.
    ///   Must be less than 1.
    /// </summary>
    public void SetSliceRelativeDisplacements(double[] value)
    {
        SliceRelativeDisplacements = value.Length == 0 ? [0] : value;
        DebugHelpers.Assert(AreDisplacementsValid(value), "AreDisplacementsValid(value)");
    }

    /// <summary>
    ///   Gets or sets the size of the entire pie chart.
    /// </summary>
    public void SetChartSize(SizeF value)
    {
        Width = value.Width;
        Height = value.Height;
    }

    /// <summary>
    ///   Sets the initial angle from which pies are placed.
    /// </summary>
    public void SetInitialAngle(double value)
    {
        InitialAngle = value;
    }

    /// <summary>
    ///   Draws the chart.
    /// </summary>
    /// <param name = "graphics">
    ///   <c>DrawingContext</c> object used for drawing.
    /// </param>
    public void Draw(DrawingContext graphics)
    {
        InitializePieSlices();
        if (PieSlices.Length > 0)
        {
            if (FitToBoundingRectangle && LargestDisplacement > 0)
            {
                ReadjustSlices(GetFittingRectangle());
            }

            DrawSliceSides(graphics);
        }

        DrawTops(graphics);
    }

    /// <summary>
    ///   Searches the chart to find the index of the pie slice which
    ///   contains point given. Search order goes in the direction opposite
    ///   to drawing order.
    /// </summary>
    /// <param name = "point">
    ///   <c>PointF</c> point for which pie slice is searched for.
    /// </param>
    /// <returns>
    ///   Index of the corresponding pie slice, or -1 if none is found.
    /// </returns>
    public int FindPieSliceUnderPoint(Point point)
    {
        if (PieSlices.Length == 0)
        {
            return -1;
        }

        // first check tops
        for (int i = 0; i < PieSlices.Length; ++i)
        {
            PieSlice slice = PieSlices[i];
            if (slice.PieSliceContainsPoint(point))
            {
                return slice.Index;
            }
        }

        // split the backmost (at 270 degrees) pie slice
        List<PieSlice> pieSlices = [.. PieSlices];
        PieSlice[] splitSlices = PieSlices[0].Split(270F);
        pieSlices[0] = splitSlices[0];
        if (splitSlices[1].SweepAngle > 0F)
        {
            pieSlices.Add(splitSlices[1]);
        }

        int indexFound = -1;

        // if not found yet, then check for peripheries
        int incrementIndex = 0;
        int decrementIndex = pieSlices.Count - 1;
        while (incrementIndex <= decrementIndex)
        {
            PieSlice sliceLeft = pieSlices[decrementIndex];
            double angle1 = 270 - sliceLeft.StartAngle;
            PieSlice sliceRight = pieSlices[incrementIndex];
            double angle2 = (sliceRight.EndAngle + 90) % 360;
            DebugHelpers.Assert(angle2 >= 0, "angle2 >= 0");
            if (angle2 < angle1)
            {
                if (sliceRight.PeripheryContainsPoint(point))
                {
                    indexFound = incrementIndex;
                }

                ++incrementIndex;
            }
            else
            {
                if (sliceLeft.PeripheryContainsPoint(point))
                {
                    indexFound = decrementIndex;
                }

                --decrementIndex;
            }
        }

        // check for start/stop sides, starting from the foremost
        if (indexFound < 0)
        {
            int foremostPieIndex = GetForemostPieSlice(pieSlices);

            // check for start sides from the foremost slice to the left
            // side
            int i = foremostPieIndex;
            while (i < pieSlices.Count)
            {
                PieSlice sliceLeft = pieSlices[i];
                if (sliceLeft.StartSideContainsPoint(point))
                {
                    indexFound = i;
                    break;
                }

                ++i;
            }

            // if not found yet, check end sides from the foremost to the right
            // side
            if (indexFound < 0)
            {
                i = foremostPieIndex;
                while (i >= 0)
                {
                    PieSlice sliceLeft = pieSlices[i];
                    if (sliceLeft.EndSideContainsPoint(point))
                    {
                        indexFound = i;
                        break;
                    }

                    --i;
                }
            }
        }

        // finally search for bottom sides
        if (indexFound < 0)
        {
            for (int i = 0; i < PieSlices.Length; ++i)
            {
                PieSlice slice = PieSlices[i];
                if (slice.BottomSurfaceSectionContainsPoint(point))
                {
                    return slice.Index;
                }
            }
        }

        if (indexFound > -1)
        {
            return pieSlices[indexFound].Index;
        }

        return -1;
    }

    /// <summary>
    ///   Return the index of the foremost pie slice i.e. the one crossing
    ///   90 degrees boundary.
    /// </summary>
    /// <param name = "pieSlices">
    ///   Array of <c>PieSlice</c> objects to examine.
    /// </param>
    /// <returns>
    ///   Index of the foremost pie slice.
    /// </returns>
    private static int GetForemostPieSlice(IReadOnlyList<PieSlice> pieSlices)
    {
        Requires.NotNullOrEmpty(pieSlices, nameof(pieSlices));

        for (int i = 0; i < pieSlices.Count; ++i)
        {
            PieSlice pieSlice = pieSlices[i];
            if (((pieSlice.StartAngle <= 90) && ((pieSlice.StartAngle + pieSlice.SweepAngle) >= 90)) ||
                ((pieSlice.StartAngle + pieSlice.SweepAngle > 360) && (pieSlice.StartAngle <= 450) &&
                 (pieSlice.StartAngle + pieSlice.SweepAngle) >= 450))
            {
                return i;
            }
        }

        DebugHelpers.Assert(false, "Foremost pie slice not found");
        return -1;
    }

    internal Point GetSliceHitPoint(int index)
    {
        PieSlice slice = PieSlices.Single(slice => slice.Index == index);
        double angle = (slice.StartAngle + (slice.SweepAngle / 2)) * DegreesToRadians;
        return new Point(
            slice.Center.X + (Math.Cos(angle) * slice.RadiusX * 0.55),
            slice.Center.Y + (Math.Sin(angle) * slice.RadiusY * 0.55));
    }

    /// <summary>
    ///   Finds the smallest rectangle int which chart fits entirely.
    /// </summary>
    /// <returns>
    ///   <c>RectangleF</c> into which all member slices fit.
    /// </returns>
    protected RectangleF GetFittingRectangle()
    {
        if (PieSlices.Length == 0)
        {
            return RectangleF.Empty;
        }

        RectangleF boundingRectangle = GetSliceFittingRectangle(PieSlices[0]);
        for (int i = 1; i < PieSlices.Length; ++i)
        {
            boundingRectangle = RectangleF.Union(boundingRectangle, GetSliceFittingRectangle(PieSlices[i]));
        }

        return boundingRectangle;

        // The native slices store their ellipse center and radii rather than a Drawing rectangle.
        static RectangleF GetSliceFittingRectangle(PieSlice slice)
        {
            double left = slice.Center.X;
            double right = left;
            double top = slice.Center.Y;
            double bottom = top + slice.Depth;
            IncludeAngle(slice.StartAngle);
            IncludeAngle(slice.EndAngle);
            for (int angle = 0; angle < FullCircle; angle += 90)
            {
                if (ContainsAngle(slice.StartAngle, slice.SweepAngle, angle))
                {
                    IncludeAngle(angle);
                }
            }

            return RectangleF.FromLTRB((float)left, (float)top, (float)right, (float)bottom);

            void IncludeAngle(double angle)
            {
                Point point = PointOnEllipse(slice, angle, bottom: false);
                left = Math.Min(left, point.X);
                right = Math.Max(right, point.X);
                top = Math.Min(top, point.Y);
                bottom = Math.Max(bottom, point.Y + slice.Depth);
            }
        }
    }

    /// <summary>
    ///   Readjusts each slice for new bounding rectangle.
    /// </summary>
    /// <param name = "newBoundingRectangle">
    ///   <c>RectangleF</c> representing new boundary.
    /// </param>
    protected void ReadjustSlices(RectangleF newBoundingRectangle)
    {
        if (newBoundingRectangle.Width <= 0 || newBoundingRectangle.Height <= 0)
        {
            return;
        }

        double xResizeFactor = _bounds.Width / newBoundingRectangle.Width;
        double yResizeFactor = _bounds.Height / newBoundingRectangle.Height;
        double xOffset = newBoundingRectangle.X - _bounds.X;
        double yOffset = newBoundingRectangle.Y - _bounds.Y;
        for (int i = 0; i < PieSlices.Length; i++)
        {
            PieSlice slice = PieSlices[i];
            double radiusX = slice.RadiusX * xResizeFactor;
            double radiusY = slice.RadiusY * yResizeFactor;
            PieSlices[i] = slice with
            {
                Center = new Point(
                    slice.Center.X - slice.RadiusX - xOffset + radiusX,
                    slice.Center.Y - slice.RadiusY - yOffset + radiusY),
                RadiusX = radiusX,
                RadiusY = radiusY,
                Depth = slice.Depth * yResizeFactor,
            };
        }
    }

    /// <summary>
    ///   Initializes pies.
    /// </summary>
    /// Creates a list of pies, starting with the pie that is crossing the
    /// 270 degrees boundary, i.e. "backmost" pie that always has to be
    /// drawn first to ensure correct surface overlapping.
    protected virtual void InitializePieSlices()
    {
        // calculates the sum of values required to evaluate sweep angles
        // for individual pies
        decimal positiveTotal = Values.Where(value => value > 0).Sum();
        if (positiveTotal <= 0 || _bounds.Width <= 0 || _bounds.Height <= 0)
        {
            PieSlices = [];
            return;
        }

        // some values and indices that will be used in the loop
        Size ellipseSize = TopEllipseSize;
        double depth = PieHeight;
        double radiusX = ellipseSize.Width / 2;
        double radiusY = ellipseSize.Height / 2;
        if (FitToBoundingRectangle && LargestDisplacement == 0)
        {
            // Keep the Avalonia outline inside the requested bounds for an undisplaced chart.
            radiusX = Math.Max(0, radiusX - 1);
            radiusY = Math.Max(0, radiusY - 1);
        }

        Point baseCenter = new(_bounds.X + (_bounds.Width / 2), _bounds.Y + (LargestDisplacementEllipseSize.Height / 2) + radiusY);
        List<PieSlice> slices = [];
        int colorIndex = 0;
        int backPieIndex = -1;
        int displacementIndex = 0;
        int maxDisplacementIndex = SliceRelativeDisplacements.Length - 1;
        double startAngle = NormalizeAngle(InitialAngle);
        for (int index = 0; index < Values.Length; index++)
        {
            decimal value = Values[index];
            if (value <= 0)
            {
                continue;
            }

            double sweepAngle = (double)(value / positiveTotal) * FullCircle;
            double middleAngle = startAngle + (sweepAngle / 2);

            // displacement from the center of the ellipse
            double displacement = SliceRelativeDisplacements[displacementIndex];
            Vector offset = GetSliceDisplacement(middleAngle, displacement);
            Point center = baseCenter + offset;

            Color sliceColor = AdaptBackColor(SliceColors[colorIndex]);

            // Collection of reordered pie slices mapped to original order.
            PieSlice slice = index == HighlightedIndex
                ? CreatePieSliceHighlighted(index, startAngle, sweepAngle, center, radiusX, radiusY, depth, sliceColor)
                : CreatePieSlice(index, startAngle, sweepAngle, center, radiusX, radiusY, depth, sliceColor);

            // the backmost pie is inserted to the front of the list for correct drawing
            if (backPieIndex > -1 || ((startAngle <= 270) && (startAngle + sweepAngle > 270)) ||
                ((startAngle >= 270) && (startAngle + sweepAngle > 630)))
            {
                ++backPieIndex;
                slices.Insert(backPieIndex, slice);
            }
            else
            {
                slices.Add(slice);
            }

            // increment displacementIndex only if there are more displacements available
            if (displacementIndex < maxDisplacementIndex)
            {
                ++displacementIndex;
            }

            ++colorIndex;

            // if all colors have been exhausted, reset color index
            if (colorIndex >= SliceColors.Length)
            {
                colorIndex = 0;
            }

            // prepare for the next pie slice
            startAngle += sweepAngle;
            if (startAngle > 360)
            {
                startAngle -= 360;
            }
        }

        PieSlices = [.. slices];
    }

    /// <summary>
    ///   Creates <c>PieSlice</c> object.
    /// </summary>
    /// <param name = "index">Index of the corresponding chart value.</param>
    /// <param name = "startAngle">
    ///   Starting angle.
    /// </param>
    /// <param name = "sweepAngle">
    ///   Sweep angle.
    /// </param>
    /// <param name = "center">Center of the ellipse used to draw the top surface of the slice.</param>
    /// <param name = "radiusX">Horizontal radius of that ellipse.</param>
    /// <param name = "radiusY">Vertical radius of that ellipse.</param>
    /// <param name = "depth">
    ///   Slice height.
    /// </param>
    /// <param name = "color">
    ///   Color used for slice rendering.
    /// </param>
    /// <returns>
    ///   <c>PieSlice</c> object with given values.
    /// </returns>
    // Avalonia slices carry a center and radii for their drawing and hit-testing geometry.
    protected virtual PieSlice CreatePieSlice(
        int index, double startAngle, double sweepAngle, Point center, double radiusX, double radiusY, double depth, Color color)
        => new(index, startAngle, sweepAngle, center, radiusX, radiusY, depth, color);

    /// <summary>
    ///   Creates highlighted <c>PieSlice</c> object.
    /// </summary>
    /// <param name = "index">Index of the corresponding chart value.</param>
    /// <param name = "startAngle">
    ///   Starting angle.
    /// </param>
    /// <param name = "sweepAngle">
    ///   Sweep angle.
    /// </param>
    /// <param name = "center">Center of the ellipse used to draw the top surface of the slice.</param>
    /// <param name = "radiusX">Horizontal radius of that ellipse.</param>
    /// <param name = "radiusY">Vertical radius of that ellipse.</param>
    /// <param name = "depth">
    ///   Slice height.
    /// </param>
    /// <param name = "color">
    ///   Color used for slice rendering.
    /// </param>
    /// <returns>
    ///   <c>PieSlice</c> object with given values.
    /// </returns>
    // Avalonia applies the highlight brush when drawing the slice.
    protected virtual PieSlice CreatePieSliceHighlighted(
        int index, double startAngle, double sweepAngle, Point center, double radiusX, double radiusY, double depth, Color color)
        => CreatePieSlice(index, startAngle, sweepAngle, center, radiusX, radiusY, depth, color);

    /// <summary>
    ///   Calculates the displacement for given angle.
    /// </summary>
    /// <param name = "angle">
    ///   Angle (in degrees).
    /// </param>
    /// <param name = "displacementFactor">
    ///   Displacement factor.
    /// </param>
    /// <returns>
    ///   <c>Vector</c> representing displacement.
    /// </returns>
    protected Vector GetSliceDisplacement(double angle, double displacementFactor)
    {
        DebugHelpers.Assert(IsDisplacementValid(displacementFactor), "displacementFactor is (>= 0F and <= 1F)");
        if (displacementFactor == 0)
        {
            return default;
        }

        Size size = TopEllipseSize;
        double radians = angle * DegreesToRadians;
        return new Vector(
            Math.Cos(radians) * size.Width / 2 * displacementFactor,
            Math.Sin(radians) * size.Height / 2 * displacementFactor);
    }

    /// <summary>
    ///   Draws outer peripheries of all slices.
    /// </summary>
    /// <param name = "graphics">
    ///   <c>DrawingContext</c> used for drawing.
    /// </param>
    protected void DrawSliceSides(DrawingContext graphics)
    {
        List<PieSlice> pieSlices = [.. PieSlices];

        // if the first slice spreads across 180 and 360 degrees boundaries it
        // will appear on both left and right edge so its periphery has to be
        // drawn twice
        PieSlice[] splitSlices = PieSlices[0].Split(270F);
        pieSlices[0] = splitSlices[0];
        if (splitSlices[1].SweepAngle > 0F)
        {
            pieSlices.Add(splitSlices[1]);
        }

        // finds the leftmost slice that is crossing 180 degrees boundary
        int decrementIndex = pieSlices.Count - 1;
        for (int i = decrementIndex; i > 0; --i)
        {
            if (pieSlices[i].StartAngle >= 180)
            {
                continue;
            }

            decrementIndex = i;
            break;
        }

        // finds the rightmost slice that is crossing 0 degrees boundary
        int incrementIndex = decrementIndex;
        for (int i = 0; i < pieSlices.Count - 1; ++i)
        {
            PieSlice slice = pieSlices[i];
            if ((slice.StartAngle + slice.SweepAngle <= 360) && (slice.EndAngle >= 180 || slice.EndAngle <= 0))
            {
                continue;
            }

            incrementIndex = i;
            break;
        }

        // draws visible start sides for slices from the backmost (at 270 degrees)
        // to the leftmost one
        for (int i = pieSlices.Count - 1; i > decrementIndex; --i)
        {
            PieSlice slice = pieSlices[i];
            DrawVisibleStartSide(graphics, slice);
        }

        // draws visible end sides for slices from the backmost (at 270 degrees)
        // to the rightmost one
        for (int i = 0; i < incrementIndex; ++i)
        {
            PieSlice slice = pieSlices[i];
            DrawVisibleEndSide(graphics, slice);
        }

        // draws from leftmost and rightmost alternatively, drawing the slice
        // with larger offset from 90 degrees first
        while (incrementIndex < decrementIndex)
        {
            PieSlice sliceLeft = pieSlices[decrementIndex];
            double angle1 = 270 - sliceLeft.StartAngle;
            PieSlice sliceRight = pieSlices[incrementIndex];
            double angle2 = (sliceRight.EndAngle + 90) % 360;
            DebugHelpers.Assert(angle2 >= 0, "angle2 >= 0");
            if (angle2 < angle1)
            {
                DrawVisibleEndSide(graphics, sliceRight);
                DrawVisiblePeriphery(graphics, sliceRight);
                ++incrementIndex;
            }
            else
            {
                DrawVisibleStartSide(graphics, sliceLeft);
                DrawVisiblePeriphery(graphics, sliceLeft);
                --decrementIndex;
            }
        }

        // for the foremost slice only periphery has to be drawn
        DrawVisiblePeriphery(graphics, pieSlices[incrementIndex]);
    }

    /// <summary>
    ///   Draws top sides of all pie slices.
    /// </summary>
    /// <param name = "graphics">
    ///   <c>DrawingContext</c> used for drawing.
    /// </param>
    protected void DrawTops(DrawingContext graphics)
    {
        foreach (PieSlice slice in PieSlices)
        {
            Color color = slice.Index == HighlightedIndex
                ? AdjustLightness(slice.Color, 0.3)
                : slice.Color;
            graphics.DrawGeometry(new SolidColorBrush(color), CreatePen(color), CreateTopGeometry(slice));
        }
    }

    // Avalonia draws the original slice surfaces through DrawingContext instead of GDI+.
    private void DrawVisibleStartSide(DrawingContext graphics, PieSlice slice)
    {
        if (slice.Depth > 0 && slice.StartAngle is > 90 and < 270)
        {
            DrawCutSide(graphics, slice, slice.StartAngle);
        }
    }

    private void DrawVisibleEndSide(DrawingContext graphics, PieSlice slice)
    {
        if (slice.Depth > 0 && slice.EndAngle is > 270 or < 90)
        {
            DrawCutSide(graphics, slice, slice.EndAngle);
        }
    }

    private void DrawVisiblePeriphery(DrawingContext graphics, PieSlice slice)
    {
        if (slice.Depth > 0)
        {
            DrawOuterSide(graphics, slice);
        }
    }

    private void DrawOuterSide(DrawingContext drawingContext, PieSlice slice)
    {
        // if a slice spreads across 180 and 360 degrees boundaries it
        // will appear on both left and right edge so its periphery has to be
        // drawn twice
        foreach ((double start, double sweep) in GetFrontSegments(slice.StartAngle, slice.SweepAngle))
        {
            StreamGeometry geometry = new();
            using (StreamGeometryContext context = geometry.Open())
            {
                Point topStart = PointOnEllipse(slice, start, bottom: false);
                Point topEnd = PointOnEllipse(slice, start + sweep, bottom: false);
                Point bottomEnd = PointOnEllipse(slice, start + sweep, bottom: true);
                Point bottomStart = PointOnEllipse(slice, start, bottom: true);
                context.BeginFigure(topStart, isFilled: true);
                AddArc(context, slice, topEnd, sweep, SweepDirection.Clockwise);
                context.LineTo(bottomEnd);
                AddArc(context, slice, bottomStart, sweep, SweepDirection.CounterClockwise);
                context.EndFigure(isClosed: true);
            }

            Color sideColor = ShadowStyle == ShadowStyle.NoShadow
                ? slice.Color
                : AdjustLightness(slice.Color, -0.3);
            IBrush brush = ShadowStyle == ShadowStyle.GradualShadow
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(AdjustLightness(slice.Color, -0.15), 0),
                        new GradientStop(slice.Color, 0.1),
                        new GradientStop(AdjustLightness(slice.Color, -0.3), 1),
                    ],
                }
                : new SolidColorBrush(sideColor);
            drawingContext.DrawGeometry(brush, CreatePen(sideColor), geometry);
        }
    }

    private void DrawCutSide(DrawingContext drawingContext, PieSlice slice, double angle)
    {
        Point top = PointOnEllipse(slice, angle, bottom: false);
        Point bottom = PointOnEllipse(slice, angle, bottom: true);
        Point centerBottom = new(slice.Center.X, slice.Center.Y + slice.Depth);
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(slice.Center, isFilled: true);
            context.LineTo(top);
            context.LineTo(bottom);
            context.LineTo(centerBottom);
            context.EndFigure(isClosed: true);
        }

        Color sideColor = ShadowStyle == ShadowStyle.NoShadow
            ? slice.Color
            : AdjustLightness(slice.Color, -0.3);
        drawingContext.DrawGeometry(new SolidColorBrush(sideColor), CreatePen(sideColor), geometry);
    }

    private StreamGeometry CreateTopGeometry(PieSlice slice)
    {
        StreamGeometry geometry = new();
        using StreamGeometryContext context = geometry.Open();
        if (slice.SweepAngle >= FullCircle - 0.001)
        {
            Point right = PointOnEllipse(slice, 0, bottom: false);
            Point left = PointOnEllipse(slice, HalfCircle, bottom: false);
            context.BeginFigure(right, isFilled: true);
            AddArc(context, slice, left, HalfCircle, SweepDirection.Clockwise);
            AddArc(context, slice, right, HalfCircle, SweepDirection.Clockwise);
            context.EndFigure(isClosed: true);
            return geometry;
        }

        Point start = PointOnEllipse(slice, slice.StartAngle, bottom: false);
        Point end = PointOnEllipse(slice, slice.EndAngle, bottom: false);
        context.BeginFigure(slice.Center, isFilled: true);
        context.LineTo(start);
        AddArc(context, slice, end, slice.SweepAngle, SweepDirection.Clockwise);
        context.LineTo(slice.Center);
        context.EndFigure(isClosed: true);
        return geometry;
    }

    private static void AddArc(
        StreamGeometryContext context,
        PieSlice slice,
        Point end,
        double sweep,
        SweepDirection direction)
    {
        context.ArcTo(
            end,
            new Size(slice.RadiusX, slice.RadiusY),
            rotationAngle: 0,
            isLargeArc: sweep > HalfCircle,
            direction);
    }

    private static Point PointOnEllipse(PieSlice slice, double angle, bool bottom)
    {
        double radians = angle * DegreesToRadians;
        return new Point(
            slice.Center.X + (Math.Cos(radians) * slice.RadiusX),
            slice.Center.Y + (Math.Sin(radians) * slice.RadiusY) + (bottom ? slice.Depth : 0));
    }

    private Pen? CreatePen(Color surfaceColor)
    {
        if (EdgeColorType == EdgeColorType.NoEdge || EdgeLineWidth <= 0)
        {
            return null;
        }

        Color edgeColor = EdgeColorType switch
        {
            EdgeColorType.SurfaceColor => surfaceColor,
            EdgeColorType.DarkerThanSurface => AdjustLightness(surfaceColor, -0.3),
            EdgeColorType.DarkerDarkerThanSurface => AdjustLightness(surfaceColor, -0.5),
            EdgeColorType.LighterThanSurface => AdjustLightness(surfaceColor, 0.3),
            EdgeColorType.LighterLighterThanSurface => AdjustLightness(surfaceColor, 0.5),
            EdgeColorType.FullContrast => GetBrightness(surfaceColor) > 0.4 ? Colors.Black : Colors.White,
            EdgeColorType.Contrast => GetBrightness(surfaceColor) > 0.4
                ? AdjustLightness(surfaceColor, -0.3)
                : AdjustLightness(surfaceColor, 0.3),
            EdgeColorType.EnhancedContrast => GetBrightness(surfaceColor) > 0.4
                ? AdjustLightness(surfaceColor, -0.5)
                : AdjustLightness(surfaceColor, 0.5),
            _ => GetSystemWindowTextColor(),
        };
        return new Pen(new SolidColorBrush(edgeColor), EdgeLineWidth);
    }

    private static IEnumerable<(double Start, double Sweep)> GetFrontSegments(double start, double sweep)
    {
        double end = start + sweep;
        int firstTurn = (int)Math.Floor((start - HalfCircle) / FullCircle);
        int lastTurn = (int)Math.Ceiling(end / FullCircle);
        for (int turn = firstTurn; turn <= lastTurn; turn++)
        {
            double frontStart = turn * FullCircle;
            double frontEnd = frontStart + HalfCircle;
            double segmentStart = Math.Max(start, frontStart);
            double segmentEnd = Math.Min(end, frontEnd);
            if (segmentEnd - segmentStart > 0.001)
            {
                yield return (segmentStart, segmentEnd - segmentStart);
            }
        }
    }

    private static bool ContainsAngle(double start, double sweep, double angle)
        => (angle >= start && angle <= start + sweep)
            || (start + sweep > FullCircle && angle + FullCircle <= start + sweep);

    private static double NormalizeAngle(double angle)
    {
        double normalized = angle % FullCircle;
        return normalized < 0 ? normalized + FullCircle : normalized;
    }

    private static Color AdjustLightness(Color color, double factor)
    {
        static byte Adjust(byte channel, double factor)
        {
            double value = factor >= 0
                ? channel + ((byte.MaxValue - channel) * factor)
                : channel * (1 + factor);
            return (byte)Math.Clamp((int)value, byte.MinValue, byte.MaxValue);
        }

        return Color.FromRgb(
            Adjust(color.R, factor),
            Adjust(color.G, factor),
            Adjust(color.B, factor));
    }

    private static double GetBrightness(Color color)
    {
        byte max = Math.Max(color.R, Math.Max(color.G, color.B));
        byte min = Math.Min(color.R, Math.Min(color.G, color.B));
        return (max + min) / (2d * byte.MaxValue);
    }

    private static Color AdaptBackColor(Color color)
    {
        DrawingColor original = DrawingColor.FromArgb(color.A, color.R, color.G, color.B);
        DrawingColor adapted = original.AdaptBackColor();
        return Color.FromArgb(adapted.A, adapted.R, adapted.G, adapted.B);
    }

    private static Color GetSystemWindowTextColor()
    {
        DrawingColor color = ThemeModule.Settings.Theme.GetNonEmptyColor(System.Drawing.KnownColor.WindowText);
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    /// <summary>
    ///   Helper function used in assertions. Checks the validity of
    ///   slice displacements.
    /// </summary>
    /// <param name = "displacements">
    ///   Array of displacements to check.
    /// </param>
    /// <returns>
    ///   <c>true</c> if all displacements have a valid value; otherwise
    ///   <c>false</c>.
    /// </returns>
    private static bool AreDisplacementsValid(IEnumerable<double> displacements)
    {
        return displacements.All(IsDisplacementValid);
    }

    /// <summary>
    ///   Helper function used in assertions. Checks the validity of
    ///   a slice displacement.
    /// </summary>
    /// <param name = "value">
    ///   Displacement value to check.
    /// </param>
    /// <returns>
    ///   <c>true</c> if displacement has a valid value; otherwise
    ///   <c>false</c>.
    /// </returns>
    private static bool IsDisplacementValid(double value)
    {
        return value is (>= 0 and <= 1);
    }

    protected sealed record PieSlice(
        int Index,
        double StartAngle,
        double SweepAngle,
        Point Center,
        double RadiusX,
        double RadiusY,
        double Depth,
        Color Color)
    {
        public double EndAngle => NormalizeAngle(StartAngle + SweepAngle);

        internal PieSlice[] Split(double splitAngle)
            =>
            [
                this with { StartAngle = splitAngle, SweepAngle = (StartAngle + SweepAngle - splitAngle + FullCircle) % FullCircle },
                this with { SweepAngle = (splitAngle - StartAngle + FullCircle) % FullCircle },
            ];

        internal bool PieSliceContainsPoint(Point point)
        {
            double x = (point.X - Center.X) / RadiusX;
            double y = (point.Y - Center.Y) / RadiusY;
            double angle = NormalizeAngle(Math.Atan2(y, x) / DegreesToRadians);
            return (x * x) + (y * y) < 1 && ContainsAngle(StartAngle, SweepAngle, angle);
        }

        internal bool PeripheryContainsPoint(Point point)
        {
            foreach ((double start, double sweep) in GetFrontSegments(StartAngle, SweepAngle))
            {
                if (CylinderSurfaceSectionContainsPoint(point, PointOnEllipse(this, start, bottom: false), PointOnEllipse(this, start + sweep, bottom: false)))
                {
                    return true;
                }
            }

            return false;
        }

        internal bool StartSideContainsPoint(Point point)
            => Depth > 0 && StartAngle is > 90 and < 270
                && ContainsQuadrilateral(point, Center, PointOnEllipse(this, StartAngle, bottom: false), PointOnEllipse(this, StartAngle, bottom: true), new Point(Center.X, Center.Y + Depth));

        internal bool EndSideContainsPoint(Point point)
            => Depth > 0 && EndAngle is > 270 or < 90
                && ContainsQuadrilateral(point, Center, PointOnEllipse(this, EndAngle, bottom: false), PointOnEllipse(this, EndAngle, bottom: true), new Point(Center.X, Center.Y + Depth));

        internal bool BottomSurfaceSectionContainsPoint(Point point)
            => Depth > 0 && PieSliceContainsPoint(new Point(point.X, point.Y - Depth));

        private bool CylinderSurfaceSectionContainsPoint(Point point, Point point1, Point point2)
            => Depth > 0 && ContainsQuadrilateral(point, point1, new Point(point1.X, point1.Y + Depth), new Point(point2.X, point2.Y + Depth), point2);

        // Framework constraint: preserve the original quadrilateral intersection math at the native Point boundary.
        private static bool ContainsQuadrilateral(Point point, params Point[] corners)
            => Quadrilateral.Contains(new System.Drawing.PointF((float)point.X, (float)point.Y),
                [.. corners.Select(corner => new System.Drawing.PointF((float)corner.X, (float)corner.Y))]);
    }
}
