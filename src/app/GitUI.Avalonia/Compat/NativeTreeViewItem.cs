using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GitUI.Compat;

/// <summary>
///  Preserves native tree node labels and the repository tree's cancellable expansion notification.
/// </summary>
internal sealed class NativeTreeViewItem : TreeViewItem
{
    internal static readonly RoutedEvent<ExpansionChangingEventArgs> ExpansionChangingEvent =
        RoutedEvent.Register<NativeTreeViewItem, ExpansionChangingEventArgs>("ExpansionChanging", RoutingStrategies.Bubble);

    static NativeTreeViewItem()
    {
        IsExpandedProperty.OverrideMetadata<NativeTreeViewItem>(new StyledPropertyMetadata<bool>(coerce: static (owner, value) =>
        {
            NativeTreeViewItem item = (NativeTreeViewItem)owner;
            if (item.ItemCount == 0 || item.IsExpanded == value)
            {
                return value;
            }

            ExpansionChangingEventArgs args = new();
            item.RaiseEvent(args);
            return args.Cancel ? item.IsExpanded : value;
        }));
    }

    protected override Type StyleKeyOverride => typeof(TreeViewItem);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HeaderProperty)
        {
            // An icon and text header does not provide the native tree item's accessible name.
            if (Header is StackPanel { Children: [_, TextBlock label, ..] })
            {
                AutomationProperties.SetLabeledBy(this, label);
            }
            else
            {
                ClearValue(AutomationProperties.LabeledByProperty);
            }
        }
    }

    internal sealed class ExpansionChangingEventArgs() : RoutedEventArgs(ExpansionChangingEvent)
    {
        public bool Cancel { get; set; }
    }
}
