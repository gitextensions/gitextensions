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

    // WinForms Checked is true for both Checked and Indeterminate.
    public bool Checked
    {
        get => IsChecked != false;
        set => IsChecked = value;
    }

    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.CheckBox);
}
