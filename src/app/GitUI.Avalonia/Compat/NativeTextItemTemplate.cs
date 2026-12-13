using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace GitUI.Compat;

/// <summary>
///  Presents text for native item controls, including an empty selection.
/// </summary>
internal static class NativeTextItemTemplate
{
    internal static FuncDataTemplate<T> Create<T>(Func<T, string?> displayText, bool supportsRecycling = false)
        where T : class
        => new((item, _) => new TextBlock { Text = item is null ? null : displayText(item) }, supportsRecycling);
}
