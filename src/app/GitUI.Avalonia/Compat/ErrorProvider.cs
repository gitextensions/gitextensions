using Avalonia.Controls;

namespace GitUI.Compat.Components;

/// <summary>Preserves the component-shaped validation boundary over Avalonia controls.</summary>
internal sealed class ErrorProvider
{
    public void SetError(Control control, string error)
    {
        DataValidationErrors.SetErrors(control, string.IsNullOrEmpty(error) ? null : [error]);
        Avalonia.Controls.ToolTip.SetTip(control, string.IsNullOrEmpty(error) ? null : error);
    }
}
