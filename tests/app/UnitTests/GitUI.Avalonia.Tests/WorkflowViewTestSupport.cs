using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Editor;
using GitUI.UserControls;

namespace GitExtensionsTests;

// parity-scaffolding: Reads the named native controls and forwards fixture-only actions to the existing implementations.
internal static class WorkflowViewTestSupport
{
    public static DiffAccessor GetDiffTestAccessor(this FormDiff form) => new(form);

    public static EditorAccessor GetEditorTestAccessor(this FormEditor form) => new(form);

    public static CloneAccessor GetCloneTestAccessor(this FormClone form) => new(form);

    public static CompareAccessor GetTestAccessor(this FormCompareToBranch form) => new(form);

    internal readonly struct DiffAccessor(FormDiff form)
    {
        public ObjectId? FirstId => form.GetTestAccessor().FirstId;
        public ObjectId? SecondId => form.GetTestAccessor().SecondId;
        public Label FirstCommit => form.FindControl<Label>("lblFirstCommit")!;
        public Label SecondCommit => form.FindControl<Label>("lblSecondCommit")!;
        public Button Swap => form.FindControl<Button>("btnSwap")!;
        public CheckBox CompareToMergeBase => form.FindControl<CheckBox>("ckCompareToMergeBase")!;
        public Button CompareDirectories => form.FindControl<Button>("btnCompareDirectoriesWithDiffTool")!;
        public FileStatusList DiffFiles => form.FindControl<FileStatusList>("DiffFiles")!;
        public FileViewer DiffText => form.FindControl<FileViewer>("DiffText")!;
    }

    internal readonly struct EditorAccessor(FormEditor form)
    {
        public FileViewer FileViewer => form.GetTestAccessor().FileViewer;
        public bool HasChanges => form.GetTestAccessor().HasChanges;
        public bool IsSaveEnabled => form.FindControl<Button>("toolStripSaveButton")!.IsEnabled;
        public bool IsWarningVisible => form.FindControl<Control>("panelMessage")!.IsVisible;
        public bool ConfirmClose() => ConfirmEditorClose(form);
        public void SaveChanges() => form.GetTestAccessor().SaveChanges();

        public void LoadText(string fileName, string text, bool hasChanges)
        {
            form.Text = fileName;
            FileViewer.ViewText(fileName, text);
            FileViewer.IsReadOnly = false;
            SetEditorHasChanges(form, hasChanges);
        }
    }

    internal readonly struct CloneAccessor(FormClone form)
    {
        public ComboBox Branches => form.FindControl<ComboBox>("_NO_TRANSLATE_Branches")!;
        public ComboBox Source => form.FindControl<ComboBox>("_NO_TRANSLATE_From")!;
        public void LoadBranches() => LoadCloneBranches(form);
        public bool TryExtractUrl(string text, out string url) => form.GetTestAccessor().TryExtractUrl(text, out url);
    }

    internal readonly struct CompareAccessor(FormCompareToBranch form)
    {
        public BranchSelector BranchSelector => form.FindControl<BranchSelector>("branchSelector")!;
        public Button Compare => form.FindControl<Button>("btnCompare")!;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ConfirmClose")]
    private static extern bool ConfirmEditorClose(FormEditor form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_HasChanges")]
    private static extern void SetEditorHasChanges(FormEditor form, bool value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadBranches")]
    private static extern void LoadCloneBranches(FormClone form);
}
