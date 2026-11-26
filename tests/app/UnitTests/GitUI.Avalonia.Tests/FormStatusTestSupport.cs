using Avalonia.Controls;
using GitUI.HelperDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Preserves status tests' access to the source-named controls without changing their visibility.
internal static class FormStatusTestSupport
{
    public static Button GetOkButton(this FormStatus form) => form.FindControl<Button>("Ok")!;

    public static Button GetAbortButton(this FormStatus form) => form.FindControl<Button>("Abort")!;

    public static CheckBox GetKeepDialogOpen(this FormStatus form) => form.FindControl<CheckBox>("KeepDialogOpen")!;

    public static Panel GetOutputPanel(this FormStatus form) => form.FindControl<Panel>("pnlOutput")!;
}
