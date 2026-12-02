using Avalonia;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitExtUtils;
using GitUI.Compat;
using GitUI.ScriptsEngine;
using ResourceManager;
using Control = Avalonia.Controls.Control;
using ErrorProvider = GitUI.Compat.Components.ErrorProvider;

namespace GitUI.CommandsDialogs;

public partial class FormCheckoutBranch : GitExtensionsDialog
{
#pragma warning disable SX1309 // Preserve the original Designer component name.
    private readonly ErrorProvider Errors = new();
#pragma warning restore SX1309

    #region Translation
    private readonly TranslationString _customBranchNameIsEmpty =
        new("Custom branch name is empty.\nEnter valid branch name or select predefined value.");
    private readonly TranslationString _customBranchNameIsNotValid =
        new("“{0}” is not valid branch name.\nEnter valid branch name or select predefined value.");
    private readonly TranslationString _createBranch =
        new("Cr&eate local branch with same name:");
    private readonly TranslationString _applyStashedItemsAgainCaption =
        new("Auto stash");
    private readonly TranslationString _applyStashedItemsAgain =
        new("Apply stashed items to working directory again?");

    private readonly TranslationString _resetNonFastForwardBranch =
        new("You are going to reset the “{0}” branch to a new location discarding ALL the commited changes since the {1} revision.\n\nAre you sure?");
    private readonly TranslationString _resetCaption = new("Reset branch");
    #endregion

    private readonly IReadOnlyList<ObjectId>? _containObjectIds;
    private readonly bool _isLoading;
    private readonly string _rbResetBranchDefaultText = string.Empty;
    private TranslationString _invalidBranchName = new("An existing branch must be selected.");
    private bool? _isDirtyDir;
    private string _remoteName = "";
    private string _newLocalBranchName = "";
    private string _localBranchName = "";
    private readonly IGitBranchNameNormaliser _branchNameNormaliser = null!;
    private readonly GitBranchNameOptions _gitBranchNameOptions = new(AppSettings.AutoNormaliseSymbol);
    private readonly Dictionary<Control, int> _controls = [];

    private IReadOnlyList<IGitRef>? _localBranches;
    private IReadOnlyList<IGitRef>? _remoteBranches;
    private readonly CancellationTokenSequence _branchStatusLoads = new();
    private bool _checkoutInProgress;

    public FormCheckoutBranch()
    {
        InitializeComponent();
        ApplyLayout();
        HelpButton = true;
        ManualSectionAnchorName = "checkout-branch";
        ManualSectionSubfolder = "branches";
        InitializeComplete();
    }

    public FormCheckoutBranch(IGitUICommands commands, string branch, bool remote, IReadOnlyList<ObjectId>? containObjectIds = null)
        : base(commands, true)
    {
        ArgumentNullException.ThrowIfNull(commands);

        _branchNameNormaliser = commands.GetRequiredService<IGitBranchNameNormaliser>();

        InitializeComponent();
        ApplyLayout();
        HelpButton = true;
        ManualSectionAnchorName = "checkout-branch";
        ManualSectionSubfolder = "branches";

        Ok.Click += OkClick;
        Branches.SelectionChanged += Branches_SelectedIndexChanged;
        Branches.PropertyChanged += Branches_TextChanged;

        // Avalonia raises focus changes for the editor inside the combo box as well.
        Branches.LosingFocus += (_, e) =>
        {
            if (e.NewFocusedElement is not Avalonia.Visual next
                || next == LocalBranch
                || next == Remotebranch
                || next == Branches
                || Branches.IsVisualAncestorOf(next))
            {
                return;
            }

            System.ComponentModel.CancelEventArgs validation = new();
            Branches_Validating(Branches, validation);
            if (validation.Cancel)
            {
                e.TryCancel();
            }
        };
        LocalBranch.IsCheckedChanged += LocalBranchCheckedChanged;
        Remotebranch.IsCheckedChanged += RemoteBranchCheckedChanged;
        rbCreateBranchWithCustomName.IsCheckedChanged += rbCreateBranchWithCustomName_CheckedChanged;
        txtCustomBranchName.LostFocus += txtCustomBranchName_Leave;
        rbReset.IsCheckedChanged += rbReset_CheckedChanged;
        Activated += FormCheckoutBranch_Activated;

        AcceptButton = Ok;

        InitializeComplete();
        _rbResetBranchDefaultText = rbResetBranch.Content as string ?? string.Empty;
        _isLoading = true;

        try
        {
            _containObjectIds = containObjectIds;

            LocalBranch.IsChecked = !remote;
            Remotebranch.IsChecked = remote;

            PopulateBranches();

            // Set current branch after initialize, because initialize will reset it
            if (!string.IsNullOrEmpty(branch))
            {
                List<string> branchNames = [.. GetBranchNames()];
                if (!branchNames.Contains(branch, StringComparer.Ordinal))
                {
                    branchNames.Add(branch);
                    Branches.ItemsSource = branchNames;
                }

                // Set text first so the native editable lookup cannot replace the exact selected Git ref.
                Branches.Text = branch;
                Branches.SelectedItem = branch;
            }

            if (_containObjectIds is not null)
            {
                if (Branches.ItemCount == 0)
                {
                    LocalBranch.IsChecked = remote;
                    Remotebranch.IsChecked = !remote;
                    PopulateBranches();
                }
            }

            // The dirty check is very expensive on large repositories. Without this setting
            // the checkout branch dialog is too slow.
            _isDirtyDir = AppSettings.CheckForUncommittedChangesInCheckoutBranch
                ? Module.IsDirtyDir()
                : null;

            localChangesGB.IsVisible = HasUncommittedChanges;
            ChangesMode = AppSettings.CheckoutBranchAction;
            rbCreateBranchWithCustomName.IsChecked = AppSettings.CreateLocalBranchForRemote;
            RecalculateSizeConstraints();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private LocalChangesAction ChangesMode
    {
        get
        {
            if (rbReset.IsChecked == true)
            {
                return LocalChangesAction.Reset;
            }

            if (rbMerge.IsChecked == true)
            {
                return LocalChangesAction.Merge;
            }

            if (rbStash.IsChecked == true)
            {
                return LocalChangesAction.Stash;
            }

            return LocalChangesAction.DontChange;
        }
        set
        {
            rbReset.IsChecked = value == LocalChangesAction.Reset;
            rbMerge.IsChecked = value == LocalChangesAction.Merge;
            rbStash.IsChecked = value == LocalChangesAction.Stash;
            rbDontChange.IsChecked = value == LocalChangesAction.DontChange;
        }
    }

    private bool HasUncommittedChanges => _isDirtyDir ?? true;

    public DialogResult DoDefaultActionOrShow(IWin32Window? owner)
    {
        bool localBranchSelected = !string.IsNullOrWhiteSpace(GetBranchText()) && Remotebranch.IsChecked != true;
        if (!AppSettings.AlwaysShowCheckoutBranchDlg && localBranchSelected &&
            (!HasUncommittedChanges || AppSettings.UseDefaultCheckoutBranchAction))
        {
            return PerformCheckout(owner);
        }

        return ShowDialog(owner);
    }

    private void ApplyLayout()
    {
        // The Avalonia Canvas positions the source rows explicitly in DIPs.
        _controls.Add(tlpnlBranches, 54);
        _controls.Add(horLine, 8);
        _controls.Add(tlpnlRemoteOptions, 77);
        _controls.Add(localChangesGB, 63);
    }

    private void PopulateBranches()
    {
        IEnumerable<string> branchNames;

        if (_containObjectIds is null)
        {
            // Keyed off Remotebranch: when it becomes checked, Avalonia has not
            // unchecked LocalBranch yet (unlike WinForms).
            IEnumerable<IGitRef> branches = Remotebranch.IsChecked == true ? GetRemoteBranches() : GetLocalBranches();

            branchNames = branches.Select(b => b.Name);
        }
        else
        {
            branchNames = GetContainsObjectIdBranches();
        }

        Branches.ItemsSource = branchNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (_containObjectIds is not null && Branches.ItemCount == 1)
        {
            Branches.SelectedIndex = 0;
        }
        else
        {
            Branches.SelectedItem = null;
        }
    }

    private IReadOnlyList<string> GetContainsObjectIdBranches()
    {
        HashSet<string> result = [];
        if (_containObjectIds is null || _containObjectIds.Count == 0)
        {
            return result.ToList();
        }

        result.UnionWith(GetBranchesContaining(_containObjectIds[0]));
        for (int index = 1; index < _containObjectIds.Count; index++)
        {
            result.IntersectWith(GetBranchesContaining(_containObjectIds[index]));
        }

        return result.ToList();

        IEnumerable<string> GetBranchesContaining(ObjectId objectId)
            => Module.GetAllBranchesWhichContainGivenCommit(
                    objectId,
                    getLocal: Remotebranch.IsChecked != true,
                    getRemote: Remotebranch.IsChecked == true,
                    cancellationToken: default)
                .Where(name => !DetachedHeadParser.IsDetachedHead(name) && !name.EndsWith("/HEAD"));
    }

    private void OkClick(object? sender, EventArgs e)
    {
        // The native confirmation or process dialog can dispatch another accepted click.
        if (_checkoutInProgress)
        {
            return;
        }

        _checkoutInProgress = true;
        try
        {
            DialogResult result = PerformCheckout(this);
            if (result == DialogResult.OK)
            {
                DialogResult = result;
            }
        }
        finally
        {
            _checkoutInProgress = false;
        }
    }

    private DialogResult PerformCheckout(IWin32Window? owner)
    {
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        bool wasVisible = IsVisible;
        bool ownerWasVisible = owner is Visual { IsEffectivelyVisible: true };

        // Ok button set as the "AcceptButton" for the form
        // if the user hits [Enter] at any point, we need to trigger txtCustomBranchName Leave event
        Ok.Focus();

        string branchName = GetBranchText().Trim();
        bool isRemote = Remotebranch.IsChecked == true;
        string? newBranchName = null;
        CheckoutNewBranchMode newBranchMode = CheckoutNewBranchMode.DontCreate;

        System.ComponentModel.CancelEventArgs validation = new();
        Branches_Validating(Branches, validation);
        if (validation.Cancel || !IsCurrent())
        {
            return DialogResult.None;
        }

        LocalChangesAction localChanges = ChangesMode;
        bool rememberLocalChanges = chkSetLocalChangesActionAsDefault.IsChecked == true;
        if (isRemote)
        {
            if (rbCreateBranchWithCustomName.IsChecked == true)
            {
                newBranchName = txtCustomBranchName.Text?.Trim();
                newBranchMode = CheckoutNewBranchMode.Create;
                if (string.IsNullOrWhiteSpace(newBranchName))
                {
                    MessageBoxes.Show(_customBranchNameIsEmpty.Text, Text ?? string.Empty, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return DialogResult.None;
                }

                if (!module.CheckBranchFormat(newBranchName))
                {
                    MessageBoxes.Show(string.Format(_customBranchNameIsNotValid.Text, newBranchName), Text ?? string.Empty, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return DialogResult.None;
                }
            }
            else if (rbResetBranch.IsChecked == true)
            {
                string resetBranchName = _localBranchName;
                while (GetLocalBranchRef(resetBranchName) is { ObjectId.IsZero: false } localBranchRef
                       && GetRemoteBranchRef(branchName) is { ObjectId.IsZero: false } remoteBranchRef)
                {
                    ObjectId mergeBaseId = module.GetMergeBase(localBranchRef.ObjectId, remoteBranchRef.ObjectId);
                    bool isResetFastForward = localBranchRef.ObjectId == mergeBaseId;
                    if (isResetFastForward)
                    {
                        break;
                    }

                    string mergeBaseText = mergeBaseId.IsZero
                        ? "merge base"
                        : mergeBaseId.ToShortString();

                    string warningMessage = string.Format(_resetNonFastForwardBranch.Text, resetBranchName, mergeBaseText);
                    if (MessageBoxes.Show(this, warningMessage, _resetCaption.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) != DialogResult.Yes
                        || !IsCurrent())
                    {
                        return DialogResult.None;
                    }

                    // Recheck the exact tips after native modal dispatch before using the approval.
                    if (GetLocalBranchRef(resetBranchName)?.ObjectId == localBranchRef.ObjectId
                        && GetRemoteBranchRef(branchName)?.ObjectId == remoteBranchRef.ObjectId)
                    {
                        break;
                    }
                }

                newBranchMode = CheckoutNewBranchMode.Reset;
                newBranchName = resetBranchName;
            }
            else
            {
                newBranchMode = CheckoutNewBranchMode.DontCreate;
            }
        }

        if (localChanges != LocalChangesAction.Reset && rememberLocalChanges)
        {
            AppSettings.CheckoutBranchAction = localChanges;
        }

        if ((!IsVisible && !AppSettings.UseDefaultCheckoutBranchAction) || !HasUncommittedChanges)
        {
            localChanges = LocalChangesAction.DontChange;
        }

        ObjectId stash = default;
        if (localChanges == LocalChangesAction.Stash)
        {
            if (_isDirtyDir is null && IsVisible)
            {
                _isDirtyDir = module.IsDirtyDir();
            }

            if (_isDirtyDir == true)
            {
                // A successful stash request can leave the reflog unchanged.
                stash = StashSelection.SaveForAutomaticRestore(commands, owner, AppSettings.IncludeUntrackedFilesInAutoStash);
            }
        }

        if (!IsCurrent())
        {
            return DialogResult.Cancel;
        }

        ObjectId originalId = module.GetCurrentCheckout();

        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforeCheckout, this);
        if (!success || !IsCurrent())
        {
            return DialogResult.Cancel;
        }

        // The short remote display name can also name a tag or a local branch.
        string checkoutBranch = isRemote ? GitRefName.RefsRemotesPrefix + branchName : branchName;
        if (commands.StartCommandLineProcessDialog(owner, Commands.CheckoutBranch(checkoutBranch, isRemote, localChanges, newBranchMode, newBranchName)))
        {
            if (!IsCurrent())
            {
                return DialogResult.Cancel;
            }

            if (!stash.IsZero)
            {
                bool? messageBoxResult = AppSettings.AutoPopStashAfterCheckoutBranch;
                if (messageBoxResult is null)
                {
                    TaskDialogPage page = new()
                    {
                        Text = _applyStashedItemsAgain.Text,
                        Caption = _applyStashedItemsAgainCaption.Text,
                        Icon = TaskDialogIcon.Information,
                        Buttons = { TaskDialogButton.Yes, TaskDialogButton.No },
                        Verification = new TaskDialogVerificationCheckBox
                        {
                            Text = TranslatedStrings.DontShowAgain
                        },
                        AllowCancel = true,
                        SizeToContent = true
                    };

                    TaskDialogButton answer = TaskDialog.ShowDialog(this, page);
                    if (!IsCurrent())
                    {
                        return DialogResult.Cancel;
                    }

                    messageBoxResult = answer == TaskDialogButton.Yes;

                    // Dismissing the dialog is not an answer, so it must not be remembered as one
                    if (page.Verification.Checked && answer != TaskDialogButton.Cancel)
                    {
                        AppSettings.AutoPopStashAfterCheckoutBranch = messageBoxResult;
                    }
                }

                if (messageBoxResult is true)
                {
                    StashSelection.PopAutomaticallySaved(commands, this, stash);
                }
            }

            if (!IsCurrent())
            {
                return DialogResult.Cancel;
            }

            ObjectId currentId = module.GetCurrentCheckout();

            if (originalId != currentId)
            {
                commands.UpdateSubmodules(this);
            }

            if (IsCurrent())
            {
                ScriptsRunner.RunEventScripts(ScriptEvent.AfterCheckout, this);
            }

            return IsCurrent() ? DialogResult.OK : DialogResult.Cancel;
        }

        return DialogResult.None;

        // Git's reset warning needs the latest exact refs because either tip can move while the dialog is open.
        IGitRef? GetLocalBranchRef(string name)
        {
            return module.GetRefs(RefsFilter.Heads).FirstOrDefault(head => head.Name == name);
        }

        IGitRef? GetRemoteBranchRef(string name)
        {
            return module.GetRefs(RefsFilter.Remotes).FirstOrDefault(head => head.Name == name);
        }

        // Keep the source operation with its native dialog or fast-checkout caller through modal dispatch.
        bool IsCurrent() => (!wasVisible || IsVisible)
            && (!ownerWasVisible || owner is Visual { IsEffectivelyVisible: true })
            && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current)
            && ReferenceEquals(module, current.Module);
    }

    private void LocalBranchCheckedChanged(object? sender, EventArgs e)
    {
        // We only need to refresh the dialog once -> RemoteBranchCheckedChanged will trigger this
        ////BranchTypeChanged();
    }

    private void RemoteBranchCheckedChanged(object? sender, EventArgs e)
    {
        RecalculateSizeConstraints();

        if (!_isLoading)
        {
            PopulateBranches();
        }

        Branches_SelectedIndexChanged(sender, e);
    }

    private void rbCreateBranchWithCustomName_CheckedChanged(object? sender, EventArgs e)
    {
        txtCustomBranchName.IsEnabled = rbCreateBranchWithCustomName.IsChecked == true;
        if (rbCreateBranchWithCustomName.IsChecked == true)
        {
            txtCustomBranchName.SelectAll();
        }
    }

    private void Branches_SelectedIndexChanged(object? sender, EventArgs e)
    {
        CancellationToken request = _branchStatusLoads.Next();
        lbChanges.Text = "";

        string branch = GetBranchText();
        if (string.IsNullOrWhiteSpace(branch) || Remotebranch.IsChecked != true)
        {
            _remoteName = string.Empty;
            _localBranchName = string.Empty;
            _newLocalBranchName = string.Empty;
        }
        else
        {
            _remoteName = GitRefName.GetRemoteName(branch, Module.GetRemoteNames());
            _localBranchName = Module.GetLocalTrackingBranchName(_remoteName, branch) ?? "";
            string remoteBranchName = _remoteName.Length > 0 ? branch[(_remoteName.Length + 1)..] : branch;
            _newLocalBranchName = string.Concat(_remoteName, "_", remoteBranchName);
            int suffix = 2;
            while (LocalBranchExists(_newLocalBranchName))
            {
                _newLocalBranchName = string.Concat(_remoteName, "_", _localBranchName, "_", suffix.ToString());
                suffix++;
            }
        }

        bool existsLocalBranch = LocalBranchExists(_localBranchName);

        rbResetBranch.Content = existsLocalBranch
            ? _rbResetBranchDefaultText
            : AvaloniaTranslationUtils.ToAvaloniaMnemonics(_createBranch.Text);
        branchName.Text = "'" + _localBranchName + "'";
        txtCustomBranchName.Text = _newLocalBranchName;

        if (string.IsNullOrWhiteSpace(branch))
        {
            lbChanges.Text = "";
        }
        else
        {
            // Native selection changes can start another lookup before the earlier Git query returns.
            IGitUICommands commands = UICommands;
            IGitModule module = commands.Module;
            ThreadHelper.FileAndForget(async () =>
            {
                // not applicable if there is no checkout yet
                string aheadBehindInfo = "";

                ObjectId currentCheckout = module.GetCurrentCheckout();
                if (!currentCheckout.IsZero)
                {
                    aheadBehindInfo = module.GetCommitCountString(currentCheckout, branch);
                }

                await this.SwitchToMainThreadAsync();

                if (!request.IsCancellationRequested && GetBranchText() == branch
                    && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current))
                {
                    lbChanges.Text = aheadBehindInfo;
                }
            });
        }

        return;

        bool LocalBranchExists(string name)
        {
            return GetLocalBranches().Any(head => head.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _branchStatusLoads.CancelCurrent();
        base.OnClosed(e);
    }

    private IEnumerable<IGitRef> GetLocalBranches()
        => _localBranches ??= Module.GetRefs(RefsFilter.Heads);

    private IEnumerable<IGitRef> GetRemoteBranches()
        => _remoteBranches ??= Module.GetRefs(RefsFilter.Remotes);

    private IReadOnlyList<string> GetBranchNames()
        => Branches.ItemsSource?.OfType<string>().ToList() ?? [];

    /// <summary>
    ///  The WinForms Branches.Text: the editable combo box may raise SelectionChanged
    ///  before its Text catches up, so prefer the selected item.
    /// </summary>
    private string GetBranchText()
        => Branches.SelectedItem as string ?? Branches.Text ?? string.Empty;

    private void FormCheckoutBranch_Activated(object? sender, EventArgs e)
    {
        Branches.Focus();
    }

    private void RecalculateSizeConstraints()
    {
        bool showRemoteOptions = Remotebranch.IsChecked == true;
        tlpnlRemoteOptions.IsVisible = showRemoteOptions;

        // The source fixes these TableLayoutPanel rows at 96-DPI Designer sizes, then
        // recomputes the window height from the rows that are currently visible.
        int branchSelectorHeight = _controls[tlpnlBranches] + _controls[horLine];
        int remoteOptionsHeight = showRemoteOptions ? _controls[tlpnlRemoteOptions] : 0;
        int localChangesHeight = localChangesGB.IsVisible ? _controls[localChangesGB] : 0;
        tlpnlMain.Height = branchSelectorHeight + remoteOptionsHeight + localChangesHeight;
        MainPanel.Height = tlpnlMain.Height + 19;
        Height = MainPanel.Height + ControlsPanel.Height;
        Avalonia.Controls.Canvas.SetTop(localChangesGB, branchSelectorHeight + remoteOptionsHeight);
    }

    private void rbReset_CheckedChanged(object? sender, EventArgs e)
    {
        chkSetLocalChangesActionAsDefault.IsEnabled = rbReset.IsChecked != true;
        if (rbReset.IsChecked == true)
        {
            chkSetLocalChangesActionAsDefault.IsChecked = false;
        }
    }

    private void txtCustomBranchName_Leave(object? sender, EventArgs e)
    {
        string customBranchName = txtCustomBranchName.Text ?? string.Empty;
        if (!AppSettings.AutoNormaliseBranchName || !customBranchName.Any(PathUtil.IsValidPathChar))
        {
            return;
        }

        int caretPosition = txtCustomBranchName.CaretIndex;
        txtCustomBranchName.Text = _branchNameNormaliser.Normalise(customBranchName, _gitBranchNameOptions);
        txtCustomBranchName.CaretIndex = Math.Min(caretPosition, txtCustomBranchName.Text.Length);
    }

    private void Branches_Validating(object sender, System.ComponentModel.CancelEventArgs e)
    {
        string branch = Branches.Text ?? GetBranchText();
        e.Cancel = Branches.SelectedIndex == -1 || !GetBranchNames().Contains(branch, StringComparer.Ordinal);
        Errors.SetError(Branches, e.Cancel ? _invalidBranchName.ToString() : "");
    }

    private void Branches_TextChanged(object sender, EventArgs e)
    {
        if (e is Avalonia.AvaloniaPropertyChangedEventArgs args && args.Property == Avalonia.Controls.ComboBox.TextProperty)
        {
            Errors.SetError(Branches, "");

            // Avalonia matches editable text without case. Preserve an available branch's exact identity.
            string? branch = Branches.Text;
            if (branch is not null && (Branches.SelectedItem as string) != branch && Branches.Items.Contains(branch))
            {
                Branches.SelectedItem = branch;
            }
        }
    }
}
