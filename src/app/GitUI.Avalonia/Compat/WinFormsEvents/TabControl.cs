using Avalonia.Controls;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
///  Forwards the selected tab change without forwarding routed selections from controls on a page.
/// </summary>
public class TabControl : Avalonia.Controls.TabControl
{
    public TabControl()
    {
        SelectionChanged += (_, e) =>
        {
            // WinForms reports selection only on the control that changed.
            if (ReferenceEquals(e.Source, this))
            {
                Selected?.Invoke(this, e);
                SelectedIndexChanged?.Invoke(this, e);
            }
        };
    }

    public event EventHandler<SelectionChangedEventArgs>? Selected;
    public event EventHandler<SelectionChangedEventArgs>? SelectedIndexChanged;

    // A templated-control subclass otherwise looks up a theme keyed by its own type and
    // renders neither the header strip nor selected content.
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TabControl);
}
