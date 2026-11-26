using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.Editor;

namespace GitExtensionsTests;

// parity-scaffolding: Lets threading fixtures exercise the actual viewer and pending operations.
internal static class RevisionDiffControlTestSupport
{
    public static Accessor GetAvaloniaTestAccessor(this RevisionDiffControl control) => new(control);

    internal readonly struct Accessor(RevisionDiffControl control)
    {
        public FileStatusList DiffFiles => control.GetTestAccessor().DiffFiles;
        public FileViewer DiffText => control.GetTestAccessor().DiffText;
        public BlameControl BlameControl => control.FindControl<BlameControl>("BlameControl")!;
        public TaskManager TaskManager => GetTaskManager(control);

        public void ShowSelectedFile(bool ensureNoSwitchToFilter = false, int? line = null)
            => RevisionDiffControlTestSupport.ShowSelectedFile(control, ensureNoSwitchToFilter, line);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_taskManager")]
    private static extern ref TaskManager GetTaskManager(RevisionDiffControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ShowSelectedFile")]
    private static extern void ShowSelectedFile(RevisionDiffControl control, bool ensureNoSwitchToFilter, int? line);
}
