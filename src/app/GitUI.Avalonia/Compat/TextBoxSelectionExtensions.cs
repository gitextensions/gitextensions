using Avalonia.Controls;

namespace GitUI.Compat;

/// <summary>
///  Maps WinForms text selection operations to Avalonia's directional selection.
/// </summary>
internal static class TextBoxSelectionExtensions
{
    /// <summary>
    ///  Setting WinForms SelectionLength to zero keeps the lower offset even after a backward selection.
    /// </summary>
    internal static void CollapseSelectionToStart(this TextBox textBox)
    {
        int start = Math.Min(textBox.SelectionStart, textBox.SelectionEnd);
        textBox.SetCurrentValue(TextBox.SelectionStartProperty, start);
        textBox.ClearSelection();
    }
}
