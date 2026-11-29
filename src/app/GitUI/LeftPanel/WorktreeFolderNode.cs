using System.Diagnostics;
using GitExtensions.Extensibility.Git;

namespace GitUI.LeftPanel;

/// <summary>
///  A folder of the Worktrees tree, shown like a branch folder. A chain of single-child folders is shown as one, e.g. "a/b/c".
/// </summary>
[DebuggerDisplay("(Worktree folder) FullPath = {FullPath}, Directory = {Directory}")]
internal sealed class WorktreeFolderNode(Tree tree, string fullPath, string displayName, string directory) : BasePathNode(tree, fullPath)
{
    /// <summary>
    ///  The directory of the folder on disk.
    /// </summary>
    public string Directory { get; } = directory;

    /// <summary>
    ///  Deletes the worktrees in this folder and its subfolders, except those listed as kept by <see cref="GetWorktreesToDelete"/>.
    /// </summary>
    public void DeleteWorktrees()
    {
        (IReadOnlyList<string> toDelete, IReadOnlyList<string> kept) = GetWorktreesToDelete();
        if (toDelete.Count > 0 && UICommands.WorktreeDeleteAll(ParentWindow(), toDelete, kept))
        {
            ((WorktreeTree)Tree).Refresh();
        }
    }

    internal bool HasWorktreesToDelete()
        => Nodes.DepthEnumerator<WorktreeNode>().Any(node => GetKeptReason(node) is null);

    /// <summary>
    ///  Gets the paths of the worktrees to delete and the worktrees to keep with the reason:
    ///  the main and the current worktree, missing ones (which Prune removes) and locked ones.
    /// </summary>
    internal (IReadOnlyList<string> ToDelete, IReadOnlyList<string> Kept) GetWorktreesToDelete()
    {
        List<string> toDelete = [];
        List<string> kept = [];
        foreach (WorktreeNode node in Nodes.DepthEnumerator<WorktreeNode>())
        {
            if (GetKeptReason(node) is string reason)
            {
                kept.Add(reason);
            }
            else
            {
                toDelete.Add(node.Worktree.Path);
            }
        }

        return (toDelete, kept);
    }

    private static string? GetKeptReason(WorktreeNode node)
    {
        GitWorktree worktree = node.Worktree;
        return worktree.IsMain ? string.Format(TranslatedStrings.WorktreeKeptMain, worktree.Path)
            : node.IsCurrent ? string.Format(TranslatedStrings.WorktreeKeptCurrent, worktree.Path)
            : worktree.IsDeleted ? string.Format(TranslatedStrings.WorktreeKeptMissing, worktree.Path)
            : !worktree.IsLocked ? null
            : worktree.LockReason is null ? string.Format(TranslatedStrings.WorktreeKeptLocked, worktree.Path)
            : string.Format(TranslatedStrings.WorktreeKeptLockedWithReason, worktree.Path, worktree.LockReason);
    }

    protected override string DisplayText()
        => displayName;

    // The base tree restores the expanded and selected nodes by name, which must not match another folder shown with the same name.
    protected override string NodeName()
        => Directory;
}
