using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using GitExtensions.Plugins.GitImpact;
using GitExtensions.Plugins.GitStatistics;
using GitExtensions.Plugins.GitStatistics.PieChart;

namespace GitExtensionsTests;

// parity-scaffolding: Reads the native impact dialog controls.
internal static class FormImpactTestSupport
{
    public static Accessor GetTestAccessor(this FormImpact form) => new(form);

    internal readonly struct Accessor(FormImpact form)
    {
        public ImpactControl Impact => form.FindControl<ImpactControl>("Impact")!;

        public bool IsAuthorVisible => form.FindControl<Control>("lblAuthor")!.IsVisible
            && form.FindControl<Control>("pnlAuthorColor")!.IsVisible;

        public CheckBox IncludingSubmodules => form.FindControl<CheckBox>("cbIncludingSubmodules")!;
    }
}

// parity-scaffolding: Drives the impact update path and reads the generated native geometry.
internal static class ImpactControlTestSupport
{
    public static Accessor GetTestAccessor(this ImpactControl control) => new(control);

    internal readonly struct Accessor(ImpactControl control)
    {
        public int PathCount => Paths(control).Count;

        public int GraphWidth => GetGraphWidth(control);

        public void AddCommits(IList<ImpactLoader.Commit> commits) => AddCommitsCore(control, commits);

        public Point GetAuthorHitPoint(string author) => Paths(control)[author].Bounds.Center;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_paths")]
    private static extern ref readonly Dictionary<string, StreamGeometry> Paths(ImpactControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetGraphWidth")]
    private static extern int GetGraphWidth(ImpactControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnImpactUpdate")]
    private static extern void AddCommitsCore(ImpactControl control, IList<ImpactLoader.Commit> commits);
}

// parity-scaffolding: Reads the statistics view after its normal asynchronous loading path.
internal static class FormGitStatisticsTestSupport
{
    public static Accessor GetTestAccessor(this FormGitStatistics form) => new(form);

    internal readonly struct Accessor(FormGitStatistics form)
    {
        public bool TabsVisible => form.FindControl<TabControl>("Tabs")!.IsVisible;

        public string CommitStatisticsText => form.FindControl<TextBlock>("CommitStatistics")!.Text ?? string.Empty;

        public string LinesOfCodeText => form.FindControl<TextBlock>("TotalLinesOfCode")!.Text ?? string.Empty;

        public string LinesPerLanguageText => form.FindControl<TextBlock>("LinesOfCodePerLanguageText")!.Text ?? string.Empty;

        public PieChartControl CommitCountPie => form.FindControl<PieChartControl>("CommitCountPie")!;

        public PieChartControl LinesOfCodeExtensionPie => form.FindControl<PieChartControl>("LinesOfCodeExtensionPie")!;

        public Task LoadStatisticsAsync(CancellationToken cancellationToken = default)
            => LoadStatisticsCoreAsync(form, cancellationToken);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadStatisticsAsync")]
    private static extern Task LoadStatisticsCoreAsync(FormGitStatistics form, CancellationToken cancellationToken);
}

// parity-scaffolding: Exposes the rendered chart that supplies hit tests and selections.
internal static class PieChartControlTestSupport
{
    public static Accessor GetTestAccessor(this PieChartControl control) => new(control);

    internal readonly struct Accessor(PieChartControl control)
    {
        public int HighlightedIndex => GetHighlightedIndex(control);

        public TimeSpan ToolTipAutoPopDelay => GetToolTipAutoPopTimer(control).Interval;

        public int SliceCount => Chart(control)?.SliceCount ?? 0;

        public Point GetSliceHitPoint(int index) => RenderedChart.GetSliceHitPoint(index);

        public Color GetSliceColor(int index) => RenderedChart.GetSliceColor(index);

        public Color GetEdgeColor(int index) => RenderedChart.GetEdgeColor(index);

        private PieChart3D RenderedChart => Chart(control)
            ?? throw new InvalidOperationException("The chart has no drawable slices.");

        public int FindSlice(Point point) => FindSliceCore(control, point);

        public void Hover(Point point) => UpdateHover(control, FindSlice(point));

        public void Select(Point point)
        {
            int index = FindSlice(point);
            if (index != -1)
            {
                SelectSlice(control, index);
            }
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_toolTipAutoPopTimer")]
    private static extern ref readonly DispatcherTimer GetToolTipAutoPopTimer(PieChartControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_highlightedIndex")]
    private static extern ref readonly int GetHighlightedIndex(PieChartControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pieChart")]
    private static extern ref readonly PieChart3D? Chart(PieChartControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FindSlice")]
    private static extern int FindSliceCore(PieChartControl control, Point point);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateHover")]
    private static extern void UpdateHover(PieChartControl control, int index);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SelectSlice")]
    private static extern void SelectSlice(PieChartControl control, int index);
}
