using System.Diagnostics;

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

    protected override string DisplayText()
        => displayName;

    // The base tree restores the expanded and selected nodes by name, which must not match another folder shown with the same name.
    protected override string NodeName()
        => Directory;
}
