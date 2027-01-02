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
        => GetWorktreesToDelete().ToDelete.Count > 0;

    /// <summary>
    ///  Gets the paths of the worktrees to delete and the worktrees to keep with the reason:
    ///  the main and the current worktree, locked ones, missing ones (which Prune removes),
    ///  and those whose directory contains a worktree which is kept.
    /// </summary>
    internal (IReadOnlyList<string> ToDelete, IReadOnlyList<string> Kept) GetWorktreesToDelete()
    {
        List<WorktreeNode> toDelete = [];
        List<string> kept = [];
        foreach (WorktreeNode node in Nodes.DepthEnumerator<WorktreeNode>())
        {
            if (GetKeptReason(node) is string reason)
            {
                kept.Add(reason);
            }
            else
            {
                toDelete.Add(node);
            }
        }

        // Deleting a worktree deletes its directory with everything in it, which must not take along a worktree which
        // is kept (or not in this folder). A worktree inside a nested one is inside the outer one too, so one pass is enough.
        List<WorktreeNode> protectedWorktrees = [.. Tree.DepthEnumerator<WorktreeNode>().Where(node => !node.Worktree.IsDeleted && !toDelete.Contains(node))];
        List<string> toDeletePaths = [];
        foreach (WorktreeNode node in toDelete)
        {
            if (protectedWorktrees.FirstOrDefault(other => GitUICommands.IsInWorktreeDirectory(other.Worktree.Path, node.Worktree.Path)) is WorktreeNode inner)
            {
                kept.Add(string.Format(TranslatedStrings.WorktreeKeptContains, node.Worktree.Path, inner.Worktree.Path));
            }
            else
            {
                toDeletePaths.Add(node.Worktree.Path);
            }
        }

        return (toDeletePaths, kept);
    }

    private static string? GetKeptReason(WorktreeNode node)
    {
        // Locked comes before missing: a worktree on an unplugged drive is both, and Prune keeps it while it is locked.
        GitWorktree worktree = node.Worktree;
        return worktree.IsMain ? string.Format(TranslatedStrings.WorktreeKeptMain, worktree.Path)
            : node.IsCurrent ? string.Format(TranslatedStrings.WorktreeKeptCurrent, worktree.Path)
            : worktree.IsLocked && worktree.LockReason is null ? string.Format(TranslatedStrings.WorktreeKeptLocked, worktree.Path)
            : worktree.IsLocked ? string.Format(TranslatedStrings.WorktreeKeptLockedWithReason, worktree.Path, worktree.LockReason)
            : worktree.IsDeleted ? string.Format(TranslatedStrings.WorktreeKeptMissing, worktree.Path)
            : null;
    }

    protected override string DisplayText()
        => displayName;

    // The base tree restores the expanded and selected nodes by name, which must not match another folder shown with the same name.
    protected override string NodeName()
        => Directory;
}
