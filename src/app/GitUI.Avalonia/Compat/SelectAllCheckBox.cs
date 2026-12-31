using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Selects the full set when its checkbox state is mixed.
/// </summary>
internal sealed class SelectAllCheckBox : CheckBox
{
    /// <summary>
    ///  Initializes a new instance of the <see cref="SelectAllCheckBox"/> class.
    /// </summary>
    public SelectAllCheckBox()
    {
    }

    protected override Type StyleKeyOverride => typeof(CheckBox);

    protected override void Toggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
}
