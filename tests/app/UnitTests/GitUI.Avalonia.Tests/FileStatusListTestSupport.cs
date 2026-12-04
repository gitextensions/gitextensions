using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using GitUI;
using GitUI.UserControls;

namespace GitExtensionsTests;

// parity-scaffolding: Drives the actual FileStatusList context menu opening.
internal static class FileStatusListTestSupport
{
    public static bool UpdateContextMenu(this FileStatusList control)
    {
        CancelEventArgs args = new();
        ItemContextMenuOpening(control, control.FindControl<ContextMenu>("ItemContextMenu"), args);
        return args.Cancel;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ItemContextMenu_Opening")]
    private static extern void ItemContextMenuOpening(FileStatusList control, object? sender, CancelEventArgs args);
}

// parity-scaffolding: Observes the original revision-filter history and branch completion path.
internal static class FilterToolBarTestSupport
{
    public static IReadOnlyList<string> GetRevisionFilters(this FilterToolBar toolbar) => RevisionFilters(toolbar);

    public static void UpdateBranchFilterItems(this FilterToolBar toolbar) => UpdateBranchFilterItemsCore(toolbar);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_revisionFilters")]
    private static extern ref readonly List<string> RevisionFilters(FilterToolBar toolbar);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateBranchFilterItems")]
    private static extern void UpdateBranchFilterItemsCore(FilterToolBar toolbar);
}
