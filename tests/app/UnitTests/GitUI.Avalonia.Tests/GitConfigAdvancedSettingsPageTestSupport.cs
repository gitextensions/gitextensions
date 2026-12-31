using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class GitConfigAdvancedSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this GitConfigAdvancedSettingsPage page) => new(page);

    internal readonly struct Accessor(GitConfigAdvancedSettingsPage page)
    {
        public IReadOnlyList<ComboBox> Settings
            => [.. page.FindControl<Grid>("tlpnlMain")!.Children.OfType<ComboBox>()];
    }
}
