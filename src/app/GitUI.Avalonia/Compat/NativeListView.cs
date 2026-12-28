using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitUI.Compat;
using GitUI.Compat.WinFormsControls;

namespace GitUI.UserControls;

/// <summary>
/// Native Avalonia counterpart for repository-host list views.
/// </summary>
/// <remarks>
/// Avalonia owns virtualization, scrolling, focus, and selection painting; repository-host forms
/// supply their source columns through native item templates and matching header controls.
/// </remarks>
public class NativeListView : ListBox
{
    private Grid? _header;
    private ScrollViewer? _viewer;

    /// <summary>Initializes the native details selection outline.</summary>
    public NativeListView()
    {
        // Explorer paints a one-device-pixel outline without changing the row when focus moves.
        Classes.Add("gitextensions-explorer-list");
        Initialized += (_, _) =>
        {
            if (Classes.Contains("gitextensions-native-list-items"))
            {
                PixelStrokeAlignment.AlignFrame(this);
            }
        };

        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
            Resources["GitExtensionsNativeListOutlineThickness"] = new Thickness(1 / WinFormsTextMeasurer.GetRenderScaling(this)));
    }

    public IList<ColumnHeader> Columns { get; } = [];

    /// <summary>
    /// Raised when a retained group-header task link is activated.
    /// </summary>
    public event EventHandler<RoutedEventArgs>? GroupTaskLinkClick;

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (Parent is not Grid parent || Grid.GetRow(this) == 0)
        {
            return;
        }

        // WinForms scrolls and clips the header as part of the ListView. The Avalonia
        // details views put their column grid directly above the list instead.
        _header = parent.Children.OfType<Grid>().FirstOrDefault(grid =>
            Grid.GetRow(grid) == Grid.GetRow(this) - 1 && Grid.GetColumn(grid) == Grid.GetColumn(this)
            && grid.Children.Any(cell => cell.Classes.Contains("gitextensions-list-header-cell")));
        if (_header is null || this.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } viewer)
        {
            return;
        }

        _viewer = viewer;

        // Fill columns need a finite row constraint. Fixed columns may overflow it.
        if (_header.ColumnDefinitions.All(column => column.Width.IsAbsolute))
        {
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        }

        _header.RenderTransform = new TranslateTransform();
        _header.Clip = new RectangleGeometry();
        _header.SizeChanged += HeaderSizeChanged;
        viewer.ScrollChanged += ViewerScrollChanged;
        UpdateHeader();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        if (_viewer is not null && _header is not null)
        {
            _viewer.ScrollChanged -= ViewerScrollChanged;
            _header.SizeChanged -= HeaderSizeChanged;
            _viewer = null;
            _header = null;
        }

        base.OnUnloaded(e);
    }

    private void HeaderSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateHeader();

    private void ViewerScrollChanged(object? sender, ScrollChangedEventArgs e) => UpdateHeader();

    private void UpdateHeader()
    {
        if (_viewer is not null && _header is { RenderTransform: TranslateTransform translation, Clip: RectangleGeometry clip })
        {
            double offset = _viewer.Offset.X;
            translation.X = -offset;
            clip.Rect = new Rect(offset, 0, _viewer.Viewport.Width, _header.Bounds.Height);
        }
    }

    internal Grid CreateGroupHeader(object? group, string title)
    {
        // The native grouped ListView reserves a 21px header at 96 DPI,
        // with a 3px gap between groups (LVM_GETGROUPRECT, not bitmap offsets).
        Grid header = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            [!Grid.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsTransparentBrush"),
            Height = 21,
            Margin = new Thickness(0, Items.IndexOf(group) == 0 ? 0 : 3, 0, 0),
        };
        TextBlock caption = new()
        {
            Text = title,
            Margin = new Thickness(10, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        caption[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsNativeListGroupHeadingBrush");
        header.Children.Add(caption);
        Border rule = new()
        {
            Height = 1,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        rule[!Border.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsNativeListGroupDividerBrush");
        Grid.SetColumn(rule, 1);
        header.Children.Add(rule);
        return header;
    }

    public void AddColumns(params ColumnHeader[] columns)
    {
        for (int index = 0; index < columns.Length; index++)
        {
            columns[index].DisplayIndex = index;
            Columns.Add(columns[index]);
        }
    }

    public void RaiseGroupTaskLinkClick(object? sender, RoutedEventArgs e)
        => GroupTaskLinkClick?.Invoke(sender ?? this, e);
}
