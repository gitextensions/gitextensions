using System.Text;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Ssh;
using GitExtUtils;
using GitUI.HelperDialogs;
using GitUI.Infrastructure;
using GitUI.ScriptsEngine;
using Microsoft;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormDeleteRemoteBranch : GitExtensionsDialog
{
    private readonly TranslationString _deleteRemoteBranchesCaption = new("Delete remote branches");
    private readonly TranslationString _confirmDeleteUnmergedRemoteBranchMessage =
        new("At least one remote branch is unmerged. Are you sure you want to delete it?" + Environment.NewLine + "Deleting a branch can cause commits to be deleted too!");
    private readonly TranslationString _toDeleteCandidates = new("Local tracking branche(s) candidate to deletion:");
    private readonly TranslationString _andMore = new("and {0} more...");

    private readonly string _defaultRemoteBranch = null!;
    private readonly TaskManager _taskManager = GitUI.Compat.DesignTimeTaskManager.Create();
    private HashSet<string>? _mergedBranches;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormDeleteRemoteBranch()
    {
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "delete-branch";
        ManualSectionSubfolder = "branches";
        InitializeComplete();
    }

    public FormDeleteRemoteBranch(IGitUICommands commands, string defaultRemoteBranch)
        : base(commands, enablePositionRestore: false)
    {
        _taskManager.FileAndForget(() => _mergedBranches = [.. Module.GetMergedRemoteBranches()]);

        _defaultRemoteBranch = defaultRemoteBranch;

        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "delete-branch";
        ManualSectionSubfolder = "branches";
        Delete.Click += Delete_Click;
        Branches.SelectedValueChanged += Branches_SelectedValueChanged;
        DeleteRemote.IsCheckedChanged += DeleteRemote_CheckedChanged;
        DeleteLocalTrackingBranch.IsCheckedChanged += DeleteRemote_CheckedChanged;
        AcceptButton = Delete;

        InitializeComplete();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        IReadOnlyList<string> remotes = Module.GetRemoteNames();
        IReadOnlyList<IGitRef> remoteBranches = Module.GetRefs(RefsFilter.Remotes);

        // The shared parser stops at the first slash. Resolve namespaced Git remotes before displaying tracking candidates.
        Branches.BranchesToSelect = remotes.Any(remote => remote.Contains('/'))
            ? [.. remoteBranches.Select(branch =>
            {
                string[] owners = remotes
                    .Where(remote => branch.CompleteName.StartsWith($"{GitRefName.RefsRemotesPrefix}{remote}/", StringComparison.Ordinal))
                    .Take(2)
                    .ToArray();
                return owners.Length switch
                {
                    1 when owners[0] != branch.Remote => new GitRef(Module, branch.ObjectId, branch.CompleteName, owners[0]),
                    2 => new GitRef(Module, branch.ObjectId, branch.CompleteName),
                    _ => branch,
                };
            })]
            : [.. remoteBranches];

        if (_defaultRemoteBranch is not null)
        {
            Branches.SetSelectedText(_defaultRemoteBranch);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        CheckDeleteTrackingAllowed();
        base.OnShown(e);
        Branches.Focus();
    }

    private List<IGitRef> GetSelectedRemotRefs() => [.. Branches.GetSelectedBranches()];
    private void CheckDeleteTrackingAllowed()
    {
        string[] localTracking = GetTrackingReferenceOfRemoteRefs(GetSelectedRemotRefs());
        bool localTrackingBranchesExists = localTracking.Length != 0;
        const int maxDisplayed = 8;

        if (!localTrackingBranchesExists)
        {
            DeleteLocalTrackingBranch.IsChecked = false;
            DeleteLocalTrackingBranch.IsEnabled = false;
            _NO_TRANSLATE_labelLocalTrackingBranches.Text = string.Empty;
        }
        else
        {
            DeleteLocalTrackingBranch.IsEnabled = true;

            StringBuilder branchesToDelete = new();
            branchesToDelete.AppendLine(_toDeleteCandidates.Text);
            foreach (string branch in localTracking.Take(maxDisplayed))
            {
                branchesToDelete.Append(" - ").AppendLine(branch);
            }

            if (localTracking.Length > maxDisplayed)
            {
                branchesToDelete
                    .AppendLine()
                    .AppendFormat(_andMore.Text, localTracking.Length - maxDisplayed);
            }

            // Avalonia constraint: TextBlock renders a final line break as an extra blank line;
            // WinForms Label measures the same StringBuilder output without that blank row.
            _NO_TRANSLATE_labelLocalTrackingBranches.Text = branchesToDelete.ToString().TrimEnd();
        }
    }

    private string[] GetTrackingReferenceOfRemoteRefs(List<IGitRef> remoteRefs)
        => [.. Module.GetRefs(RefsFilter.Heads)
                 .Where(b => remoteRefs.Any(r => b.IsTrackingRemote(r)))
                 .Select(r => r.LocalName)];

    private void Branches_SelectedValueChanged(object? sender, EventArgs e)
        => CheckDeleteTrackingAllowed();

    private void Delete_Click(object? sender, EventArgs e)
    {
        if (DeleteRemote.IsChecked != true)
        {
            return;
        }

        bool notify = false;
        IGitUICommands commands = UICommands;
        IGitModule module = Module;
        try
        {
            List<IGitRef> selectedBranches = GetSelectedRemotRefs();
            IGrouping<string, IGitRef>[] branchesByRemote = [.. selectedBranches.GroupBy(branch => branch.Remote)];

            // Overlapping configured namespaces can name two different branches with the same local ref.
            if (selectedBranches.FirstOrDefault(branch => string.IsNullOrEmpty(branch.Remote)) is { } ambiguousBranch)
            {
                MessageBoxes.Show(this,
                                  $"Git cannot identify a single remote for '{ambiguousBranch.Name}'.",
                                  _deleteRemoteBranchesCaption.Text,
                                  WinFormsShims.MessageBoxButtons.OK,
                                  WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            bool deleteLocalTracking = DeleteLocalTrackingBranch.IsChecked == true;
            Dictionary<string, string[]> localTrackingByRemote = deleteLocalTracking
                ? branchesByRemote.ToDictionary(group => group.Key, group => GetTrackingReferenceOfRemoteRefs([.. group]), StringComparer.Ordinal)
                : [];

            // wait for _mergedBranches to be filled
            _taskManager.JoinPendingOperations();

            // The background branch scan can yield to Close all.

            if (!OwnsDeletion())
            {
                return;
            }

            Validates.NotNull(_mergedBranches);

            bool hasUnmergedBranches = selectedBranches.Any(branch => !_mergedBranches.Contains(branch.CompleteName));
            if (hasUnmergedBranches)
            {
                if (MessageBoxes.Show(this,
                                    _confirmDeleteUnmergedRemoteBranchMessage.Text,
                                    _deleteRemoteBranchesCaption.Text,
                                    WinFormsShims.MessageBoxButtons.YesNo,
                                    WinFormsShims.MessageBoxIcon.Question,
                                    WinFormsShims.MessageBoxDefaultButton.Button2) != WinFormsShims.DialogResult.Yes)
                {
                    return;
                }
            }

            foreach (IGrouping<string, IGitRef> branches in branchesByRemote)
            {
                // A previous remote's after-push script can close the owner.
                if (!OwnsDeletion())
                {
                    return;
                }

                string remote = branches.Key;
                EnsurePageant(remote);

                // Loading a Pageant key can yield to Close all on Windows.
                if (!OwnsDeletion())
                {
                    return;
                }

                // A before-push script can close the dialog or change its repository.
                bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforePush, this);
                if (!success || !OwnsDeletion())
                {
                    return;
                }

                // The selected tracking tip remains the expected remote tip even after a fetch.
                GitArgumentBuilder args = new("push")
                {
                    branches.Select(branch => $"--force-with-lease={GitRefName.RefsHeadsPrefix}{branch.LocalName}:{branch.ObjectId}"),
                    remote.Quote(),
                    branches.Select(branch => $":{GitRefName.RefsHeadsPrefix}{branch.LocalName}"),
                };
                bool remoteDeletionSucceeded = false;
                using FormRemoteProcess form = new(commands, args)
                {
                    Remote = remote,

                    // The Avalonia progress dialog can close before the command reports its exit status.
                    HandleOnExitCallback = (ref bool isError, FormProcess _) =>
                    {
                        remoteDeletionSucceeded = !isError;
                        return false;
                    }
                };
                notify = true;
                form.ShowDialog(this);

                // Close all can arrive while the remote process runs.
                if (HasClosed)
                {
                    return;
                }

                if (remoteDeletionSucceeded && !form.ErrorOccurred() && !module.InTheMiddleOfAction())
                {
                    ScriptsRunner.RunEventScripts(ScriptEvent.AfterPush, this);

                    // An after-push script can close the dialog or change its repository.
                    if (OwnsDeletion() && localTrackingByRemote.TryGetValue(remote, out string[]? originallyTracked))
                    {
                        // Only offer branches tracking the remote that this command successfully changed.
                        string[] trackingBranches = [.. originallyTracked.Intersect(GetTrackingReferenceOfRemoteRefs([.. branches]), StringComparer.Ordinal)];
                        if (trackingBranches.Length > 0)
                        {
                            commands.StartDeleteBranchDialog(this, trackingBranches);
                        }
                    }
                }
            }

            notify = false;
            commands.RepoChangedNotifier.Notify();
            Close();
        }
        finally
        {
            if (notify)
            {
                commands.RepoChangedNotifier.Notify();
            }
        }

        bool OwnsDeletion() => HasRepositoryContext(commands, module);
    }

    private void DeleteRemote_CheckedChanged(object? sender, EventArgs e)
    {
        Delete.IsEnabled = DeleteRemote.IsChecked == true;
    }

    private void EnsurePageant(string remote)
    {
        // Pageant is Windows-only. OpenSSH uses the native credential route on other platforms.
        if (PuttyTools.IsPlink)
        {
            PuttyHelpers.StartPageantIfConfigured(() => Module.GetPuttyKeyFileForRemote(remote));
        }
    }
}
