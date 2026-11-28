using Avalonia.Controls;
using GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
/// Wraps an Avalonia window for the portable <c>IGitUICommands.ShowModelessForm</c> factory.
/// </summary>
public sealed class ModelessForm(Window window) : Form
{
    internal Window Window { get; } = window ?? throw new ArgumentNullException(nameof(window));
}
