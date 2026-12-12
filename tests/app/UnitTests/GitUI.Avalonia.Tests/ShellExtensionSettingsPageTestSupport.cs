using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class ShellExtensionSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this ShellExtensionSettingsPage page) => new(page);

    internal readonly struct Accessor(ShellExtensionSettingsPage page)
    {
        public CheckBox AlwaysShowAllCommands => page.FindControl<CheckBox>("cbAlwaysShowAllCommands")!;

        public TextBlock Preview => page.FindControl<TextBlock>("labelPreview")!;

        public Control ExplorerIntegration => page.FindControl<Control>("gbExplorerIntegration")!;

        public IReadOnlyList<CheckBox> MenuEntries
            => [.. page.FindControl<ListBox>("_NO_TRANSLATE_chlMenuEntries")!.Items.OfType<CheckBox>()];
    }
}
