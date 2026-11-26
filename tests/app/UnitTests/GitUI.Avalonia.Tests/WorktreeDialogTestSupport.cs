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

    public static ManageAccessor GetTestAccessor(this FormManageWorktree form) => new(form);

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

    internal readonly struct ManageAccessor(FormManageWorktree form)
    {
        public Button Create => form.FindControl<Button>("buttonCreateNewWorktree")!;
        public Button Delete => form.FindControl<Button>("buttonDeleteSelectedWorktree")!;
        public Button Open => form.FindControl<Button>("buttonOpenSelectedWorktree")!;
        public Button Prune => form.FindControl<Button>("buttonPruneWorktrees")!;
        public ListBox Worktrees => form.FindControl<ListBox>("Worktrees")!;

        public void SetWorktrees(IReadOnlyList<GitWorktree> worktrees, string? selectedPath = null)
            => ApplyWorktrees(form, worktrees, selectedPath);

        public static bool PathsEqualForTesting(string first, string second) => PathsEqual(null!, first, second);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyBranches")]
    private static extern void ApplyBranches(FormCreateWorktree form, IReadOnlyList<IGitRef> branches);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateWorktreePathAndValidateWorktreeOptions")]
    private static extern void UpdateWorktreePathAndValidateWorktreeOptions(FormCreateWorktree form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateWorktreeCommand")]
    private static extern GitArgumentBuilder CreateWorktreeCommand(
        FormCreateWorktree form, IGitModule module, string relativePath, string newBranchOption);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyWorktrees")]
    private static extern void ApplyWorktrees(FormManageWorktree form, IReadOnlyList<GitWorktree> worktrees, string? selectedPath);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "PathsEqual")]
    private static extern bool PathsEqual(FormManageWorktree? form, string first, string second);
}
