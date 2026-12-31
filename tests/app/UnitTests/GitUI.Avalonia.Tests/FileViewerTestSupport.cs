using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using GitUI;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.UserControls;

namespace GitExtensionsTests;

// parity-scaffolding: Reads the native viewer state through the actual presentation and find paths.
internal static class FileViewerTestSupport
{
    public static Accessor GetAvaloniaTestAccessor(this FileViewer viewer) => new(viewer);

    public static bool IsUsingGitColoring(this DiffHighlightService service) => GetGitColoring(service);

    internal readonly struct Accessor(FileViewer viewer)
    {
        private FileViewerInternal InternalViewer => viewer.GetTestAccessor().FileViewerInternal;

        public bool IsFindAndReplaceFormCreated => InternalViewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated;

        public FindAndReplaceForm FindAndReplaceForm => InternalViewer.GetAvaloniaTestAccessor().FindAndReplaceForm;

        public bool ShowSyntaxHighlightingInDiff => viewer.GetTestAccessor().ShowSyntaxHighlightingInDiff;

        public HyperlinkButton ShowPreviewLink => viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!;

        public ViewMode ViewMode => GetViewMode(viewer);

        public FileStatusItem? ViewItem => GetViewItem(viewer);

        public bool RaiseContinuousScroll(double delta, KeyModifiers keyModifiers)
            => RaiseContinuousScrollCore(viewer, delta, keyModifiers);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_viewMode")]
    private static extern ref readonly ViewMode GetViewMode(FileViewer viewer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_useGitColoring")]
    private static extern ref readonly bool GetGitColoring(DiffHighlightService service);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_viewItem")]
    private static extern ref readonly FileStatusItem? GetViewItem(FileViewer viewer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RaiseContinuousScroll")]
    private static extern bool RaiseContinuousScrollCore(FileViewer viewer, double delta, KeyModifiers keyModifiers);
}

// parity-scaffolding: Observes the lazy window and rendered selection ranges.
internal static class FileViewerInternalTestSupport
{
    public static Accessor GetAvaloniaTestAccessor(this FileViewerInternal viewer) => new(viewer);

    internal readonly struct Accessor(FileViewerInternal viewer)
    {
        public IReadOnlyList<TextRange> SelectionOccurrences => GetSelectionRenderer(viewer).Markers;

        public bool IsFindAndReplaceFormCreated => GetFindAndReplaceForm(viewer) is not null;

        public FindAndReplaceForm FindAndReplaceForm => GetOrCreateFindAndReplaceForm(viewer);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_selectionOccurrenceRenderer")]
    private static extern ref readonly SelectionOccurrenceRenderer GetSelectionRenderer(FileViewerInternal viewer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_findAndReplaceForm")]
    private static extern ref readonly FindAndReplaceForm? GetFindAndReplaceForm(FileViewerInternal viewer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetOrCreateFindAndReplaceForm")]
    private static extern FindAndReplaceForm GetOrCreateFindAndReplaceForm(FileViewerInternal viewer);
}
