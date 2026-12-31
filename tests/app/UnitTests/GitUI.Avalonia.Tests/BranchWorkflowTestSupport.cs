using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility;
using GitUI;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Lets existing branch and cleanup fixtures drive named controls and original handlers.
internal static class BranchWorkflowTestSupport
{
    public static CherryPickAccessor GetTestAccessor(this FormCherryPick form) => new(form);

    public static CleanupAccessor GetTestAccessor(this FormCleanupRepository form) => new(form);

    public static DeleteRemoteAccessor GetTestAccessor(this FormDeleteRemoteBranch form) => new(form);

    internal readonly struct CherryPickAccessor(FormCherryPick form)
    {
        public Button Abort => form.FindControl<Button>("btnAbort")!;
        public CheckBox AddReference => form.FindControl<CheckBox>("cbxAddReference")!;
        public CheckBox AutoCommit => form.FindControl<CheckBox>("cbxAutoCommit")!;
        public Button Pick => form.FindControl<Button>("btnPick")!;
        public ListBox Parents => form.FindControl<ListBox>("lvParentsList")!;
        public bool ParentsVisible => form.FindControl<Control>("parentsPanel")!.IsVisible;

        public ArgumentString? BuildCherryPickCommand() => BranchWorkflowTestSupport.BuildCherryPickCommand(form);

        public void Load()
        {
            LoadCherryPickSettings(form);
            RevisionChanged();
        }

        public void RevisionChanged() => CherryPickRevisionChanged(form);

        public void Save() => SaveCherryPickSettings(form);
    }

    internal readonly struct CleanupAccessor(FormCleanupRepository form)
    {
        public RadioButton RemoveAll => form.FindControl<RadioButton>("RemoveAll")!;
        public RadioButton RemoveNonIgnored => form.FindControl<RadioButton>("RemoveNonIgnored")!;
        public RadioButton RemoveIgnored => form.FindControl<RadioButton>("RemoveIgnored")!;
        public CheckBox RemoveDirectories => form.FindControl<CheckBox>("RemoveDirectories")!;
        public CheckBox CleanSubmodules => form.FindControl<CheckBox>("CleanSubmodules")!;
        public CheckBox IncludePathFilter => form.FindControl<CheckBox>("checkBoxIncludePathFilter")!;
        public CheckBox ExcludePathFilter => form.FindControl<CheckBox>("checkBoxExcludePathFilter")!;
        public TextBox IncludePaths => form.FindControl<TextBox>("textBoxIncludePaths")!;
        public TextBox ExcludePaths => form.FindControl<TextBox>("textBoxExcludePaths")!;
        public TextBox PreviewOutput => form.FindControl<TextBox>("PreviewOutput")!;
        public Button PreviewButton => form.FindControl<Button>("Preview")!;
        public Button CleanupButton => form.FindControl<Button>("Cleanup")!;

        public CleanMode GetCleanMode() => BranchWorkflowTestSupport.GetCleanMode(form);

        public string? GetInclusivePathArgumentFromGui() => BranchWorkflowTestSupport.GetInclusivePathArgumentFromGui(form);

        public string? GetExclusivePathArgumentFromGui() => BranchWorkflowTestSupport.GetExclusivePathArgumentFromGui(form);
    }

    internal readonly struct DeleteRemoteAccessor(FormDeleteRemoteBranch form)
    {
        public Button Delete => form.FindControl<Button>("Delete")!;
        public CheckBox DeleteRemote => form.FindControl<CheckBox>("DeleteRemote")!;
        public CheckBox DeleteLocalTrackingBranch => form.FindControl<CheckBox>("DeleteLocalTrackingBranch")!;
        public BranchComboBox Branches => form.FindControl<BranchComboBox>("Branches")!;
        public string TrackingCandidateText => form.FindControl<TextBlock>("_NO_TRANSLATE_labelLocalTrackingBranches")!.Text ?? string.Empty;

        public void Load()
        {
            LoadDeleteRemote(form, EventArgs.Empty);
            ShowDeleteRemote(form, EventArgs.Empty);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "BuildCherryPickCommand")]
    private static extern ArgumentString? BuildCherryPickCommand(FormCherryPick form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadSettings")]
    private static extern void LoadCherryPickSettings(FormCherryPick form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SaveSettings")]
    private static extern void SaveCherryPickSettings(FormCherryPick form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnRevisionChanged")]
    private static extern void CherryPickRevisionChanged(FormCherryPick form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetCleanMode")]
    private static extern CleanMode GetCleanMode(FormCleanupRepository form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetInclusivePathArgumentFromGui")]
    private static extern string? GetInclusivePathArgumentFromGui(FormCleanupRepository form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetExclusivePathArgumentFromGui")]
    private static extern string? GetExclusivePathArgumentFromGui(FormCleanupRepository form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnRuntimeLoad")]
    private static extern void LoadDeleteRemote(FormDeleteRemoteBranch form, EventArgs e);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnShown")]
    private static extern void ShowDeleteRemote(FormDeleteRemoteBranch form, EventArgs e);
}
