using Avalonia.Interactivity;

namespace GitUI.Compat.WinFormsEvents;

/// <summary>
///  Keeps the original checked-change event on Avalonia's native radio button.
/// </summary>
public sealed class RadioButton : Avalonia.Controls.RadioButton
{
    public event EventHandler<RoutedEventArgs>? CheckedChanged
    {
        add => IsCheckedChanged += value;
        remove => IsCheckedChanged -= value;
    }

    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.RadioButton);
}
