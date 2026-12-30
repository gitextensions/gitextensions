using Avalonia.Controls;
using Avalonia.Input;

namespace GitUI.CommandsDialogs;

/// <summary>
/// Subclass of <see cref="TabControl"/> whose tab items have no gaps with the border.
/// </summary>
public sealed class FullBleedTabControl : Compat.WinFormsEvents.TabControl
{
    internal void SelectAdjacentTab(bool forward)
    {
        TabItem[] tabs = [.. Items.OfType<TabItem>().Where(tab => tab.IsVisible)];
        if (tabs.Length == 0)
        {
            return;
        }

        int selectedIndex = Array.IndexOf(tabs, SelectedItem);
        if (selectedIndex < 0)
        {
            selectedIndex = forward ? -1 : 0;
        }

        IFocusManager? focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
        IInputElement? previousFocus = IsKeyboardFocusWithin ? focusManager?.GetFocusedElement() : null;
        int offset = forward ? 1 : -1;
        TabItem next = tabs[(selectedIndex + offset + tabs.Length) % tabs.Length];
        SelectedItem = next;

        // WinForms retains focus on the tab pane when selection replaces the focused page.
        if (previousFocus is not null
            && (!IsKeyboardFocusWithin || ReferenceEquals(focusManager?.GetFocusedElement(), previousFocus)))
        {
            next.Focus(NavigationMethod.Directional);
        }
    }
}
