using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI;

namespace GitExtensionsTests;

// parity-scaffolding: Preserves the search fixture's access to the actual editor and actions.
internal static class FindAndReplaceTestSupport
{
    // parity-scaffolding: Deliver the native close request. Window.Close is always programmatic.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleClosing")]
    public static extern bool HandleClosing(Window window, WindowCloseReason reason);

    public static TextBox GetReplacementTextBox(this FindAndReplaceForm form)
        => form.FindControl<TextBox>("txtReplaceWith")!;

    public static bool HasScanRegionRenderer(this FindAndReplaceForm form)
        => form.GetTestAccessor().Search.HasScanRegionRenderer;

    public static Task ReplaceSelectionAsync(this FindAndReplaceForm form) => ReplaceAsync(form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_fileLoader")]
    public static extern ref readonly GetNextFileFnc? GetFileLoader(FindAndReplaceForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReplaceAsync")]
    private static extern Task ReplaceAsync(FindAndReplaceForm form);
}
