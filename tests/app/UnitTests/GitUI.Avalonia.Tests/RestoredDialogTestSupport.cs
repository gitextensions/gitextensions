using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Media;
using GitExtensions.Extensibility;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;

namespace GitExtensionsTests;

// parity-scaffolding: Reads the native reflog controls and drives the original data paths.
internal static class FormReflogTestSupport
{
    public static Accessor GetTestAccessor(this FormReflog form) => new(form);

    internal readonly struct Accessor(FormReflog form)
    {
        public ComboBox Branches => form.FindControl<ComboBox>("Branches")!;
        public MenuItem Copy => FindAction("copySha1ToolStripMenuItem");
        public MenuItem CreateBranch => FindAction("createABranchOnThisCommitToolStripMenuItem");
        public ListBox Reflog => form.FindControl<ListBox>("gridReflog")!;
        public MenuItem Reset => FindAction("resetCurrentBranchOnThisCommitToolStripMenuItem");
        public IReadOnlyList<RefLine> RefLines => GetRefLines(form);
        public HyperlinkButton CurrentBranch => form.FindControl<HyperlinkButton>("linkCurrentBranch")!;
        public TextBlock DirtyWorkingDirectory => form.FindControl<TextBlock>("lblDirtyWorkingDirectory")!;
        public FormResetCurrentBranch.ResetType ResetType => GetResetType(form);

        public static IReadOnlyList<RefLine> Parse(string output) => ParseReflogOutput(null, output);

        public void SetRefLines(IReadOnlyList<RefLine> refLines, RefLine? selectedRefLine = null)
            => SetRefLinesCore(form, refLines, selectedRefLine);

        public void SetRepositoryState(bool isDirtyDir, string currentBranch)
            => SetRepositoryStateCore(form, isDirtyDir, currentBranch);

        private MenuItem FindAction(string name)
            => Reflog.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == name);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_refLines")]
    private static extern ref readonly IReadOnlyList<RefLine> GetRefLines(FormReflog form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetResetType")]
    private static extern FormResetCurrentBranch.ResetType GetResetType(FormReflog form);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ParseReflogOutput")]
    private static extern IReadOnlyList<RefLine> ParseReflogOutput(FormReflog? target, string output);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetRefLines")]
    private static extern void SetRefLinesCore(FormReflog form, IReadOnlyList<RefLine> refLines, RefLine? selectedRefLine);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetRepositoryState")]
    private static extern void SetRepositoryStateCore(FormReflog form, bool isDirtyDir, string currentBranch);
}

// parity-scaffolding: Observes the existing remote rows and form controls.
internal static class FormRemotesTestSupport
{
    public static Accessor GetRemoteTestAccessor(this FormRemotes form) => new(form);

    internal readonly struct Accessor(FormRemotes form)
    {
        private ListBox Remotes => form.FindControl<ListBox>("Remotes")!;

        public Button Delete => form.GetTestAccessor().Delete;
        public Button RemoteColor => form.FindControl<Button>("btnRemoteColor")!;
        public Button RemoteColorReset => form.FindControl<Button>("btnRemoteColorReset")!;
        public Grid PullBehaviourDetails => form.GetTestAccessor().PullBehaviourDetails;
        public Button SaveDefaultPushPull => form.GetTestAccessor().SaveDefaultPushPull;
        public int RemoteCount => Remotes.Items.OfType<RemoteListItem>().Count(item => item.Remote is not null);
        public IReadOnlyList<string> RemoteGroupHeaders => [.. Remotes.Items.OfType<RemoteListItem>()
            .Where(item => item.Header is not null).Select(item => item.Header!)];
        public TextBox RemoteName => form.GetTestAccessor().RemoteName;
        public TextBox RemotePrefix => form.GetTestAccessor().RemotePrefix;
        public Button Save => form.GetTestAccessor().Save;
        public TabControl TabControl => form.GetTestAccessor().TabControl;
        public Button ToggleState => form.GetTestAccessor().ToggleState;

        // parity-scaffolding: Seeds the same accepted-color path for the capture reader's unshown form.
        public void SetRemoteColor(Color color) => SetRemoteColorCore(form, color);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetRemoteColor")]
    private static extern void SetRemoteColorCore(FormRemotes form, Color? color);
}

// parity-scaffolding: Exercises the source reset command and reads native dialog actions.
internal static class FormResetCurrentBranchTestSupport
{
    public static Accessor GetTestAccessor(this FormResetCurrentBranch form) => new(form);

    internal readonly struct Accessor(FormResetCurrentBranch form)
    {
        public Button Cancel => form.FindControl<Button>("Cancel")!;
        public RadioButton Hard => form.FindControl<RadioButton>("Hard")!;
        public Button Help => form.FindControl<Button>("_NO_TRANSLATE_Help")!;
        public RadioButton Keep => form.FindControl<RadioButton>("Keep")!;
        public RadioButton Merge => form.FindControl<RadioButton>("Merge")!;
        public RadioButton Mixed => form.FindControl<RadioButton>("Mixed")!;
        public Button Ok => form.FindControl<Button>("Ok")!;
        public RadioButton Soft => form.FindControl<RadioButton>("Soft")!;
        public string BranchInfo => form.FindControl<TextBlock>("_NO_TRANSLATE_BranchInfo")!.Text ?? string.Empty;
        public FormResetCurrentBranch.ResetType? SelectedResetType => GetResetType(form);
        public GitRevision? SummaryRevision => form.FindControl<CommitSummaryUserControl>("commitSummaryUserControl1")!.Revision;

        public ArgumentString? BuildResetCommand() => BuildResetCommandCore(form);

        public void SelectResetType(FormResetCurrentBranch.ResetType resetType) => SelectResetTypeCore(form, resetType);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "BuildResetCommand")]
    private static extern ArgumentString? BuildResetCommandCore(FormResetCurrentBranch form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetResetType")]
    private static extern FormResetCurrentBranch.ResetType? GetResetType(FormResetCurrentBranch form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SelectResetType")]
    private static extern void SelectResetTypeCore(FormResetCurrentBranch form, FormResetCurrentBranch.ResetType resetType);
}
