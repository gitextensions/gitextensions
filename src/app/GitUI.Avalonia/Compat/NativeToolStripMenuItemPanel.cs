using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Allocates both menu captions and shortcuts to the source renderer's shared text rectangle.
/// </summary>
public sealed class NativeToolStripMenuItemPanel : Panel
{
    public NativeToolStripMenuItemPanel()
    {
    }

    protected override bool BypassFlowDirectionPolicies => true;

    protected override Size MeasureOverride(Size availableSize)
    {
        MenuItem? item = this.GetVisualAncestors().OfType<MenuItem>().FirstOrDefault();
        NativeToolStripDropDownLayout.Group? group = GetGroup(item);
        foreach (Control child in Children)
        {
            child.Measure(Size.Infinity);
        }

        return group?.ItemSize ?? default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        MenuItem? item = this.GetVisualAncestors().OfType<MenuItem>().FirstOrDefault();
        NativeToolStripDropDownLayout.Group? group = GetGroup(item);
        foreach (Control child in Children)
        {
            Rect bounds = new(finalSize);
            if (group is not null && item != group.FilterHost)
            {
                bounds = child.Name switch
                {
                    "PART_IconPresenter" => group.ImageRectangle,
                    "PART_ChevronPath" => group.ArrowRectangle,
                    _ => group.TextRectangle,
                };
                double scale = group.ContextMenuScale ?? 1;
                bounds = new Rect(bounds.X / scale, bounds.Y / scale, bounds.Width / scale, bounds.Height / scale);
                if (child is ContentPresenter header)
                {
                    header.SetCurrentValue(ContentPresenter.PaddingProperty, ToLayout(group.GetTextPadding(item!), scale));
                    header.SetCurrentValue(ContentPresenter.HorizontalContentAlignmentProperty,
                        group.RightToLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left);
                }

                if (child is TextBlock shortcut && item is not null)
                {
                    shortcut.SetCurrentValue(TextBlock.PaddingProperty, ToLayout(group.GetShortcutPadding(item), scale));
                    shortcut.SetCurrentValue(TextBlock.TextProperty, NativeToolStripDropDownLayout.Group.GetShortcut(item));
                    shortcut.SetCurrentValue(TextBlock.TextAlignmentProperty,
                        group.RightToLeft ? Avalonia.Media.TextAlignment.Left : Avalonia.Media.TextAlignment.Right);
                }

                if (child is NativeToolStripMenuArrow arrow && item is not null)
                {
                    arrow.SetCurrentValue(IsVisibleProperty, item.Items.Count > 0);
                }
            }

            child.Arrange(bounds);
        }

        return finalSize;
    }

    private static NativeToolStripDropDownLayout.Group? GetGroup(MenuItem? item)
        => item is null ? null : NativeToolStripDropDownLayout.GetGroup(item) ?? item.GetValue(NativeFilterToolStripDropDownPanel.GroupProperty);

    private static Thickness ToLayout(Thickness source, double scale)
        => new(source.Left / scale, source.Top / scale, source.Right / scale, source.Bottom / scale);
}
