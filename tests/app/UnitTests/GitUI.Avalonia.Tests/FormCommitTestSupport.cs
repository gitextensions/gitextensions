using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitExtensions.Extensibility;
using GitUI;
using GitUI.CommandsDialogs;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises native-only commit state and commands in the test assembly.
internal static class FormCommitTestSupport
{
    public static Task WaitForClosePersistenceAsync(this FormCommit form) => GetClosePersistenceTask(form);

    public static FileStatusList GetCurrentFilesList(this FormCommit form) => GetCurrentFilesListField(form);

    public static void ApplySelectionFilter(this FormCommit form)
        => ApplySelectionFilter(form, form.FindControl<ComboBox>("selectionFilter")!.Text ?? string.Empty);

    public static void PopulateCommitMessageHistory(this FormCommit form)
        => PopulateCommitMessageHistory(form, form.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!, EventArgs.Empty);

    public static void PopulateCommitTemplates(this FormCommit form)
        => PopulateCommitTemplates(form, form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!, EventArgs.Empty);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_closePersistenceTask")]
    private static extern ref Task GetClosePersistenceTask(FormCommit form);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_currentFilesList")]
    private static extern ref FileStatusList GetCurrentFilesListField(FormCommit form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateCommitArguments")]
    public static extern ArgumentString CreateCommitArguments(this FormCommit form, bool amend, bool allowEmpty);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "IsCommitMessageValid")]
    public static extern bool IsCommitMessageValid(this FormCommit form, string message);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplySelectionFilter")]
    private static extern void ApplySelectionFilter(FormCommit form, string text);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CommitMessageToolStripMenuItemDropDownOpening")]
    private static extern void PopulateCommitMessageHistory(FormCommit form, object sender, EventArgs e);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "commitTemplatesToolStripMenuItem_DropDownOpening")]
    private static extern void PopulateCommitTemplates(FormCommit form, object sender, EventArgs e);
}
