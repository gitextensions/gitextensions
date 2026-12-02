using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormDeleteBranch : GitExtensionsDialog
{
    private readonly TranslationString _deleteBranchCaption = new("Delete Branches");
    private readonly TranslationString _cannotDeleteCurrentBranchMessage = new("Cannot delete the branch “{0}” which you are currently on.");
    private readonly TranslationString _deleteBranchConfirmTitle = new("Delete Confirmation");
    private readonly TranslationString _deleteBranchQuestion = new("The selected branch(es) have not been merged into HEAD.\r\nProceed?");
    private readonly TranslationString _useReflogHint = new("Did you know you can use reflog to restore deleted branches?");
    private readonly TranslationString _branchUsedByWorktreeQuestion = new("The following branches are checked out in worktrees and cannot be deleted directly:\n\n{0}\n\nDo you want to delete the worktrees and branches together?");
    private readonly TranslationString _cannotDeleteBranchInMainWorktree = new("The branch \u201c{0}\u201d cannot be deleted because it is checked out in the main worktree at:\n{1}");

    private readonly IEnumerable<string> _defaultBranches = [];
    private string? _currentBranch;
    private HashSet<string>? _mergedBranches;

    // The native confirmations can dispatch another Delete while the selection is being confirmed.
    private bool _deleteInProgress;

    public FormDeleteBranch()
    {
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "delete-branch";
        ManualSectionSubfolder = "branches";
        Delete.Click += Delete_Click;
        InitializeComplete();
    }

    public FormDeleteBranch(IGitUICommands commands, IEnumerable<string> defaultBranches)
        : base(commands, enablePositionRestore: false)
    {
        _defaultBranches = [.. defaultBranches];

        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "delete-branch";
        ManualSectionSubfolder = "branches";
        Delete.Click += Delete_Click;
        AcceptButton = Delete;
        InitializeComplete();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        Branches.BranchesToSelect = Module.GetRefs(RefsFilter.Heads).ToList();
        if (AppSettings.DontConfirmDeleteUnmergedBranch)
        {
            // no need to fill _mergedBranches
            _currentBranch = Module.GetSelectedBranch();
        }
        else
        {
            _mergedBranches = [];
            foreach (string branch in Module.GetMergedBranches())
            {
                if (branch.StartsWith("* "))
                {
                    _currentBranch = branch.Trim('*', ' ');
                }
                else
                {
                    // Git prefixes a merged branch checked out in another worktree with "+ ".
                    _mergedBranches.Add(branch.StartsWith("+ ", StringComparison.Ordinal) ? branch[2..].Trim() : branch.Trim());
                }
            }
        }

        if (_defaultBranches.Any())
        {
            Branches.SetSelectedText(string.Join(' ', _defaultBranches));
        }

        Branches.Select();
    }

    private void Delete_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || _deleteInProgress)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        _deleteInProgress = true;
        try
        {
            IGitRef[] selectedBranches = [.. Branches.GetSelectedBranches()];
            if (selectedBranches.Length == 0)
            {
                return;
            }

            if (_currentBranch is not null && selectedBranches.Any(branch => branch.Name == _currentBranch))
            {
                MessageBoxes.Show(
                    this,
                    string.Format(_cannotDeleteCurrentBranchMessage.Text, _currentBranch),
                    _deleteBranchCaption.Text,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            if (!AppSettings.DontConfirmDeleteUnmergedBranch)
            {
                HashSet<string> mergedBranches = _mergedBranches
                    ?? throw new InvalidOperationException($"{nameof(FormDeleteBranch)} was not loaded.");

                // always treat branches as unmerged if there is no current branch (HEAD is detached)
                bool hasUnmergedBranches = _currentBranch is null
                    || DetachedHeadParser.IsDetachedHead(_currentBranch)
                    || selectedBranches.Any(branch => !mergedBranches.Contains(branch.Name));
                if (hasUnmergedBranches
                    && !MessageBoxes.ConfirmSuppressible(this, _deleteBranchQuestion.Text, _deleteBranchConfirmTitle.Text, AppSettings.DontConfirmDeleteUnmergedBranch, icon: TaskDialogIcon.Warning, footnote: _useReflogHint.Text, defaultNo: true))
                {
                    return;
                }
            }

            if (!OwnsDeletion())
            {
                return;
            }

            // Collect the unmerged-branch decision before any linked checkout can be removed.
            selectedBranches = HandleWorktreeBranches(selectedBranches);
            if (selectedBranches.Length == 0 || !OwnsDeletion())
            {
                return;
            }

            IGitCommand command = Commands.DeleteBranch(selectedBranches, force: true);
            if (commands.StartCommandLineProcessDialog(this, command) && OwnsDeletion())
            {
                Close();
            }
        }
        finally
        {
            _deleteInProgress = false;
        }

        bool OwnsDeletion() => IsVisible && ReferenceEquals(Module, module);
    }

    /// <summary>
    ///  Checks whether any of <paramref name="selectedBranches"/> are checked out in worktrees
    ///  other than the current one. For linked worktrees, offers to delete the worktree and branch
    ///  together. For the main worktree, shows an error. Returns the branches that should proceed
    ///  to deletion.
    /// </summary>
    private IGitRef[] HandleWorktreeBranches(IGitRef[] selectedBranches)
    {
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IReadOnlyList<GitWorktree> worktrees = module.GetWorktrees();
        if (worktrees.Count <= 1)
        {
            return selectedBranches;
        }

        string currentWorkingDir = module.WorkingDir;
        WorktreeBranchClassification classification = ClassifyWorktreeBranches(
            selectedBranches,
            worktrees,
            currentWorkingDir);

        if (!classification.HasDeletedWorktrees
            && classification.MainWorktreeBranches.Count == 0
            && classification.LinkedWorktreeBranches.Count == 0)
        {
            return selectedBranches;
        }

        // Prune stale worktree entries whose directories no longer exist,
        // so they no longer block branch deletion.
        if (classification.HasDeletedWorktrees)
        {
            commands.StartCommandLineProcessDialog(this, command: null, "worktree prune");
            if (!OwnsDeletion())
            {
                return [];
            }
        }

        HashSet<string> excludedBranches = [];
        if (classification.MainWorktreeBranches.Count > 0)
        {
            (IGitRef branch, GitWorktree worktree) = classification.MainWorktreeBranches[0];
            MessageBoxes.Show(
                this,
                string.Format(_cannotDeleteBranchInMainWorktree.Text, branch.Name, worktree.Path),
                _deleteBranchCaption.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Warning);
            excludedBranches.Add(branch.Name);
            if (!OwnsDeletion())
            {
                return [];
            }
        }

        if (classification.LinkedWorktreeBranches.Count > 0)
        {
            Dictionary<string, string?> gitDirectories = classification.LinkedWorktreeBranches.ToDictionary(
                item => item.Worktree.Path, item => WorktreePath.GetLinkedGitDirectory(item.Worktree.Path));
            string branchList = string.Join(
                "\n",
                classification.LinkedWorktreeBranches.Select(item => $"\u2022 {item.Branch.Name}  \u2192  {item.Worktree.Path}"));
            TaskDialogPage page = new()
            {
                Text = string.Format(_branchUsedByWorktreeQuestion.Text, branchList),
                Caption = _deleteBranchCaption.Text,
                Heading = TranslatedStrings.CannotBeUndone,
                Icon = TaskDialogIcon.Warning,
                DefaultButton = TaskDialogButton.No,
                AllowCancel = true,
                SizeToContent = true,
            };
            page.Buttons.Add(TaskDialogButton.Yes);
            page.Buttons.Add(TaskDialogButton.No);

            TaskDialogButton response = TaskDialog.ShowDialog(this, page);
            if (!OwnsDeletion())
            {
                return [];
            }

            if (response == TaskDialogButton.Yes)
            {
                foreach ((IGitRef branch, GitWorktree worktree) in classification.LinkedWorktreeBranches)
                {
                    if (!OwnsDeletion())
                    {
                        return [];
                    }

                    string? gitDirectory = gitDirectories[worktree.Path];

                    // Recheck the confirmed checkout before Git's directory deletion fallback can run.
                    bool isRegisteredCheckout = gitDirectory is not null
                        && WorktreePath.AreEqual(
                            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(gitDirectory)),
                            Path.Combine(module.GitCommonDirectory, "worktrees"))
                        && module.GetWorktrees().Any(current => !current.IsDeleted
                            && current.Branch == branch.Name
                            && WorktreePath.AreEqual(current.Path, worktree.Path))
                        && !WorktreePath.IsCurrent(module, worktree.Path)
                        && WorktreePath.AreEqual(gitDirectory, WorktreePath.GetLinkedGitDirectory(worktree.Path));
                    string? errorMessage = null;
                    if (!isRegisteredCheckout || !module.TryRemoveWorktree(worktree.Path, out errorMessage))
                    {
                        MessageBoxes.Show(
                            this,
                            $"{string.Format(TranslatedStrings.DeleteWorktreeFailed, worktree.Path)}\n{errorMessage}",
                            TranslatedStrings.Error,
                            WinFormsShims.MessageBoxButtons.OK,
                            WinFormsShims.MessageBoxIcon.Error);
                        excludedBranches.Add(branch.Name);
                    }
                }
            }
            else
            {
                foreach ((IGitRef branch, _) in classification.LinkedWorktreeBranches)
                {
                    excludedBranches.Add(branch.Name);
                }
            }
        }

        return excludedBranches.Count > 0
            ? selectedBranches.Where(branch => !excludedBranches.Contains(branch.Name)).ToArray()
            : selectedBranches;

        bool OwnsDeletion() => IsVisible && ReferenceEquals(Module, module);
    }

    /// <summary>
    ///  Classifies selected branches by how they relate to worktrees: in the main worktree,
    ///  in a linked worktree, or in a deleted (stale) worktree. Branches in the current
    ///  working directory's worktree are excluded (handled separately as "current branch").
    /// </summary>
    internal static WorktreeBranchClassification ClassifyWorktreeBranches(
        IReadOnlyList<IGitRef> selectedBranches,
        IReadOnlyList<GitWorktree> worktrees,
        string currentWorkingDir)
    {
        bool hasDeletedWorktrees = false;
        List<(IGitRef Branch, GitWorktree Worktree)> mainWorktreeBranches = [];
        List<(IGitRef Branch, GitWorktree Worktree)> linkedWorktreeBranches = [];

        for (int i = 0; i < worktrees.Count; i++)
        {
            GitWorktree worktree = worktrees[i];
            if (worktree.Branch is null)
            {
                continue;
            }

            if (worktree.IsDeleted)
            {
                if (selectedBranches.Any(branch => branch.Name == worktree.Branch))
                {
                    hasDeletedWorktrees = true;
                }

                continue;
            }

            // Compare with the host path rules before treating another worktree as the current checkout.
            if (WorktreePath.AreEqual(worktree.Path, currentWorkingDir))
            {
                continue;
            }

            foreach (IGitRef branch in selectedBranches)
            {
                if (branch.Name == worktree.Branch)
                {
                    if (i == 0)
                    {
                        mainWorktreeBranches.Add((branch, worktree));
                    }
                    else
                    {
                        linkedWorktreeBranches.Add((branch, worktree));
                    }

                    break;
                }
            }
        }

        return new(hasDeletedWorktrees, mainWorktreeBranches, linkedWorktreeBranches);
    }

    internal readonly record struct WorktreeBranchClassification(
        bool HasDeletedWorktrees,
        IReadOnlyList<(IGitRef Branch, GitWorktree Worktree)> MainWorktreeBranches,
        IReadOnlyList<(IGitRef Branch, GitWorktree Worktree)> LinkedWorktreeBranches);
}
