using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Keeps the specified width of a ToolStripTextBox in device pixels, independently of its menu.
/// </summary>
internal sealed class NativeToolStripTextBox : TextBox
{
    public NativeToolStripTextBox()
    {
        // ToolStripTextBox.GetPreferredSize retains the hosted control's specified width.
        WinFormsTextMeasurer.ObserveRenderScaling(this, () =>
            MaxWidth = double.IsNaN(Width) ? double.PositiveInfinity : Width / WinFormsTextMeasurer.GetRenderScaling(this));
    }

    protected override Type StyleKeyOverride => typeof(TextBox);
}
