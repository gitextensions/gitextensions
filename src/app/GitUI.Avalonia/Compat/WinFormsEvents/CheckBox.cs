using Avalonia.Interactivity;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
/// Keeps the original checked-change event name on the native checkbox.
/// </summary>
public sealed class CheckBox : Avalonia.Controls.CheckBox
{
    public event EventHandler<RoutedEventArgs>? CheckedChanged
    {
        add => IsCheckedChanged += value;
        remove => IsCheckedChanged -= value;
    }

    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.CheckBox);
}
