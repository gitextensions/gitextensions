using Avalonia.Controls;
using GitUI.CommandsDialogs.SettingsDialog.Pages;

namespace GitExtensionsTests;

// parity-scaffolding: Exposes the named native controls used by the settings tests.
internal static class GitConfigSettingsPageTestSupport
{
    public static Accessor GetTestAccessor(this GitConfigSettingsPage page) => new(page);

    internal readonly struct Accessor(GitConfigSettingsPage page)
    {
        public TextBox UserName => page.FindControl<TextBox>("GlobalUserName")!;

        public TextBox UserEmail => page.FindControl<TextBox>("GlobalUserEmail")!;

        public ComboBox Editor => page.FindControl<ComboBox>("GlobalEditor")!;

        public ComboBox CredentialHelper => page.FindControl<ComboBox>("cbxCredentialHelper")!;

        public ComboBox MergeTool => page.FindControl<ComboBox>("_NO_TRANSLATE_cboMergeTool")!;

        public ComboBox DiffTool => page.FindControl<ComboBox>("_NO_TRANSLATE_cboDiffTool")!;

        public IReadOnlyList<RadioButton> AutoCrlfOptions =>
        [
            page.FindControl<RadioButton>("globalAutoCrlfTrue")!,
            page.FindControl<RadioButton>("globalAutoCrlfInput")!,
            page.FindControl<RadioButton>("globalAutoCrlfFalse")!,
            page.FindControl<RadioButton>("globalAutoCrlfNotSet")!,
        ];
    }
}
