using Avalonia.Controls;

namespace GitUI.CommandsDialogs;

/// <summary>
/// Subclass of <see cref="TabControl"/> whose tab items have no gaps with the border.
/// </summary>
public sealed class FullBleedTabControl : Compat.WinFormsEvents.TabControl
{
    // Avalonia provides the full-width page area in the tab template instead of WndProc.
}
