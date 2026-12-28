using System.Data;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Ssh;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.Infrastructure;
using GitUI.ScriptsEngine;
using Microsoft;
using ResourceManager;
using ColumnHeader = GitUI.Compat.WinFormsControls.ColumnHeader;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormPush : GitModuleForm
{
#pragma warning disable SX1309 // Preserve the original Designer component name.
    private readonly ToolTip toolTip1 = new();
#pragma warning restore SX1309

    private const string HeadText = "HEAD";
    private const string AllRefs = "[ All ]";
    private const string LocalColumnName = "Local";
    private const string RemoteColumnName = "Remote";
    private const string AheadColumnName = "New";
    private const string PushColumnName = "Push";
    private const string ForceColumnName = "Force";
    private const string DeleteColumnName = "Delete";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private string? _currentBranchName;
    private ConfigFileRemote? _currentBranchRemote;
    private bool _candidateForRebasingMergeCommit;
    private string? _selectedBranch;
    private ConfigFileRemote? _selectedRemote;
    private string? _selectedRemoteBranchName;

    // The native process window and confirmations pump the dispatcher while a push is active.
    private sealed record PushRequest(IGitUICommands Commands, IGitModule Module)
    {
        public ConfigFileRemote? Remote { get; set; }
        public string? PullRequestUrl { get; set; }
    }

    private IReadOnlyList<IGitRef> _gitRefs = [];

    private readonly IConfigFileRemoteSettingsManager _remotesManager = null!;

    public bool ErrorOccurred { get; private set; }
    private readonly int _pushColumnIndex;

    private readonly TranslationString _branchNewForRemote = new(
        "The branch you are about to push seems to be a new branch for the remote."
        + Environment.NewLine + "Are you sure you want to push this branch?");
    private readonly TranslationString _noCurrentBranch = new("No branch is selected, cannot push.");
    private readonly TranslationString _pushCaption = new("Push");
    private readonly TranslationString _pushToCaption = new("Push to {0}");
    private readonly TranslationString _selectDestinationDirectory = new("Please select a destination directory");
    private readonly TranslationString _errorPushToRemoteCaption = new("Push to remote");
    private readonly TranslationString _configureRemote = new(
        $"Please configure a remote repository first.{Environment.NewLine}Would you like to do it now?");
    private readonly TranslationString _selectTag = new("You need to select a tag to push or select \"Push all tags\".");
    private readonly TranslationString _updateTrackingReference = new(
        "The branch {0} does not have a tracking reference. Do you want to add a tracking reference to {1}?");
    private readonly TranslationString _pullRepositoryMainMergeInstruction = new("Pull latest changes from remote repository");
    private readonly TranslationString _pullRepositoryMainForceInstruction = new("Push rejected");
    private readonly TranslationString _pullRepositoryMergeInstruction = new(
        "The push was rejected because the tip of your current branch is behind its remote counterpart. "
        + "Merge the remote changes before pushing again.");
    private readonly TranslationString _pullRepositoryForceInstruction = new(
        "The push was rejected because the tip of your current branch is behind its remote counterpart");
    private readonly TranslationString _pullDefaultButton = new("&Pull with the default pull action ({0})");
    private readonly TranslationString _pullRebaseButton = new("Pull with &rebase");
    private readonly TranslationString _pullMergeButton = new("Pull with &merge");
    private readonly TranslationString _pushForceButton = new("&Force push with lease");
    private readonly TranslationString _pullActionNone = new("none");
    private readonly TranslationString _pullActionFetch = new("fetch");
    private readonly TranslationString _pullActionRebase = new("rebase");
    private readonly TranslationString _pullActionMerge = new("merge");
    private readonly TranslationString _pullRepositoryCaption = new("Push was rejected from \"{0}\"");
    private readonly TranslationString _useForceWithLeaseInstead = new(
        "Force push may overwrite changes since your last fetch. Do you want to use the safer force with lease instead?");
    private readonly TranslationString _forceWithLeaseTooltips = new(
        "Force with lease is a safer way to force push. It ensures you only overwrite work that you have seen in your local repository");
    private bool _updatingForceOptions;

    public FormPush()
    {
        InitializeComponent();
        ApplySourceAutoSize();
        WireControls();
        InitializeComplete();
    }

    public FormPush(IGitUICommands commands, string? branchName = null)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        ApplySourceAutoSize();
        WireControls();

        // can't be set in OnLoad, because after PushAndShowDialogWhenFailed()
        // they are reset to false
        _remotesManager = new ConfigFileRemoteSettingsManager(() => Module);
        _gitRefs = Module.GetRefs(RefsFilter.Heads | RefsFilter.Remotes);
        _currentBranchName = Module.GetSelectedBranch();

        // refresh registered git remotes
        UserGitRemotes = [.. _remotesManager.LoadRemotes(loadDisabled: false)];

        RecursiveSubmodules.SelectedIndex = Math.Clamp(AppSettings.RecursiveSubmodules, 0, 2);
        BindRemotesDropDown(selectedRemoteName: null);
        UpdateBranchDropDown();
        branchName ??= _currentBranchName;
        string selectedBranch = DetachedHeadParser.IsDetachedHead(branchName) ? HeadText : branchName ?? string.Empty;
        _NO_TRANSLATE_Branch.SelectedItem = _NO_TRANSLATE_Branch.Items.OfType<string>().FirstOrDefault(item => item == selectedBranch);
        _NO_TRANSLATE_Branch.Text = selectedBranch;
        UpdateRemoteBranchDropDown();
        BranchSelectedValueChanged(this, EventArgs.Empty);
        EnableLoadSshButton();

        if (AppSettings.AlwaysShowAdvOpt)
        {
            ShowOptions_LinkClicked(this, EventArgs.Empty);
        }

        // Save the value because later the value for all the columns will be at '0'
        _pushColumnIndex = PushColumn.DisplayIndex;

        // Handle left button click to also open the context menu
        // Avalonia renders the header outside the list's visual tree.
        PushColumn.PointerReleased += BranchGrid_ColumnHeaderMouseClick;
        InitializeComplete();

        txtBranchFilter.TextChanged += (_, _) => UpdateBranchFilter();
    }

    /// <summary>
    /// Gets the list of remotes configured in .git/config file.
    /// </summary>
    private List<ConfigFileRemote>? UserGitRemotes { get; set; }

    public WinFormsShims.DialogResult PushAndShowDialogWhenFailed(WinFormsShims.IWin32Window? owner = null)
    {
        if (!PushChanges(owner))
        {
            return ShowDialog(owner);
        }

        return WinFormsShims.DialogResult.OK;
    }

    private bool CheckIfRemoteExist()
    {
        if (UserGitRemotes?.Count > 0)
        {
            return true;
        }

        if (MessageBoxes.Show(
                this,
                _configureRemote.Text,
                _errorPushToRemoteCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Error) == WinFormsShims.DialogResult.Yes)
        {
            OpenRemotesDialogAndRefreshList(selectedRemoteName: null);
            return UserGitRemotes?.Count > 0;
        }

        return false;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormPushLoad(this, e);
    }

    private void WireControls()
    {
        Push.Click += PushClick;
        Pull.Click += PullClick;
        AddRemote.Click += AddRemoteClick;
        LoadSSHKey.Click += LoadSshKeyClick;
        ShowOptions.Click += ShowOptions_LinkClicked;
        PushToUrl.IsCheckedChanged += PushToUrlCheckedChanged;
        _NO_TRANSLATE_Remotes.SelectionChanged += RemotesUpdated;
        _NO_TRANSLATE_Remotes.Validated += RemotesValidated;
        NativeComboBoxInteraction.AddEnterHandler(_NO_TRANSLATE_Branch, _NO_TRANSLATE_Branch_Enter);
        _NO_TRANSLATE_Branch.SelectionChanged += _NO_TRANSLATE_Branch_SelectedIndexChanged;
        _NO_TRANSLATE_Branch.SelectionChanged += BranchSelectedValueChanged;
        TabControlTagBranch.SelectionChanged += TabControlTagBranch_Selected;
        ckForceWithLease.IsCheckedChanged += ForceWithLeaseCheckedChanged;
        ForcePushBranches.IsCheckedChanged += ForcePushBranchesCheckedChanged;
        ForcePushTags.IsCheckedChanged += ForceWithLeaseCheckedChanged;
        unselectAllToolStripMenuItem.Click += unselectAllToolStripMenuItem_Click;
        selectTrackedToolStripMenuItem.Click += selectTrackedToolStripMenuItem_Click;
        selectAllToolStripMenuItem.Click += selectAllToolStripMenuItem_Click;

        _NO_TRANSLATE_Branch.TextChanged += BranchSelectedValueChanged;

        // Avalonia's list renders individual rows as their containers are realized.
        BranchGrid.ItemTemplate = new FuncDataTemplate<DataRow>(
            (row, _) => row is null ? new TextBlock() : BranchGrid_DataBindingComplete(row),
            supportsRecycling: false);
        BranchGrid.AddColumns(LocalColumn, RemoteColumn, NewColumn, PushColumn, ForceColumn, DeleteColumn);

        // The header sits outside the list and must use the viewport width when a scrollbar takes space.
        BranchGrid.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) =>
        {
            if (BranchGrid.Scroll is { Viewport.Width: > 0 } scroll && PushColumn.GetVisualParent<Grid>() is Grid header)
            {
                header.Width = scroll.Viewport.Width;
            }
        });
        folderBrowserButton1.PathShowingControl = PushDestination;
        Push.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(TranslatedStrings.ButtonPush);
    }

    public void CheckForceWithLease()
    {
        ckForceWithLease.IsChecked = true;
    }

    private void OpenRemotesDialogAndRefreshList(string? selectedRemoteName)
    {
        if (!UICommands.StartRemotesDialog(this, selectedRemoteName))
        {
            return;
        }

        UserGitRemotes = [.. _remotesManager.LoadRemotes(loadDisabled: false)];
        _gitRefs = Module.GetRefs(RefsFilter.Heads | RefsFilter.Remotes);
        BindRemotesDropDown(selectedRemoteName);
    }

    private void PushClick(object? sender, EventArgs e)
    {
        bool success = PushChanges(this);

        DialogResult = success
            ? WinFormsShims.DialogResult.OK
            : WinFormsShims.DialogResult.None;
    }

    private void BindRemotesDropDown(string? selectedRemoteName)
    {
        _NO_TRANSLATE_Remotes.Items.Clear();
        foreach (ConfigFileRemote remote in UserGitRemotes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(remote.Name))
            {
                _NO_TRANSLATE_Remotes.Items.Add(remote.Name);
            }
        }

        selectedRemoteName ??= string.IsNullOrWhiteSpace(_currentBranchName)
            ? null
            : Module.GetSetting(string.Format(SettingKeyString.BranchRemote, _currentBranchName));

        // Git tracks config subsections by exact remote name.
        _currentBranchRemote = UserGitRemotes?.FirstOrDefault(remote => remote.Name == selectedRemoteName);
        string? selected = _currentBranchRemote?.Name
            ?? UserGitRemotes?.FirstOrDefault(remote => StringComparer.OrdinalIgnoreCase.Equals(remote.Name, "origin"))?.Name
            ?? UserGitRemotes?.FirstOrDefault()?.Name;

        // we couldn't find the default assigned remote for the selected branch
        // it is usually gets mapped via FormRemotes -> "default pull behavior" tab
        // so pick the default user remote
        _NO_TRANSLATE_Remotes.SelectedItem = selected;
        RemotesUpdated(this, EventArgs.Empty);
    }

    private bool IsBranchKnownToRemote(string? remote, string branch)
        => GetRemoteBranches(remote).Any(reference => reference.LocalName == branch)
            || _gitRefs.Any(reference => reference.IsHead && reference.Name == branch && reference.TrackingRemote == remote);

    private bool PushChanges(WinFormsShims.IWin32Window? owner)
    {
        PushRequest request = new(UICommands, Module);
        ErrorOccurred = false;
        bool pushToUrl = PushToUrl.IsChecked == true;
        string destination;
        string remote = string.Empty;

        if (pushToUrl)
        {
            destination = PushDestination.Text?.Trim() ?? string.Empty;

            // Cross-platform destinations also include native paths and Git's SCP-style URLs.
            if (destination.Length == 0
                || (!Path.IsPathRooted(destination)
                    && !Uri.IsWellFormedUriString(destination, UriKind.Absolute)
                    && !Regex.IsMatch(destination, @"^[^\s@]+@[^\s:]+:.+$", RegexOptions.None, RegexTimeout)))
            {
                MessageBoxes.Show(owner, _selectDestinationDirectory.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return false;
            }
        }
        else
        {
            /* PushToRemote.IsChecked */
            // Closing the Remotes manager can dispatch a repository notification.
            if (!CheckIfRemoteExist() || !OwnsPush(request) || _NO_TRANSLATE_Remotes.SelectedItem is not string selectedRemoteName)
            {
                ErrorOccurred = true;
                return false;
            }

            _selectedRemote = UserGitRemotes?.FirstOrDefault(item => item.Name == selectedRemoteName);
            if (_selectedRemote?.Name is null)
            {
                ErrorOccurred = true;
                return false;
            }

            request.Remote = _selectedRemote;
            destination = request.Remote.Name;
            remote = destination.Trim();
            StartPageant(destination);

            // The Windows agent can wait for authentication while Close all is pending.
            if (!OwnsPush(request))
            {
                return false;
            }
        }

        request.PullRequestUrl = request.Remote?.Url ?? _selectedRemote?.Url;
        object? pushTab = TabControlTagBranch.SelectedItem;
        string tag = TagComboBox.Text?.Trim() ?? string.Empty;
        if (pushTab == TagTab && tag.Length == 0)
        {
            MessageBoxes.Show(owner, _selectTag.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }

        // controls can be accessed only from UI thread
        string localBranch = _NO_TRANSLATE_Branch.Text?.Trim() ?? string.Empty;
        string remoteBranch = RemoteBranch.Text?.Trim() ?? string.Empty;
        int recursiveSubmodules = RecursiveSubmodules.SelectedIndex;
        bool replaceTrackingReference = ReplaceTrackingReference.IsChecked == true;
        bool createPullRequest = _createPullRequestCB.IsChecked == true;
        bool forcePushBranches = ForcePushBranches.IsChecked == true;
        ForcePushOptions forceOption = GetForcePushOption();
        GitPushAction[] multipleBranchActions = pushTab == BranchTab || pushTab == TagTab ? [] : GetMultipleBranchActions();
        if (pushTab == BranchTab
            && localBranch != AllRefs
            && (string.IsNullOrWhiteSpace(localBranch)
                || localBranch == DetachedHeadParser.DetachedBranch
                || string.IsNullOrWhiteSpace(remoteBranch)
                || remoteBranch == DetachedHeadParser.DetachedBranch))
        {
            MessageBoxes.Show(owner, _noCurrentBranch.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }

        // Extra check if the branch is already known to the remote, give a warning when not.
        // This is not possible when the remote is an URL, but this is ok since most users push to
        // known remotes anyway.
        // If the current branch is not the default push, and not known by the remote
        // (as far as we know since we are disconnected....)
        // Ask if this is really what the user wants
        if (!pushToUrl
            && pushTab == BranchTab
            && localBranch != AllRefs
            && !Module.IsBareRepository()
            && request.Remote is not null
            && remoteBranch != _remotesManager.GetDefaultPushRemote(request.Remote, localBranch)
            && !IsBranchKnownToRemote(request.Remote.Name, remoteBranch)
            && !MessageBoxes.ConfirmSuppressible(owner ?? this, _branchNewForRemote.Text, _pushCaption.Text, AppSettings.DontConfirmPushNewBranch))
        {
            return false;
        }

        bool? trackingChoice = pushToUrl ? false : ShouldUpdateTrackingReference();
        if (trackingChoice is null)
        {
            return false;
        }

        bool track = trackingChoice.Value;
        if (!ConfirmForcePush())
        {
            return false;
        }

        if (pushToUrl)
        {
            ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Remotes.AddAsMostRecentAsync(destination));

            // Saving recent remotes can yield to a close.
            if (!OwnsPush(request))
            {
                return false;
            }
        }

        AppSettings.RecursiveSubmodules.Value = Math.Max(recursiveSubmodules, 0);
        ArgumentString pushArguments;
        if (pushTab == BranchTab)
        {
            pushArguments = localBranch == AllRefs
                ? Commands.PushAll(destination, forceOption, track, recursiveSubmodules)
                : Commands.Push(destination, Module.FormatBranchName(localBranch), remoteBranch, forceOption, track, recursiveSubmodules);
        }
        else if (pushTab == TagTab)
        {
            bool pushAllTags = tag == AllRefs;
            pushArguments = Commands.PushTag(destination, pushAllTags ? string.Empty : tag, pushAllTags, forceOption);
        }
        else
        {
            // Push Multiple Branches Tab selected
            if (multipleBranchActions.Length == 0)
            {
                return false;
            }

            pushArguments = Commands.PushMultiple(destination, multipleBranchActions);
        }

        // A before-push script can close the dialog or change its repository.
        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforePush, this);
        if (!success || !OwnsPush(request))
        {
            return false;
        }

        _selectedBranch = localBranch;
        _selectedRemoteBranchName = remoteBranch;
        _candidateForRebasingMergeCommit = !pushToUrl && localBranch != AllRefs && pushTab == BranchTab;

        using FormRemoteProcess form = new(request.Commands, pushArguments)
        {
            Remote = remote,
            Text = string.Format(_pushToCaption.Text, destination),
            HandleOnExitCallback = (ref bool isError, FormProcess process) => HandlePushOnExit(ref isError, process, request),
        };
        form.ShowDialog(owner);
        ErrorOccurred = form.ErrorOccurred();

        // Invalidate the cached git config so that tracking info written by git (e.g. via --set-upstream) is picked up on the next refresh.
        request.Commands.Module.InvalidateGitSettings();

        // Close all can arrive while the remote process runs.
        if (!OwnsPush(request))
        {
            return !ErrorOccurred;
        }

        if (!Module.InTheMiddleOfAction() && !ErrorOccurred)
        {
            ScriptsRunner.RunEventScripts(ScriptEvent.AfterPush, this);

            // An after-push script can close the dialog or change its repository.
            if (createPullRequest && OwnsPush(request))
            {
                if (PluginRegistry.TryGetGitHosterForModule(Module) is not null)
                {
                    UICommands.StartCreatePullRequest(owner);
                }
                else
                {
                    TryOpenAzureDevOpsPullRequestInBrowser(request.PullRequestUrl);
                }
            }

            return true;
        }

        return false;

        GitPushAction[] GetMultipleBranchActions()
        {
            List<GitPushAction> pushActions = [];
            foreach (DataRow row in _branchTable?.Rows.Cast<DataRow>() ?? [])
            {
                bool push = Convert.ToBoolean(row[PushColumnName]);
                bool force = Convert.ToBoolean(row[ForceColumnName]);
                bool delete = Convert.ToBoolean(row[DeleteColumnName]);
                string? sourceBranch = row[LocalColumnName].ToString();
                string? destinationBranch = row[RemoteColumnName].ToString();
                if (string.IsNullOrWhiteSpace(destinationBranch))
                {
                    destinationBranch = sourceBranch;
                }

                if (string.IsNullOrWhiteSpace(destinationBranch))
                {
                    continue;
                }

                if ((push || force) && !string.IsNullOrWhiteSpace(sourceBranch))
                {
                    pushActions.Add(new GitPushAction(sourceBranch, destinationBranch, force));
                }
                else if (delete)
                {
                    pushActions.Add(GitPushAction.DeleteRemoteBranch(destinationBranch));
                }
            }

            return [.. pushActions];
        }

        bool ConfirmForcePush()
        {
            if (!forcePushBranches)
            {
                return true;
            }

            WinFormsShims.DialogResult choice = MessageBoxes.Show(
                owner,
                _useForceWithLeaseInstead.Text,
                "Question",
                WinFormsShims.MessageBoxButtons.YesNoCancel,
                WinFormsShims.MessageBoxIcon.Question,
                WinFormsShims.MessageBoxDefaultButton.Button1);
            if (choice == WinFormsShims.DialogResult.Yes)
            {
                ForcePushBranches.IsChecked = false;
                ckForceWithLease.IsChecked = true;
                forceOption = pushTab == TagTab ? ForcePushOptions.Force : ForcePushOptions.ForceWithLease;
            }

            return choice != WinFormsShims.DialogResult.Cancel;
        }

        bool? ShouldUpdateTrackingReference()
        {
            bool track = replaceTrackingReference;
            if (track || localBranch == AllRefs || string.IsNullOrWhiteSpace(remoteBranch) || request.Remote is null)
            {
                return track;
            }

            IGitRef? selectedLocalBranch = _gitRefs.FirstOrDefault(branch => branch.IsHead && branch.Name == localBranch);
            track = selectedLocalBranch is not null
                && string.IsNullOrEmpty(selectedLocalBranch.TrackingRemote)
                && !(UserGitRemotes?.Any(remote => localBranch.StartsWith(remote.Name + "/", StringComparison.OrdinalIgnoreCase)) ?? false);
            if (string.Equals(Module.GetEffectiveSetting("branch.autosetupmerge"), "false", StringComparison.OrdinalIgnoreCase))
            {
                track = false;
            }

            if (!track || AppSettings.DontConfirmAddTrackingRef)
            {
                return track;
            }

            WinFormsShims.DialogResult result = MessageBoxes.Show(
                owner,
                string.Format(_updateTrackingReference.Text, selectedLocalBranch!.Name, remoteBranch),
                _pushCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNoCancel,
                WinFormsShims.MessageBoxIcon.Question,
                WinFormsShims.MessageBoxDefaultButton.Button1);
            return result switch
            {
                WinFormsShims.DialogResult.Yes => true,
                WinFormsShims.DialogResult.No => false,
                _ => null,
            };
        }
    }

    private bool OwnsPush(PushRequest request)
        => HasRepositoryContext(request.Commands, request.Module);

    private ForcePushOptions GetForcePushOption()
    {
        /* tags cannot be pushed using --force-with-lease */
        if (ForcePushBranches.IsChecked == true
            || (TabControlTagBranch.SelectedItem == TagTab && ForcePushTags.IsChecked == true))
        {
            return ForcePushOptions.Force;
        }

        return ckForceWithLease.IsChecked == true
            ? ForcePushOptions.ForceWithLease
            : ForcePushOptions.DoNotForce;
    }

    private bool IsRebasingMergeCommit(ConfigFileRemote? remote)
    {
        if (AppSettings.DefaultPullAction != GitPullAction.Rebase
            || !_candidateForRebasingMergeCommit
            || _selectedBranch != _currentBranchName
            || remote != _currentBranchRemote
            || string.IsNullOrWhiteSpace(remote?.Name))
        {
            return false;
        }

        return Module.ExistsMergeCommit($"{remote.Name}/{_selectedRemoteBranchName}", _selectedBranch);
    }

    private bool HandlePushOnExit(ref bool isError, FormProcess form, PushRequest request)
    {
        // there is no way to pull to not current branch
        // auto pull from URL not supported. See https://github.com/gitextensions/gitextensions/issues/1887
        if (!isError
            || _selectedBranch != _currentBranchName
            || request.Remote?.Name is null
            || !OwnsPush(request)
            || string.IsNullOrWhiteSpace(_currentBranchName))
        {
            return false;
        }

        // if push was rejected, offer force push and for current branch also pull/merge
        // Note that the Git output contains color codes etc too
        Regex rejected = new(
            $"! \\[rejected\\]\\s*((?<currBranch>{Regex.Escape(_currentBranchName)})|.*) -> ",
            RegexOptions.None,
            RegexTimeout);
        Match match = rejected.Match(form.GetOutputString());
        if (!match.Success || Module.IsBareRepository())
        {
            return false;
        }

        (GitPullAction pullAction, bool forcePush) = AskForAutoPullOnPushRejectedAction(form, match.Groups["currBranch"].Success);

        if (forcePush)
        {
            // Note that WSL may add other arguments prior to the actual command so "push" may not be first.
            string arguments = form.ProcessArguments ?? string.Empty;
            if (!arguments.Contains("--force-with-lease", StringComparison.Ordinal))
            {
                int position = arguments.IndexOf("push ", StringComparison.Ordinal);
                if (position < 0)
                {
                    return false;
                }

                form.ProcessArguments = arguments.Insert(position + "push ".Length, "--force-with-lease ");
            }

            form.Retry();
            return true;
        }

        if (pullAction == GitPullAction.Default)
        {
            pullAction = AppSettings.DefaultPullAction;
        }

        if (pullAction == GitPullAction.None)
        {
            return false;
        }

        if (pullAction is not (GitPullAction.Merge or GitPullAction.Rebase))
        {
            MessageBoxes.ShowError(form, "Automatical pull can only be performed, when the default pull action is either set to Merge or Rebase.");
            return false;
        }

        if (IsRebasingMergeCommit(request.Remote))
        {
            MessageBoxes.ShowError(
                form,
                "Can not perform automatical pull, when the pull action is set to Rebase "
                + "and one of the commits that are about to be rebased is a merge commit.");
            return false;
        }

        request.Commands.StartPullDialogAndPullImmediately(
            out bool pullCompleted,
            form,
            _selectedRemoteBranchName,
            request.Remote.Name,
            pullAction);

        // The automatic pull runs scripts that can close the originating push.
        if (!pullCompleted || !OwnsPush(request))
        {
            return false;
        }

        form.Retry();
        return true;
    }

    private (GitPullAction PullAction, bool ForcePush) AskForAutoPullOnPushRejectedAction(
        WinFormsShims.IWin32Window owner,
        bool allOptions)
    {
        GitPullAction? pullAction = AppSettings.AutoPullOnPushRejectedAction;
        if (pullAction is not null)
        {
            return (pullAction.Value, false);
        }

        string defaultAction = AppSettings.DefaultPullAction.Value switch
        {
            GitPullAction.Fetch or GitPullAction.FetchAll or GitPullAction.FetchPruneAll => _pullActionFetch.Text,
            GitPullAction.Merge => _pullActionMerge.Text,
            GitPullAction.Rebase => _pullActionRebase.Text,
            _ => _pullActionNone.Text,
        };
        TaskDialogPage page = new()
        {
            Text = allOptions ? _pullRepositoryMergeInstruction.Text : _pullRepositoryForceInstruction.Text,
            Heading = allOptions ? _pullRepositoryMainMergeInstruction.Text : _pullRepositoryMainForceInstruction.Text,
            Caption = string.Format(_pullRepositoryCaption.Text, _NO_TRANSLATE_Remotes.SelectedItem as string ?? string.Empty),
            Icon = TaskDialogIcon.Error,
            Verification = new TaskDialogVerificationCheckBox { Text = TranslatedStrings.DontShowAgain },
            AllowCancel = true,
            SizeToContent = true,
        };
        page.Buttons.Add(TaskDialogButton.Cancel);
        TaskDialogCommandLinkButton pullDefault = new(string.Format(_pullDefaultButton.Text, defaultAction));
        TaskDialogCommandLinkButton pullRebase = new(_pullRebaseButton.Text);
        TaskDialogCommandLinkButton pullMerge = new(_pullMergeButton.Text);
        TaskDialogCommandLinkButton pushForce = new(_pushForceButton.Text);
        if (allOptions)
        {
            page.Buttons.Add(pullDefault);
            page.Buttons.Add(pullRebase);
            page.Buttons.Add(pullMerge);
        }

        page.Buttons.Add(pushForce);
        TaskDialogButton result = TaskDialog.ShowDialog(owner, page);
        bool forcePush = result == pushForce;
        pullAction = result == pullDefault
            ? GitPullAction.Default
            : result == pullRebase
                ? GitPullAction.Rebase
                : result == pullMerge
                    ? GitPullAction.Merge
                    : GitPullAction.None;
        if (page.Verification.Checked && !forcePush)
        {
            AppSettings.AutoPullOnPushRejectedAction.Value = pullAction;
        }

        return (pullAction.Value, forcePush);
    }

    private void _NO_TRANSLATE_Branch_Enter(object sender, EventArgs e)
    {
        if (_NO_TRANSLATE_Branch.Items.Count != 0)
        {
            return;
        }

        // Trick to load items while interacting with dropdown
        // while keeping same behavior as if the items
        // were already loaded
        string currentBranch = _NO_TRANSLATE_Branch.Text ?? string.Empty;

        // Fill dropdown with all local branches
        // (using `.Clear()` would close the dropdown when user opened it)
        UpdateBranchDropDown(clear: false);

        // and re-select the corresponding branch in the new items added
        _NO_TRANSLATE_Branch.Text = currentBranch;
    }

    private void UpdateBranchDropDown(bool clear = true)
    {
        string selected = _NO_TRANSLATE_Branch.Text?.Trim() ?? string.Empty;
        if (clear)
        {
            _NO_TRANSLATE_Branch.Items.Clear();
        }

        _NO_TRANSLATE_Branch.Items.Add(AllRefs);
        _NO_TRANSLATE_Branch.Items.Add(HeadText);
        foreach (string branch in GetLocalBranches().Select(reference => reference.Name).OrderBy(name => name))
        {
            _NO_TRANSLATE_Branch.Items.Add(branch);
        }

        _NO_TRANSLATE_Branch.SelectedItem = _NO_TRANSLATE_Branch.Items.OfType<string>().FirstOrDefault(item => item == selected);
        _NO_TRANSLATE_Branch.Text = selected;
    }

    private IEnumerable<IGitRef> GetLocalBranches() => _gitRefs.Where(reference => reference.IsHead);

    private IEnumerable<IGitRef> GetRemoteBranches(string? remoteName)
        => GetRemoteBranches(remoteName, _gitRefs);

    private static IEnumerable<IGitRef> GetRemoteBranches(string? remoteName, IEnumerable<IGitRef> references)
    {
        if (string.IsNullOrEmpty(remoteName))
        {
            return [];
        }

        // Git's parsed short remote field ends at its first slash. Use the selected full ref prefix.
        string remoteRefPrefix = $"{GitRefName.RefsRemotesPrefix}{remoteName}/";
        return references.Where(reference => reference.IsRemote
                && reference.CompleteName.StartsWith(remoteRefPrefix, StringComparison.Ordinal))
            .Select(reference => reference.Remote == remoteName
                ? reference
                : new GitRef(reference.Module, reference.ObjectId, reference.CompleteName, remoteName));
    }

    private void PullClick(object? sender, EventArgs e)
        => UICommands.StartPullDialog(this);

    private void UpdateRemoteBranchDropDown()
    {
        string previous = RemoteBranch.Text?.Trim() ?? string.Empty;
        RemoteBranch.Items.Clear();
        string localBranch = _NO_TRANSLATE_Branch.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(localBranch) && !DetachedHeadParser.IsDetachedHead(localBranch) && localBranch != HeadText && localBranch != AllRefs)
        {
            RemoteBranch.Items.Add(localBranch);
        }

        if (_selectedRemote is not null)
        {
            foreach (string branch in GetRemoteBranches(_selectedRemote.Name).Select(reference => reference.LocalName).Where(name => name != localBranch).OrderBy(name => name))
            {
                RemoteBranch.Items.Add(branch);
            }
        }

        // Set text again as workaround for appearing focused after setting DropDownWidth
        RemoteBranch.Text = previous;
    }

    private void BranchSelectedValueChanged(object? sender, EventArgs e)
    {
        string localBranch = _NO_TRANSLATE_Branch.Text?.Trim() ?? string.Empty;
        RemoteBranch.IsEnabled = localBranch != AllRefs;
        if (localBranch == AllRefs)
        {
            RemoteBranch.Text = string.Empty;
            return;
        }

        if (localBranch != HeadText)
        {
            // Handle case where current branch is selected but SelectedItem is still null
            // because refs are lazy loaded until user interact with the control
            // (to improve performance on repos with a lot of local branches)
            IGitRef? selectedBranch = _gitRefs.FirstOrDefault(reference => reference.IsHead && reference.Name == localBranch);
            if (PushToRemote.IsChecked == true && selectedBranch is not null && _selectedRemote is not null)
            {
                string? defaultRemoteBranch = _remotesManager.GetDefaultPushRemote(_selectedRemote, selectedBranch.Name);
                if (!string.IsNullOrEmpty(defaultRemoteBranch))
                {
                    RemoteBranch.Text = defaultRemoteBranch;
                    return;
                }

                if (selectedBranch.TrackingRemote == _selectedRemote.Name
                    && !string.IsNullOrEmpty(selectedBranch.MergeWith))
                {
                    RemoteBranch.Text = selectedBranch.MergeWith;
                    return;
                }
            }

            RemoteBranch.Text = $"{_selectedRemote?.Prefix}{localBranch}";
        }
    }

    private void FormPushLoad(object sender, EventArgs e)
    {
        Title = $"{_pushCaption.Text} ({Module.WorkingDir})";
        _createPullRequestCB.IsEnabled = PluginRegistry.TryGetGitHosterForModule(Module) is not null
            || HasAzureDevOpsRemote();
        _NO_TRANSLATE_Remotes.Focus();
    }

    private void AddRemoteClick(object? sender, EventArgs e)
        => OpenRemotesDialogAndRefreshList(_selectedRemote?.Name);

    private void PushToUrlCheckedChanged(object? sender, EventArgs e)
    {
        bool pushToUrl = PushToUrl.IsChecked == true;
        bool moveFocusToSelectedOption = pushToUrl && _NO_TRANSLATE_Remotes.IsKeyboardFocusWithin;
        PushDestination.IsEnabled = pushToUrl;
        folderBrowserButton1.IsEnabled = pushToUrl;
        _NO_TRANSLATE_Remotes.IsEnabled = !pushToUrl;
        AddRemote.IsEnabled = !pushToUrl;
        if (pushToUrl)
        {
            string previous = PushDestination.Text ?? string.Empty;
            IList<Repository> history = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync);
            PushDestination.ItemsSource = history.Select(repository => repository.Path).ToList();
            PushDestination.Text = previous;
            BranchSelectedValueChanged(this, EventArgs.Empty);
            if (moveFocusToSelectedOption)
            {
                PushToUrl.Focus(NavigationMethod.Tab);
            }
        }
        else
        {
            RemotesUpdated(sender, e);
        }
    }

    private void ApplySourceAutoSize()
    {
        WinFormsAutoSizeContentControl.Attach(PushToRemote, 25, 19);
        WinFormsAutoSizeContentControl.Attach(PushToUrl, 25, 19);
        WinFormsAutoSizeContentControl.Attach(labelFrom, 7, 15);
        WinFormsAutoSizeContentControl.Attach(labelTo, 7, 15);
        WinFormsAutoSizeContentControl.Attach(ShowOptions, 7, 15);
        WinFormsAutoSizeContentControl.Attach(label1, 7, 15);
        WinFormsAutoSizeContentControl.Attach(label2, 7, 15);
        WinFormsAutoSizeContentControl.Attach(ckForceWithLease, 25, 19);
        WinFormsAutoSizeContentControl.Attach(ForcePushBranches, 25, 19);
        WinFormsAutoSizeContentControl.Attach(ReplaceTrackingReference, 25, 19);
        WinFormsAutoSizeContentControl.Attach(_createPullRequestCB, 25, 19);
        WinFormsAutoSizeContentControl.Attach(ForcePushTags, 25, 19);
    }

    private void RemotesUpdated(object? sender, EventArgs e)
    {
        string? selectedName = _NO_TRANSLATE_Remotes.SelectedItem as string;
        _selectedRemote = UserGitRemotes?.FirstOrDefault(remote => remote.Name == selectedName);
        EnableLoadSshButton();
        if (_selectedRemote is null)
        {
            return;
        }

        // update the text box of the Remote Url combobox to show the URL of selected remote
        PushDestination.Text = string.IsNullOrEmpty(_selectedRemote.PushUrl) ? _selectedRemote.Url : _selectedRemote.PushUrl;

        if (string.IsNullOrEmpty(_NO_TRANSLATE_Branch.Text))
        {
            // Doing this makes it pretty easy to accidentally create a branch on the remote.
            // But leaving it blank is rejected instead of pushing all branches.
            // Solution: when pushing a branch that doesn't exist on the remote, ask what to do
            Validates.NotNull(_currentBranchName);
            Validates.NotNull(_selectedRemote.Name);
            GitRef currentBranch = new(Module, default, _currentBranchName, _selectedRemote.Name);
            _NO_TRANSLATE_Branch.Items.Add(currentBranch);
            _NO_TRANSLATE_Branch.SelectedItem = currentBranch;
        }

        UpdateRemoteBranchDropDown();
        BranchSelectedValueChanged(this, EventArgs.Empty);
        if (TabControlTagBranch.SelectedItem == MultipleBranchTab)
        {
            UpdateMultiBranchView();
        }
    }

    private void EnableLoadSshButton()
    {
        LoadSSHKey.IsVisible = PuttyTools.Available
            && !string.IsNullOrWhiteSpace(_selectedRemote?.PuttySshKey);
    }

    private void LoadSshKeyClick(object sender, EventArgs e)
    {
        StartPageant(_selectedRemote?.Name);
    }

    private void StartPageant(string? remote)
    {
        if (PuttyTools.IsPlink)
        {
            PuttyHelpers.StartPageantIfConfigured(() => Module.GetPuttyKeyFileForRemote(remote));
        }
    }

    private void RemotesValidated(object sender, EventArgs e)
    {
        EnableLoadSshButton();
    }

    private void FillTagDropDown()
    {
        string selected = TagComboBox.Text ?? string.Empty;
        TagComboBox.Items.Clear();
        TagComboBox.Items.Add(AllRefs);

        // var tags = Module.GetTagHeads(Module.GetTagHeadsOption.OrderByCommitDateDescending); // comment out to sort by commit date
        foreach (string tag in Module.GetRefs(RefsFilter.Tags).Select(reference => reference.Name))
        {
            TagComboBox.Items.Add(tag);
        }

        TagComboBox.Text = selected;
    }

    private void ForcePushBranchesCheckedChanged(object? sender, EventArgs e)
    {
        if (_updatingForceOptions || ForcePushBranches.IsChecked != true)
        {
            return;
        }

        _updatingForceOptions = true;
        ckForceWithLease.IsChecked = false;
        ForcePushTags.IsChecked = false;
        _updatingForceOptions = false;
    }

    #region Multi-Branch Methods

    private DataTable? _branchTable;

    /// <summary>
    ///  Filters the branch view by a literal substring of either branch name.
    /// </summary>
    private static void ApplyBranchFilter(DataView branches, string filter)
    {
        if (filter.Length == 0)
        {
            branches.RowFilter = string.Empty;
            return;
        }

        string literal = string.Concat(filter.Select(character => character switch
        {
            '\'' => "''",
            '[' or ']' or '*' or '%' => $"[{character}]",
            _ => character.ToString()
        }));

        branches.RowFilter = $"{LocalColumnName} LIKE '%{literal}%' OR {RemoteColumnName} LIKE '%{literal}%'";
    }

    private void UpdateBranchFilter()
    {
        if (_branchTable is not null)
        {
            DataView branches = _branchTable.DefaultView;
            ApplyBranchFilter(branches, txtBranchFilter.Text ?? string.Empty);

            // The Avalonia item template consumes the original DataRows from the filtered view.
            BranchGrid.ItemsSource = branches.Cast<DataRowView>().Select(branch => branch.Row).ToArray();
        }
    }

    private void UpdateMultiBranchView()
    {
        BranchGrid.ItemsSource = null;
        _branchTable?.Dispose();
        _branchTable = new DataTable();
        _branchTable.Columns.Add(LocalColumnName, typeof(string));
        _branchTable.Columns.Add(RemoteColumnName, typeof(string));
        _branchTable.Columns.Add(AheadColumnName, typeof(string));
        _branchTable.Columns.Add(PushColumnName, typeof(bool));
        _branchTable.Columns.Add(ForceColumnName, typeof(bool));
        _branchTable.Columns.Add(DeleteColumnName, typeof(bool));
        _branchTable.ColumnChanged += BranchTable_ColumnChanged;
        UpdateBranchFilter();
        if (_selectedRemote?.Name is null)
        {
            return;
        }

        LoadMultiBranchViewData(_selectedRemote.Name);
    }

    private void LoadMultiBranchViewData(string remote)
    {
        using (WaitCursorScope.Enter())
        {
            IReadOnlyList<IGitRef> remoteHeads;

            if (DetailedSettings.GetRemoteBranchesDirectlyFromRemote.ValueOrDefault(Module.GetEffectiveSettings()))
            {
                StartPageant(remote);

                FormRemoteProcess formProcess = new(UICommands, $"ls-remote --heads \"{remote}\"")
                {
                    Remote = remote
                };

                using (formProcess)
                {
                    formProcess.ShowDialog(this);

                    if (formProcess.ErrorOccurred())
                    {
                        return;
                    }

                    string refList = CleanCommandOutput(formProcess.GetOutputString());

                    remoteHeads = Module.ParseRefs(refList);
                }
            }
            else
            {
                // use remote branches from git's local database if there were problems with receiving branches from the remote server
                remoteHeads = [.. GetRemoteBranches(remote, Module.GetRemoteBranches())];
            }

            ProcessHeads(remoteHeads);
        }

        return;

        string CleanCommandOutput(string processOutput)
        {
            // Command output consists of lines of format:
            //
            //     <SHA1> \t <full-ref>
            //
            // Such as:
            //
            //     fa77791d780a01a06d1f7d4ccad4ef93ed0ae2fd\trefs/heads/branchName

            int firstTabIdx = processOutput.IndexOf('\t');

            return firstTabIdx == 40
                ? processOutput
                : firstTabIdx > 40
                    ? processOutput[(firstTabIdx - 40)..]
                    : string.Empty;
        }

        void ProcessHeads(IReadOnlyList<IGitRef> remoteHeads)
        {
            List<IGitRef> localHeads = [.. GetLocalBranches()];
            Dictionary<string, IGitRef> remoteBranches = remoteHeads.ToDictionary(h => h.LocalName, h => h);

            Validates.NotNull(_branchTable);
            _branchTable.BeginLoadData();
            AheadBehindDataProvider aheadBehindDataProvider = new(() => Module.GitExecutable);
            IReadOnlyDictionary<string, AheadBehindData>? aheadBehindData = aheadBehindDataProvider.GetData();

            // Add all the local branches.
            foreach (IGitRef head in localHeads)
            {
                string remoteName = head.Remote == remote
                    ? head.MergeWith ?? head.LocalName
                    : string.Empty;
                bool isKnownAtRemote = remoteBranches.TryGetValue(head.Name, out IGitRef? remoteBranch);
                DataRow row = _branchTable.NewRow();

                // Check if aheadBehind is relevant for this branch
                AheadBehindData aheadBehind = default;
                bool isAheadRemote = aheadBehindData?.TryGetValue(head.Name, out aheadBehind) is true
                                     && GitRefName.GetRemoteName(aheadBehind.RemoteRef) == remote;

                row[ForceColumnName] = false;
                row[DeleteColumnName] = false;
                row[LocalColumnName] = head.Name;
                row[RemoteColumnName] = isAheadRemote
                    ? GitRefName.GetRemoteBranch(aheadBehind.RemoteRef)
                    : remoteName;

                row[AheadColumnName] = isAheadRemote
                    ? aheadBehindData![head.Name].ToDisplay()
                    : !isKnownAtRemote
                    ? string.Empty
                    : head.ObjectId == remoteBranch!.ObjectId
                    ? "="
                    : "<>";
                row[PushColumnName] = false;
                _branchTable.Rows.Add(row);
            }

            // Offer to delete all the left over remote branches.
            foreach (IGitRef remoteHead in remoteHeads)
            {
                if (localHeads.All(h => h.Name != remoteHead.LocalName))
                {
                    DataRow row = _branchTable.NewRow();

                    row[LocalColumnName] = null;
                    row[RemoteColumnName] = remoteHead.LocalName;
                    row[AheadColumnName] = string.Empty;
                    row[PushColumnName] = false;
                    row[ForceColumnName] = false;
                    row[DeleteColumnName] = false;

                    _branchTable.Rows.Add(row);
                }
            }

            _branchTable.EndLoadData();

            UpdateBranchFilter();
            BranchGrid.IsEnabled = true;
        }
    }

    private void BranchTable_ColumnChanged(object? sender, DataColumnChangeEventArgs e)
    {
        switch (e.Column!.ColumnName)
        {
            case PushColumnName:
                {
                    if ((bool)e.ProposedValue!)
                    {
                        e.Row[ForceColumnName] = false;
                        e.Row[DeleteColumnName] = false;
                    }

                    break;
                }

            case ForceColumnName:
                {
                    if ((bool)e.ProposedValue!)
                    {
                        e.Row[PushColumnName] = false;
                        e.Row[DeleteColumnName] = false;
                    }

                    break;
                }

            case DeleteColumnName:
                {
                    if ((bool)e.ProposedValue!)
                    {
                        e.Row[PushColumnName] = false;
                        e.Row[ForceColumnName] = false;
                    }

                    break;
                }
        }

        // Avalonia may have no realized container for a data row yet.
        if (BranchGrid.ContainerFromItem(e.Row) is Control container)
        {
            foreach (CheckBox checkBox in container.GetVisualDescendants().OfType<CheckBox>())
            {
                if (checkBox.Tag is string column)
                {
                    checkBox.IsChecked = e.Row.Field<bool>(column);
                }
            }
        }
    }

    private void TabControlTagBranch_Selected(object? sender, EventArgs e)
    {
        if (e is SelectionChangedEventArgs selectionChanged
            && selectionChanged.Source != TabControlTagBranch)
        {
            return;
        }

        if (TabControlTagBranch.SelectedItem == MultipleBranchTab)
        {
            UpdateMultiBranchView();
            txtBranchFilter.Focus();
        }
        else if (TabControlTagBranch.SelectedItem == TagTab)
        {
            FillTagDropDown();

            // WinForms activates the Checked binding when the hidden tag page becomes
            // current. Keep that lazy synchronization instead of mutating a hidden option.
            ForcePushTags.IsChecked = ckForceWithLease.IsChecked;
        }
        else
        {
            UpdateBranchDropDown();
            UpdateRemoteBranchDropDown();
            BranchSelectedValueChanged(this, EventArgs.Empty);
        }
    }

    private void BranchGrid_CurrentCellDirtyStateChanged(object? sender, RoutedEventArgs e)
    {
        // Push grid checkbox changes immediately into the underlying data table.
        if (sender is CheckBox { Tag: string column, DataContext: DataRow row } checkBox
            && row.Field<bool>(column) != checkBox.IsChecked)
        {
            row[column] = checkBox.IsChecked == true;
        }
    }

    private Control BranchGrid_DataBindingComplete(DataRow row)
    {
        // The native row template shares the header-sized columns while both branch columns fill the remaining width.
        Grid grid = new() { DataContext = row };
        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        foreach (ColumnHeader header in BranchGrid.Columns.Skip(2))
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = header.Name });
        }

        bool remoteOnly = row.IsNull(LocalColumnName);
        TextBox local = new() { Text = row.Field<string>(LocalColumnName) ?? string.Empty, BorderThickness = new Thickness(0), IsReadOnly = remoteOnly };
        TextBox remote = new() { Text = row.Field<string>(RemoteColumnName), BorderThickness = new Thickness(0) };
        TextBlock ahead = new()
        {
            Text = row.Field<string>(AheadColumnName),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(remote, 1);
        Grid.SetColumn(ahead, 2);
        grid.Children.Add(local);
        grid.Children.Add(remote);
        grid.Children.Add(ahead);

        // A read-only Avalonia editor can report its initial empty text after the template is attached.
        if (!remoteOnly)
        {
            local.TextChanged += (_, _) => row[LocalColumnName] = local.Text ?? string.Empty;
        }

        remote.TextChanged += (_, _) => row[RemoteColumnName] = remote.Text ?? string.Empty;

        AddCheckBox(3, PushColumnName, !remoteOnly);
        AddCheckBox(4, ForceColumnName, !remoteOnly);
        AddCheckBox(5, DeleteColumnName, enabled: true);

        // The item template draws cell edges independently of the action controls, including hidden ones.
        for (int column = 0; column < grid.ColumnDefinitions.Count; column++)
        {
            Border separator = new()
            {
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("GitExtensionsKnownColorControlDarkBrush"),
                BorderThickness = new Thickness(column == 0 ? 1 : 0, 0, 1, 0),
                IsHitTestVisible = false,
            };
            Grid.SetColumn(separator, column);
            grid.Children.Add(separator);
        }

        return new Border
        {
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("GitExtensionsKnownColorControlDarkBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid,
        };

        void AddCheckBox(int column, string name, bool enabled)
        {
            CheckBox checkBox = new()
            {
                Tag = name,
                IsChecked = row.Field<bool>(name),
                IsEnabled = enabled,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            Grid.SetColumn(checkBox, column);
            BranchGrid_CellPainting(row, checkBox, column);
            checkBox.IsCheckedChanged += BranchGrid_CurrentCellDirtyStateChanged;
            grid.Children.Add(checkBox);
        }
    }

    private static void BranchGrid_CellPainting(DataRow row, CheckBox checkBox, int column)
    {
        // Avalonia draws each action as a control, so the empty cell has no glyph to paint.
        if ((column == 3 || column == 4) && row.IsNull(LocalColumnName))
        {
            checkBox.IsVisible = false;
        }
    }

    #endregion

    private void ShowOptions_LinkClicked(object sender, EventArgs e)
    {
        PushOptionsPanel.IsVisible = true;
        ShowOptions.IsVisible = false;
        SetFormSizeToFitAllItems();
    }

    private void SetFormSizeToFitAllItems()
    {
        if (Height < MinHeight + 50)
        {
            Height = MinHeight + 50;
        }
    }

    private void _NO_TRANSLATE_Branch_SelectedIndexChanged(object sender, EventArgs e)
    {
        RemoteBranch.IsEnabled = (_NO_TRANSLATE_Branch.Text?.Trim() ?? string.Empty) != AllRefs;
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        // Avalonia releases controls when the window closes.
        BranchGrid.ItemsSource = null;
        _branchTable?.Dispose();
        _branchTable = null;
        base.OnClosed(e);
    }

    private void ForceWithLeaseCheckedChanged(object? sender, EventArgs e)
    {
        if (_updatingForceOptions)
        {
            return;
        }

        _updatingForceOptions = true;
        if (ReferenceEquals(sender, ForcePushTags))
        {
            // Avalonia's two checkboxes synchronize through their native change events.
            ckForceWithLease.IsChecked = ForcePushTags.IsChecked;
        }

        if (ckForceWithLease.IsChecked == true)
        {
            ForcePushBranches.IsChecked = false;
        }

        if (TabControlTagBranch.SelectedItem == TagTab)
        {
            ForcePushTags.IsChecked = ckForceWithLease.IsChecked;
        }

        _updatingForceOptions = false;
    }

    private void BranchGrid_ColumnHeaderMouseClick(object? sender, PointerReleasedEventArgs e)
    {
        // The native header supplies the pointer position to the attached menu.
        if (sender is ColumnHeader column && column.DisplayIndex == _pushColumnIndex && e.InitialPressMouseButton == MouseButton.Left)
        {
            menuPushSelection.Open(column);
            e.Handled = true;
        }
    }

    private void unselectAllToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetBranchesPushCheckboxesState(_ => false);
    }

    private void selectAllToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetBranchesPushCheckboxesState(_ => true);
    }

    private void selectTrackedToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetBranchesPushCheckboxesState(row =>
            {
                // Check if the branch is tracked (i.e. not new)
                return !string.IsNullOrEmpty(row.Field<string>(LocalColumnName)) &&
                       !string.IsNullOrEmpty(row.Field<string>(RemoteColumnName));
            });
    }

    private void SetBranchesPushCheckboxesState(Func<DataRow, bool> willPush)
    {
        // Necessary to end the edit mode of the Cell.
        // Avalonia's action controls commit each change before a bulk action runs.
        foreach (DataRow row in BranchGrid.Items.OfType<DataRow>())
        {
            // The local source is required for Push. Only the explicit Delete cell may remove a remote-only branch.
            if (!string.IsNullOrWhiteSpace(row.Field<string>(LocalColumnName)))
            {
                row[PushColumnName] = willPush(row);
            }
        }
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);

        translation.AddTranslationItem(nameof(FormPush), nameof(LocalColumn), "HeaderText", "Local Branch");
        translation.AddTranslationItem(nameof(FormPush), nameof(RemoteColumn), "HeaderText", "Remote Branch");
        translation.AddTranslationItem(nameof(FormPush), nameof(NewColumn), "HeaderText", "Ahead/Behind");
        translation.AddTranslationItem(nameof(FormPush), nameof(PushColumn), "HeaderText", "Push");
        translation.AddTranslationItem(nameof(FormPush), nameof(ForceColumn), "HeaderText", "Force");
        translation.AddTranslationItem(nameof(FormPush), nameof(DeleteColumn), "HeaderText", "Delete Remote Branch");
        translation.AddTranslationItem(nameof(FormPush), nameof(RecursiveSubmodules), "Item0", "None");
        translation.AddTranslationItem(nameof(FormPush), nameof(RecursiveSubmodules), "Item1", "Check");
        translation.AddTranslationItem(nameof(FormPush), nameof(RecursiveSubmodules), "Item2", "On-demand");
        translation.AddTranslationItem(nameof(FormPush), nameof(folderBrowserButton1), "Text", "Bro&wse...");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        Push.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(TranslatedStrings.ButtonPush);
        int selectedIndex = RecursiveSubmodules.SelectedIndex;
        string[] items = ["None", "Check", "On-demand"];
        for (int index = 0; index < items.Length; index++)
        {
            RecursiveSubmodules.Items[index] = translation.TranslateItem(nameof(FormPush), nameof(RecursiveSubmodules), $"Item{index}", () => items[index]) ?? items[index];
        }

        RecursiveSubmodules.SelectedIndex = selectedIndex;
        TranslateHeader(translation, nameof(LocalColumn), LocalColumn, "Local Branch");
        TranslateHeader(translation, nameof(RemoteColumn), RemoteColumn, "Remote Branch");
        TranslateHeader(translation, nameof(NewColumn), NewColumn, "Ahead/Behind");
        TranslateHeader(translation, nameof(PushColumn), PushColumn, "Push");
        TranslateHeader(translation, nameof(ForceColumn), ForceColumn, "Force");
        TranslateHeader(translation, nameof(DeleteColumn), DeleteColumn, "Delete Remote Branch");
        folderBrowserButton1.Text = translation.TranslateItem(
            nameof(FormPush),
            nameof(folderBrowserButton1),
            "Text",
            () => "Bro&wse...") ?? "Bro&wse...";
        toolTip1.SetToolTip(ckForceWithLease, _forceWithLeaseTooltips.Text);
    }

    private static void TranslateHeader(ITranslation translation, string fieldName, ColumnHeader header, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormPush), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Content is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    /// <summary>
    ///  Checks whether any configured remote points to an Azure DevOps repository.
    /// </summary>
    private bool HasAzureDevOpsRemote()
    {
        AzureDevOpsRemoteParser parser = new();
        foreach (string remoteName in Module.GetRemoteNames())
        {
            string remoteUrl = Module.GetSetting(string.Format(SettingKeyString.RemoteUrl, remoteName));
            if (!string.IsNullOrWhiteSpace(remoteUrl) && parser.IsValidRemoteUrl(remoteUrl))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///  Opens the Azure DevOps "create pull request" page in the default browser
    ///  for the currently selected remote and branch.
    /// </summary>
    private void TryOpenAzureDevOpsPullRequestInBrowser(string? remoteUrl)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl))
        {
            return;
        }

        AzureDevOpsRemoteParser parser = new();
        if (!parser.TryExtractAzureDevopsDataFromRemoteUrl(remoteUrl, out string? owner, out string? project, out string? repo))
        {
            return;
        }

        string? repoWebUrl = AzureDevOpsRemoteParser.BuildRepositoryUrl(remoteUrl, owner, project, repo);
        if (repoWebUrl is null)
        {
            return;
        }

        string branch = _selectedBranch is not null and not HeadText and not AllRefs
            ? _selectedBranch
            : Module.GetSelectedBranch();

        string pullRequestUrl = $"{repoWebUrl}/pullrequestcreate?sourceRef={Uri.EscapeDataString(branch)}";
        OsShellUtil.OpenUrlInDefaultBrowser(pullRequestUrl);
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormPush _form;

        public TestAccessor(FormPush form)
        {
            _form = form;
        }

        public TextBox BranchFilter => _form.txtBranchFilter;

        public Label BranchFilterLabel => _form.lblBranchFilter;

        public DataGridView BranchGrid => _form.BranchGrid;

        public CheckBox ckForceWithLease => _form.ckForceWithLease;

        public CheckBox ForcePushBranches => _form.ForcePushBranches;

        public CheckBox ForcePushTags => _form.ForcePushTags;

        public static void ApplyBranchFilter(DataView branches, string filter) => FormPush.ApplyBranchFilter(branches, filter);

        public ForcePushOptions GetForcePushOption() => _form.GetForcePushOption();

        public void SelectMultipleBranchTab() => _form.TabControlTagBranch.SelectedItem = _form.MultipleBranchTab;
    }
}
