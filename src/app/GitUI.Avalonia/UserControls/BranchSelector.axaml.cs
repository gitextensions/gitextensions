using Avalonia.Controls;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using Microsoft.VisualStudio.Threading;

namespace GitUI.UserControls;

public partial class BranchSelector : GitModuleControl
{
    public event EventHandler? SelectedIndexChanged;

    private readonly bool _isLoading;
    private IReadOnlyList<ObjectId>? _containObjectIds;
    private string[]? _localBranches;
    private string[]? _remoteBranches;
    private readonly CancellationTokenSequence _changes = new();
    public ObjectId CommitToCompare;

    public BranchSelector()
    {
        _isLoading = true;
        try
        {
            InitializeComponent();
            Branches.SelectionChanged += Branches_SelectedIndexChanged;
            LocalBranch.IsCheckedChanged += LocalBranch_CheckedChanged;
            Remotebranch.IsCheckedChanged += Remotebranch_CheckedChanged;
            InitializeComplete();
        }
        finally
        {
            _isLoading = false;
        }
    }

    public bool IsRemoteBranchChecked => Remotebranch.IsChecked == true;
    public string SelectedBranchName => Branches.Text ?? Branches.SelectedItem?.ToString() ?? string.Empty;

    // The editable native list displays short names. Keep a listed branch distinct from a same-named tag.
    internal string? SelectedBranchReference
    {
        get
        {
            string branchName = SelectedBranchName;
            if (!Branches.Items.OfType<string>().Contains(branchName, StringComparer.Ordinal))
            {
                return null;
            }

            string prefix = IsRemoteBranchChecked ? GitRefName.RefsRemotesPrefix : GitRefName.RefsHeadsPrefix;
            return prefix + branchName;
        }
    }

    // Avalonia UserControl has no Text property; retain the original read-only consumer boundary.
    public string Text => SelectedBranchName;

    public void Initialize(bool remote, IReadOnlyList<ObjectId>? containObjectIds)
    {
        _changes.CancelCurrent();
        lbChanges.Text = string.Empty;
        LocalBranch.IsChecked = !remote;
        Remotebranch.IsChecked = remote;

        _containObjectIds = containObjectIds;

        string[] branches = _containObjectIds is not null
            ? GetContainsRevisionBranches()
            : LocalBranch.IsChecked == true
                ? GetLocalBranches()
                : GetRemoteBranches();
        Branches.ItemsSource = branches;

        if (_containObjectIds is not null && branches.Length == 1)
        {
            Branches.SelectedIndex = 0;
        }
        else
        {
            Branches.SelectedItem = null;
            Branches.Text = string.Empty;
        }

        string[] GetLocalBranches()
        {
            return _localBranches ??= [.. Module.GetRefs(RefsFilter.Heads).Select(b => b.Name)];
        }

        string[] GetRemoteBranches()
        {
            return _remoteBranches ??= [.. Module.GetRefs(RefsFilter.Remotes).Select(b => b.Name)];
        }

        string[] GetContainsRevisionBranches()
        {
            HashSet<string> result = [];

            if (_containObjectIds.Count > 0)
            {
                IEnumerable<string> branches =
                    Module.GetAllBranchesWhichContainGivenCommit(_containObjectIds[0],
                                                                 getLocal: LocalBranch.IsChecked == true,
                                                                 getRemote: LocalBranch.IsChecked != true,
                                                                 cancellationToken: default)
                        .Where(a => !DetachedHeadParser.IsDetachedHead(a) &&
                                    !a.EndsWith("/HEAD"));
                result.UnionWith(branches);
            }

            for (int index = 1; index < _containObjectIds.Count; index++)
            {
                ObjectId containObjectId = _containObjectIds[index];
                IEnumerable<string> branches =
                    Module.GetAllBranchesWhichContainGivenCommit(containObjectId,
                                                                 getLocal: LocalBranch.IsChecked == true,
                                                                 getRemote: LocalBranch.IsChecked != true,
                                                                 cancellationToken: default)
                        .Where(a => !DetachedHeadParser.IsDetachedHead(a) &&
                                    !a.EndsWith("/HEAD"));
                result.IntersectWith(branches);
            }

            return [.. result];
        }
    }

    private void Branches_SelectedIndexChanged(object? sender, EventArgs e)
    {
        CancellationToken request = _changes.Next();
        lbChanges.Text = string.Empty;
        FireSelectionChangedEvent(sender, e);

        if (string.IsNullOrWhiteSpace(SelectedBranchName))
        {
            lbChanges.Text = string.Empty;
        }
        else
        {
            string branchName = SelectedBranchReference ?? SelectedBranchName;
            IGitUICommands commands = UICommands;
            IGitModule module = commands.Module;
            TopLevel? owner = TopLevel.GetTopLevel(this);
            ObjectId comparison = CommitToCompare;
            ObjectId currentCheckout = CommitToCompare.IsZero ? module.GetCurrentCheckout() : CommitToCompare;

            if (currentCheckout.IsZero)
            {
                lbChanges.Text = string.Empty;
                return;
            }

            ThreadHelper.FileAndForget(async () =>
            {
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                string text = module.GetCommitCountString(currentCheckout, branchName);
                await this.SwitchToMainThreadAsync();

                // An older background count can finish after the native selection or repository changes.
                if (!request.IsCancellationRequested
                    && ReferenceEquals(owner, TopLevel.GetTopLevel(this))
                    && (owner is not Window window || window.IsVisible)
                    && TryGetUICommandsDirect(out IGitUICommands? current) && ReferenceEquals(commands, current)
                    && ReferenceEquals(module, current.Module) && comparison == CommitToCompare
                    && string.Equals(branchName, SelectedBranchReference ?? SelectedBranchName, StringComparison.Ordinal))
                {
                    lbChanges.Text = text;
                }
            });
        }
    }

    private void LocalBranch_CheckedChanged(object? sender, EventArgs e)
    {
        Branches.Focus();

        // We only need to refresh the dialog once -> RemoteBranchCheckedChanged will trigger this
        ////BranchTypeChanged();
    }

    private void Remotebranch_CheckedChanged(object? sender, EventArgs e)
    {
        Branches.Focus();
        if (!_isLoading)
        {
            Initialize(IsRemoteBranchChecked, null);
        }

        FireSelectionChangedEvent(sender, e);
    }

    private void FireSelectionChangedEvent(object? sender, EventArgs e)
    {
        SelectedIndexChanged?.Invoke(sender, e);
    }

    public void Focus()
    {
        Branches.Focus();
    }
}
