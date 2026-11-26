using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;

namespace GitExtensionsTests;

// parity-scaffolding: Preserves branch-reset fixture access to the original native controls and load.
internal static class ResetAnotherBranchTestSupport
{
    public static Accessor GetTestAccessor(this FormResetAnotherBranch form) => new(form);

    internal readonly struct Accessor(FormResetAnotherBranch form)
    {
        public ComboBox Branches => form.FindControl<ComboBox>("Branches")!;
        public Button Ok => form.FindControl<Button>("Ok")!;
        public Button Cancel => form.FindControl<Button>("Cancel")!;
        public CheckBox ForceReset => form.FindControl<CheckBox>("ForceReset")!;
        public CheckBox CheckoutBranch => form.FindControl<CheckBox>("cbxCheckoutBranch")!;
        public GitRevision? SummaryRevision => form.FindControl<CommitSummaryUserControl>("commitSummaryUserControl")!.Revision;

        public void Load() => LoadCore(form, form, EventArgs.Empty);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FormResetAnotherBranch_Load")]
    private static extern void LoadCore(FormResetAnotherBranch form, object sender, EventArgs e);
}
