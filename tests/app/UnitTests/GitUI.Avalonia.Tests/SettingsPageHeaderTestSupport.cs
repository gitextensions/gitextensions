using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class SettingsPageHeaderTestSupport
{
    public static Accessor GetTestAccessor(this SettingsPageHeader header) => new(header);

    internal readonly struct Accessor(SettingsPageHeader header)
    {
        public RadioButton Global => header.FindControl<RadioButton>("GlobalRB")!;

        public RadioButton Effective => header.FindControl<RadioButton>("EffectiveRB")!;

        public Control? Page => header.FindControl<ContentControl>("settingsPagePanel")!.Content as Control;
    }
}
