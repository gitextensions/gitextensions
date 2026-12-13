using System.Diagnostics;
using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.LeftPanel.Interfaces;
using GitUI.Properties;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.LeftPanel;

[DebuggerDisplay("(Local) FullPath = {FullPath}, Hash = {ObjectId}, Visible: {Visible}")]
internal sealed class LocalBranchNode : BaseBranchLeafNode, IGitRefActions, ICanRename, ICanDelete
{
    /// <summary>The image key of a local branch checked out in another worktree.</summary>
    internal const string BranchLocalWorktreeImageKey = nameof(Images.BranchLocal) + "Worktree";

    /// <summary>The image key of a merged local branch checked out in another worktree.</summary>
    internal const string BranchLocalMergedWorktreeImageKey = nameof(Images.BranchLocalMerged) + "Worktree";

    public LocalBranchNode(Tree tree, in ObjectId objectId, string fullPath, bool isCurrent, bool visible)
        : base(tree, objectId, fullPath, visible, Images.BranchLocal, Images.BranchLocalMerged)
    {
        IsCurrent = isCurrent;
    }

    /// <summary>Indicates whether this is the currently checked-out branch.</summary>
    public bool IsCurrent { get; }

    /// <summary>
    ///  The worktree in which the branch is checked out, or <see langword="null"/>.
    /// </summary>
    public GitWorktree? Worktree { get; private set; }

    /// <summary>
    ///  Updates <see cref="Worktree"/> and the look of the node.
    /// </summary>
    public void UpdateWorktree(GitWorktree? worktree)
    {
        if (Worktree == worktree)
        {
            return;
        }

        Worktree = worktree;
        ApplyStyle();
    }

    protected override WinFormsShims.FontStyle GetFontStyle()
        => base.GetFontStyle() | (IsCurrent ? WinFormsShims.FontStyle.Bold : WinFormsShims.FontStyle.Regular);

    public override void ApplyStyle()
    {
        base.ApplyStyle();

        // The current branch is shown in bold instead.
        if (Worktree is null || IsCurrent || !Visible)
        {
            return;
        }

        // Avalonia headers take an image directly instead of indexing a native ImageList.
        TreeViewNode.SetImage(NativeTreeWorktreeImage.Get(IsMerged ? BranchLocalMergedWorktreeImageKey : BranchLocalWorktreeImageKey));

        string worktreeLine = string.Format(TranslatedStrings.BranchCheckedOutInWorktree, Worktree.Path);
        string? tooltip = ToolTip.GetTip(TreeViewNode) as string;
        ToolTip.SetTip(TreeViewNode, string.IsNullOrEmpty(tooltip) ? worktreeLine : $"{tooltip}\n{worktreeLine}");
    }

    public override bool Equals(object? obj)
        => base.Equals(obj) && obj is LocalBranchNode;

    public override int GetHashCode()
        => base.GetHashCode();

    internal override void OnDoubleClick()
    {
        Checkout();
    }

    internal override void OnSelected()
    {
        if (Tree.IgnoreSelectionChangedEvent)
        {
            return;
        }

        base.OnSelected();
        SelectRevision();
    }

    internal override void OnRename()
    {
        Rename();
    }

    internal override void OnDelete()
    {
        Delete();
    }

    public bool Checkout()
    {
        return MessageBoxes.ConfirmBranchCheckout(ParentWindow(), FullPath) && UICommands.StartCheckoutBranch(ParentWindow(), branch: FullPath, remote: false);
    }

    public bool CreateBranch()
    {
        return UICommands.StartCreateBranchDialog(ParentWindow(), branch: FullPath);
    }

    public bool Merge()
    {
        return UICommands.StartMergeBranchDialog(ParentWindow(), branch: FullPath);
    }

    public bool Delete()
    {
        return UICommands.StartDeleteBranchDialog(ParentWindow(), branch: FullPath);
    }

    public bool Rename()
    {
        return UICommands.StartRenameDialog(ParentWindow(), branch: FullPath);
    }
}
