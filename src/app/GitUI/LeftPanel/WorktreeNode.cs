using System.Diagnostics;
using GitExtensions.Extensibility.Git;
using GitUI.Properties;

namespace GitUI.LeftPanel;

[DebuggerDisplay("(Worktree) Path = {Worktree.Path}, Branch = {Worktree.Branch}")]
internal sealed class WorktreeNode(Tree tree, GitWorktree worktree, bool isCurrent, string displayPath) : Node(tree)
{
    public GitWorktree Worktree { get; } = worktree;
    public bool IsCurrent { get; } = isCurrent;
    private string DisplayPath { get; } = displayPath;

    internal override void OnSelected()
    {
        if (Tree.IgnoreSelectionChangedEvent)
        {
            return;
        }

        if (Worktree.Sha1 is not null)
        {
            // A worktree can be opened even when its HEAD is hidden by a revision filter.
            GoToRevision(Worktree.Sha1, showNoRevisionMsg: false);
        }
    }

    internal override void OnDoubleClick()
    {
        if (!IsCurrent && !Worktree.IsDeleted)
        {
            OpenWorktree();
        }
    }

    public void OpenWorktree()
    {
        if (Worktree.IsDeleted)
        {
            return;
        }

        UICommands.WorktreeSwitch(ParentWindow(), Worktree.Path);
    }

    public void DeleteWorktree()
    {
        if (UICommands.WorktreeDelete(ParentWindow(), Worktree.Path))
        {
            ((WorktreeTree)Tree).Refresh();
        }
    }

    protected override FontStyle GetFontStyle()
        => base.GetFontStyle() | (IsCurrent ? FontStyle.Bold : FontStyle.Regular);

    public override void ApplyStyle()
    {
        base.ApplyStyle();

        if (Worktree.IsDeleted || Worktree.IsPrunable)
        {
            TreeViewNode.ForeColor = SystemColors.GrayText;
        }

        // A locked worktree may be missing on purpose (e.g. on a removable drive), so the lock wins.
        TreeViewNode.ImageKey = TreeViewNode.SelectedImageKey = Worktree.IsLocked ? nameof(Images.Lock)
            : Worktree.IsDeleted || Worktree.IsPrunable ? nameof(Images.DeleteFile)
            : nameof(Images.WorkTree);
        TreeViewNode.ToolTipText = GetToolTipText();

        return;

        string GetToolTipText()
        {
            string? shortSha = Worktree.Sha1?.Length >= 7 ? Worktree.Sha1[..7] : Worktree.Sha1;

            string status = IsCurrent ? " (current)"
                : Worktree.IsDeleted ? " (deleted)"
                : "";

            string branchLine = Worktree.HeadType is GitWorktreeHeadType.Bare ? "bare"
                : Worktree.HeadType is GitWorktreeHeadType.Detached ? $"detached at {shortSha}"
                : Worktree.Branch ?? "unknown";

            string toolTip = shortSha is not null
                ? $"{Worktree.Path}{status}\nBranch: {branchLine}\nHEAD: {shortSha}"
                : $"{Worktree.Path}{status}\nBranch: {branchLine}";

            if (Worktree.IsLocked)
            {
                toolTip += "\n" + (Worktree.LockReason is not null
                    ? string.Format(TranslatedStrings.WorktreeLockedWithReason, Worktree.LockReason)
                    : TranslatedStrings.WorktreeLocked);
            }

            if (Worktree.IsPrunable)
            {
                toolTip += "\n" + string.Format(TranslatedStrings.WorktreePrunable, Worktree.PrunableReason);
            }

            return toolTip;
        }
    }

    protected override string DisplayText()
        => Worktree.GetDisplayName(DisplayPath);

    protected override string NodeName()
        => Worktree.Path;
}
