using Avalonia.Controls;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

// Framework constraint: Avalonia12.1 filters selected application bundles out as directories.
internal static class MacApplicationPicker
{
    // parity-scaffolding: substitute the external AppKit selection, not the caller's inputs.
    private static Func<TopLevel, string?> _showPanel = ShowPanel;

    internal static string? Pick(TopLevel owner) => _showPanel(owner);

    private static string? ShowPanel(TopLevel owner)
    {
        owner.Dispatcher.VerifyAccess();
        nint parent = owner.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } handle ? handle.Handle : 0;
        return MacApplicationPanel.ShowPanel(parent);
    }

    // parity-scaffolding: external chooser responses are injectable without manufacturing a selected app in the UI.
    internal static class TestAccessor
    {
        public static Func<TopLevel, string?> ShowPanel
        {
            get => _showPanel;
            set => _showPanel = value;
        }
    }
}
