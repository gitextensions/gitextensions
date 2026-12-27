using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.CommandsDialogs.WorktreeDialog;

namespace GitExtensionsTests;

// parity-scaffolding: Gives the focused Worktree fixtures and capture presets access to the original controls.
internal static class WorktreeDialogTestSupport
{
    public static CreateAccessor GetTestAccessor(this FormCreateWorktree form) => new(form);

    internal readonly struct CreateAccessor(FormCreateWorktree form)
    {
        public Button Create => form.FindControl<Button>("btnCreateWorktree")!;
        public ComboBox Branches => form.FindControl<ComboBox>("cbxBranches")!;
        public RadioButton CheckoutExisting => form.FindControl<RadioButton>("rbCheckoutExistingBranch")!;
        public RadioButton CreateNew => form.FindControl<RadioButton>("rbCreateNewBranch")!;
        public TextBox NewBranchName => form.FindControl<TextBox>("txtNewBranchName")!;
        public TextBox WorktreeDirectory => form.FindControl<TextBox>("txtWorktreeDirectory")!;

        public void SetBranches(IReadOnlyList<IGitRef> branches)
        {
            form.ExistingBranches = branches;
            ApplyBranches(form, branches);
        }

        public void SelectNewBranch(string name)
        {
            CheckoutExisting.IsChecked = false;
            CreateNew.IsChecked = true;
            NewBranchName.Text = name;
            UpdateWorktreePathAndValidateWorktreeOptions(form);
        }

        public ArgumentString CreateCommand(IGitModule module, string relativePath, string newBranchOption)
            => CreateWorktreeCommand(form, module, relativePath, newBranchOption);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyBranches")]
    private static extern void ApplyBranches(FormCreateWorktree form, IReadOnlyList<IGitRef> branches);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateWorktreePathAndValidateWorktreeOptions")]
    private static extern void UpdateWorktreePathAndValidateWorktreeOptions(FormCreateWorktree form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateWorktreeCommand")]
    private static extern GitArgumentBuilder CreateWorktreeCommand(
        FormCreateWorktree form, IGitModule module, string relativePath, string newBranchOption);
}
