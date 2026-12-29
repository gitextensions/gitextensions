using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitUI.ScriptsEngine;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public partial class FormCheckoutBranch : GitExtensionsDialog
{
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
    private readonly string _rbResetBranchDefaultText;
    private TranslationString _invalidBranchName = new("An existing branch must be selected.");
    private bool? _isDirtyDir;
    private string _remoteName = "";
    private string _newLocalBranchName = "";
    private string _localBranchName = "";
    private string? _expectedBranchName;
    private readonly IGitBranchNameNormaliser _branchNameNormaliser;
    private readonly GitBranchNameOptions _gitBranchNameOptions = new(AppSettings.AutoNormaliseSymbol);
    private readonly Dictionary<Control, int> _controls = [];

    private IReadOnlyList<IGitRef>? _localBranches;
    private IReadOnlyList<IGitRef>? _remoteBranches;

    public FormCheckoutBranch(IGitUICommands commands, string branch, bool remote, IReadOnlyList<ObjectId>? containObjectIds = null)
        : base(commands, true)
    {
        _branchNameNormaliser = commands.GetRequiredService<IGitBranchNameNormaliser>();
        InitializeComponent();
        InitializeComplete();
        _rbResetBranchDefaultText = rbResetBranch.Text;

        ApplyLayout();
        Shown += FormCheckoutBranch_Shown;
        _isLoading = true;

        try
        {
            _containObjectIds = containObjectIds;

            LocalBranch.Checked = !remote;
            Remotebranch.Checked = remote;

            PopulateBranches();

            // Set current branch after initialize, because initialize will reset it
            if (!string.IsNullOrEmpty(branch))
            {
                Branches.Items.Add(branch);
                Branches.SelectedItem = branch;
            }

            if (_containObjectIds is not null)
            {
                if (Branches.Items.Count == 0)
                {
                    LocalBranch.Checked = remote;
                    Remotebranch.Checked = !remote;
                    PopulateBranches();
                }
            }

            // The dirty check is very expensive on large repositories. Without this setting
            // the checkout branch dialog is too slow.
            if (AppSettings.CheckForUncommittedChangesInCheckoutBranch)
            {
                _isDirtyDir = Module.IsDirtyDir();
            }
            else
            {
                _isDirtyDir = null;
            }

            localChangesGB.Visible = HasUncommittedChanges;
            ChangesMode = AppSettings.CheckoutBranchAction;
            rbCreateBranchWithCustomName.Checked = AppSettings.CreateLocalBranchForRemote;
        }
        finally
        {
            _isLoading = false;
        }

        return;

        void FormCheckoutBranch_Shown(object? sender, EventArgs e)
        {
            Shown -= FormCheckoutBranch_Shown;
            RecalculateSizeConstraints();
        }
    }

    private LocalChangesAction ChangesMode
    {
        get
        {
            if (rbReset.Checked)
            {
                return LocalChangesAction.Reset;
            }

            if (rbMerge.Checked)
            {
                return LocalChangesAction.Merge;
            }

            if (rbStash.Checked)
            {
                return LocalChangesAction.Stash;
            }

            return LocalChangesAction.DontChange;
        }
        set
        {
            rbReset.Checked = value == LocalChangesAction.Reset;
            rbMerge.Checked = value == LocalChangesAction.Merge;
            rbStash.Checked = value == LocalChangesAction.Stash;
            rbDontChange.Checked = value == LocalChangesAction.DontChange;
        }
    }

    private bool HasUncommittedChanges => _isDirtyDir ?? true;

    public DialogResult DoDefaultActionOrShow(IWin32Window? owner)
    {
        bool localBranchSelected = !string.IsNullOrWhiteSpace(Branches.Text) && !Remotebranch.Checked;
        if (!AppSettings.AlwaysShowCheckoutBranchDlg && localBranchSelected &&
            (!HasUncommittedChanges || AppSettings.UseDefaultCheckoutBranchAction))
        {
            return PerformCheckout(owner);
        }

        return ShowDialog(owner);
    }

    private void ApplyLayout()
    {
        Control[] controls1 =
        [
            tlpnlBranches,
            horLine,
            tlpnlRemoteOptions,
            localChangesGB
        ];

        localChangesGB.AutoSize = true;
        localChangesGB.Dock = DockStyle.Fill;

        Width = tlpnlMain.PreferredSize.Width + 50;

        int height;
        for (int i = 0; i < controls1.Length; i++)
        {
            Padding margin = controls1[i].Margin;
            height = controls1[i].Height + margin.Top + margin.Bottom;
            _controls.Add(controls1[i], height);

            tlpnlMain.RowStyles[i].Height = height;
            tlpnlMain.RowStyles[i].SizeType = SizeType.Absolute;

            controls1[i].Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            controls1[i].AutoSize = true;
        }

        tlpnlMain.RowStyles[2].Height = Remotebranch.Checked ? _controls[tlpnlRemoteOptions] : 0;
        tlpnlMain.Height -= _controls[tlpnlRemoteOptions];
    }

    private void PopulateBranches()
    {
        string previousBranch = Branches.Text;
        Branches.Items.Clear();

        string[] branchNames;

        if (_containObjectIds is null)
        {
            IEnumerable<IGitRef> branches = LocalBranch.Checked ? GetLocalBranches() : GetRemoteBranches();

            branchNames = [.. branches.Select(b => b.Name).Where(name => !string.IsNullOrWhiteSpace(name))];
        }
        else
        {
            branchNames = [.. GetContainsObjectIdBranches().Where(name => !string.IsNullOrWhiteSpace(name))];
        }

        Branches.Items.AddRange(branchNames);

        if (_containObjectIds is not null && Branches.Items.Count == 1)
        {
            Branches.SelectedIndex = 0;
        }
        else
        {
            string preferredRemote = LocalBranch.Checked ? "" : GetPreferredRemote(previousBranch);
            string translatedBranch = TranslateBranchName(previousBranch, branchNames, preferredRemote, Module.GetRemoteNames());
            AssignBranchName(translatedBranch);
        }

        IReadOnlyList<string> GetContainsObjectIdBranches()
        {
            HashSet<string> result = [];
            if (_containObjectIds.Count > 0)
            {
                IEnumerable<string> branches = Module.GetAllBranchesWhichContainGivenCommit(_containObjectIds[0],
                                                                                            getLocal: LocalBranch.Checked,
                                                                                            getRemote: !LocalBranch.Checked,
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
                                                                 getLocal: LocalBranch.Checked,
                                                                 getRemote: !LocalBranch.Checked,
                                                                 cancellationToken: default)
                        .Where(a => !DetachedHeadParser.IsDetachedHead(a) &&
                                    !a.EndsWith("/HEAD"));
                result.IntersectWith(branches);
            }

            return result.ToList();
        }

        string GetPreferredRemote(string branchName)
        {
            return Module.GetEffectiveSetting(string.Format(SettingKeyString.BranchRemote, branchName));
        }
    }

    /// <summary>
    ///  Assigns the translated branch name to the selection box, preferring the matching item
    ///  over free text: assigning <see cref="ComboBox.Text"/> only sets the edit text without
    ///  selecting an item, which the validation rejects.
    /// </summary>
    /// <remarks>
    ///  The native auto-complete extends a programmatically assigned prefix (e.g. <c>origin</c>)
    ///  to a list item (e.g. <c>origin/feature</c>) when the edit control loses focus, silently
    ///  replacing the name the user had. Redrawing is suspended while the name is assigned so
    ///  that the user never sees the intermediate value; a completion that slipped through is
    ///  undone by <see cref="UndoNativeCompletion"/> once the control settles.
    /// </remarks>
    private void AssignBranchName(string branchName)
    {
        NativeMethods.SendMessageW(Branches.Handle, NativeMethods.WM_SETREDRAW, NativeMethods.FALSE, IntPtr.Zero);

        int branchIndex = Branches.Items.IndexOf(branchName);
        if (branchIndex >= 0)
        {
            Branches.SelectedIndex = branchIndex;
        }
        else
        {
            Branches.Text = branchName;
        }

        _expectedBranchName = branchName;

        void Restore()
        {
            if (Branches.IsDisposed)
            {
                return;
            }

            _expectedBranchName = null;
            NativeMethods.SendMessageW(Branches.Handle, NativeMethods.WM_SETREDRAW, NativeMethods.TRUE, IntPtr.Zero);
            Branches.Refresh();
        }

        if (IsHandleCreated)
        {
            BeginInvoke(Restore);
        }
        else
        {
            Restore();
        }
    }

    /// <summary>
    ///  Undoes the native auto-complete applied to the programmatically assigned name
    ///  (e.g. <c>origin</c> extended to <c>origin/feature</c>) before this handler runs.
    /// </summary>
    /// <returns>The name to keep: the restored name when the completion was undone, the given name otherwise.</returns>
    private string UndoNativeCompletion(string branch)
    {
        if (_expectedBranchName is not null && Branches.SelectedIndex < 0
            && branch != _expectedBranchName && branch.StartsWith(_expectedBranchName, StringComparison.Ordinal))
        {
            Branches.Text = _expectedBranchName;
            return Branches.Text;
        }

        return branch;
    }

    /// <summary>
    ///  Keeps the typed branch name when the branch list is repopulated, translating it between the
    ///  local (<c>feature</c>) and the remote-prefixed (<c>origin/feature</c>) form when possible.
    /// </summary>
    /// <param name="previousBranchName">The branch name typed before the list was repopulated.</param>
    /// <param name="branchNamesInNewMode">The branch names available in the new mode.</param>
    /// <param name="preferredRemote">The remote the branch tracks, preferred over the other remotes; <c>.</c> (tracking a local branch) is ignored.</param>
    /// <param name="remoteNames">The known remote names (which may contain slashes themselves); a prefix is only stripped when it is one of them, and the fallback only matches a known remote prefix.</param>
    /// <returns>The name to keep in the selection box; the unchanged name when no translation applies.</returns>
    private static string TranslateBranchName(string previousBranchName, IReadOnlyCollection<string> branchNamesInNewMode, string preferredRemote = "", IReadOnlyCollection<string>? remoteNames = null)
    {
        if (string.IsNullOrWhiteSpace(previousBranchName))
        {
            return "";
        }

        HashSet<string> branchNames = [.. branchNamesInNewMode];

        if (branchNames.Contains(previousBranchName))
        {
            return previousBranchName;
        }

        IReadOnlyCollection<string> knownRemotes = remoteNames ?? [];

        // Remote-prefixed name -> local name: strip the complete known remote prefix.
        // The remote name itself may contain slashes (e.g. "team/origin"), so the prefix
        // cannot be derived by cutting the name at its first slash.
        string remoteName = GitRefName.GetRemoteName(previousBranchName, knownRemotes);
        if (!string.IsNullOrEmpty(remoteName))
        {
            string strippedName = previousBranchName[(remoteName.Length + 1)..];
            if (branchNames.Contains(strippedName))
            {
                return strippedName;
            }
        }

        // Local name -> remote-prefixed name: the tracked remote wins over the other remotes.
        // "." means the upstream is another local branch, which is irrelevant for the remote branch list.
        if (!string.IsNullOrEmpty(preferredRemote) && preferredRemote != ".")
        {
            string preferredName = string.Concat(preferredRemote, "/", previousBranchName);
            if (branchNames.Contains(preferredName))
            {
                return preferredName;
            }
        }

        // Fallback: only accept a candidate whose text before the suffix is a complete known
        // remote name. Branch names in a local list may contain slashes as namespaces
        // (e.g. "bugfix/zzz"), which must not swallow the typed free text ("zzz").
        string suffix = string.Concat("/", previousBranchName);
        return branchNamesInNewMode.FirstOrDefault(branchName =>
                   branchName.EndsWith(suffix, StringComparison.Ordinal) &&
                   GitRefName.GetRemoteName(branchName, knownRemotes) == branchName[..^suffix.Length])
               ?? previousBranchName;
    }

    private void OkClick(object sender, EventArgs e)
    {
        DialogResult = PerformCheckout(this);
        if (DialogResult == DialogResult.OK)
        {
            Close();
        }
    }

    private DialogResult PerformCheckout(IWin32Window? owner)
    {
        // Ok button set as the "AcceptButton" for the form
        // if the user hits [Enter] at any point, we need to trigger txtCustomBranchName Leave event
        Ok.Focus();

        string branchName = Branches.Text.Trim();
        bool isRemote = Remotebranch.Checked;
        string? newBranchName = (string?)null;
        CheckoutNewBranchMode newBranchMode = CheckoutNewBranchMode.DontCreate;

        if (isRemote)
        {
            if (rbCreateBranchWithCustomName.Checked)
            {
                newBranchName = txtCustomBranchName.Text.Trim();
                newBranchMode = CheckoutNewBranchMode.Create;
                if (string.IsNullOrWhiteSpace(newBranchName))
                {
                    MessageBoxes.Show(_customBranchNameIsEmpty.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    DialogResult = DialogResult.None;
                    return DialogResult.None;
                }

                if (!Module.CheckBranchFormat(newBranchName))
                {
                    MessageBoxes.Show(string.Format(_customBranchNameIsNotValid.Text, newBranchName), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    DialogResult = DialogResult.None;
                    return DialogResult.None;
                }
            }
            else if (rbResetBranch.Checked)
            {
                IGitRef localBranchRef = GetLocalBranchRef(_localBranchName);
                IGitRef remoteBranchRef = GetRemoteBranchRef(branchName);
                if (localBranchRef is not null && remoteBranchRef is not null && !localBranchRef.ObjectId.IsZero && !remoteBranchRef.ObjectId.IsZero)
                {
                    ObjectId mergeBaseId = Module.GetMergeBase(localBranchRef.ObjectId, remoteBranchRef.ObjectId);
                    bool isResetFastForward = localBranchRef.ObjectId == mergeBaseId;

                    if (!isResetFastForward)
                    {
                        string mergeBaseText = mergeBaseId.IsZero
                            ? "merge base"
                            : mergeBaseId.ToShortString();

                        string warningMessage = string.Format(_resetNonFastForwardBranch.Text, _localBranchName, mergeBaseText);

                        if (MessageBoxes.Show(this, warningMessage, _resetCaption.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.No)
                        {
                            DialogResult = DialogResult.None;
                            return DialogResult.None;
                        }
                    }
                }

                newBranchMode = CheckoutNewBranchMode.Reset;
                newBranchName = _localBranchName;
            }
            else
            {
                newBranchMode = CheckoutNewBranchMode.DontCreate;
            }
        }

        LocalChangesAction localChanges = ChangesMode;
        if (localChanges != LocalChangesAction.Reset && chkSetLocalChangesActionAsDefault.Checked)
        {
            AppSettings.CheckoutBranchAction.Value = localChanges;
        }

        if ((!Visible && !AppSettings.UseDefaultCheckoutBranchAction) || !HasUncommittedChanges)
        {
            localChanges = LocalChangesAction.DontChange;
        }

        bool stash = false;
        if (localChanges == LocalChangesAction.Stash)
        {
            if (_isDirtyDir is null && Visible)
            {
                _isDirtyDir = Module.IsDirtyDir();
            }

            stash = _isDirtyDir == true;
            if (stash)
            {
                UICommands.StashSave(owner, AppSettings.IncludeUntrackedFilesInAutoStash);
            }
        }

        ObjectId originalId = Module.GetCurrentCheckout();

        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforeCheckout, this);
        if (!success)
        {
            return DialogResult.Cancel;
        }

        if (UICommands.StartCommandLineProcessDialog(owner, Commands.CheckoutBranch(branchName, isRemote, localChanges, newBranchMode, newBranchName)))
        {
            if (stash)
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

                    TaskDialogButton answer = TaskDialog.ShowDialog(Handle, page);
                    messageBoxResult = answer == TaskDialogButton.Yes;

                    // Dismissing the dialog is not an answer, so it must not be remembered as one
                    if (page.Verification.Checked && answer != TaskDialogButton.Cancel)
                    {
                        AppSettings.AutoPopStashAfterCheckoutBranch.Value = messageBoxResult;
                    }
                }

                if (messageBoxResult ?? false)
                {
                    UICommands.StashPop(this);
                }
            }

            ObjectId currentId = Module.GetCurrentCheckout();

            if (originalId != currentId)
            {
                UICommands.UpdateSubmodules(this);
            }

            ScriptsRunner.RunEventScripts(ScriptEvent.AfterCheckout, this);

            return DialogResult.OK;
        }

        return DialogResult.None;

        IGitRef GetLocalBranchRef(string name)
        {
            return GetLocalBranches().FirstOrDefault(head => head.Name.Equals(name, StringComparison.OrdinalIgnoreCase))!;
        }

        IGitRef GetRemoteBranchRef(string name)
        {
            return GetRemoteBranches().FirstOrDefault(head => head.Name.Equals(name, StringComparison.OrdinalIgnoreCase))!;
        }
    }

    private void LocalBranchCheckedChanged(object sender, EventArgs e)
    {
        // We only need to refresh the dialog once -> RemoteBranchCheckedChanged will trigger this
        ////BranchTypeChanged();
    }

    private void RemoteBranchCheckedChanged(object sender, EventArgs e)
    {
        RecalculateSizeConstraints();

        if (!_isLoading)
        {
            PopulateBranches();
        }

        Branches_SelectedIndexChanged(sender, e);
    }

    private void rbCreateBranchWithCustomName_CheckedChanged(object sender, EventArgs e)
    {
        txtCustomBranchName.Enabled = rbCreateBranchWithCustomName.Checked;
        if (rbCreateBranchWithCustomName.Checked)
        {
            txtCustomBranchName.SelectAll();
        }
    }

    private void Branches_SelectedIndexChanged(object sender, EventArgs e)
    {
        lbChanges.Text = "";

        string branch = UndoNativeCompletion(Branches.Text);

        if (string.IsNullOrWhiteSpace(branch) || !Remotebranch.Checked)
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
            int i = 2;
            while (LocalBranchExists(_newLocalBranchName))
            {
                _newLocalBranchName = string.Concat(_remoteName, "_", _localBranchName, "_", i.ToString());
                i++;
            }
        }

        bool existsLocalBranch = LocalBranchExists(_localBranchName);

        rbResetBranch.Text = existsLocalBranch ? _rbResetBranchDefaultText : _createBranch.Text;
        branchName.Text = "'" + _localBranchName + "'";
        txtCustomBranchName.Text = _newLocalBranchName;

        if (string.IsNullOrWhiteSpace(branch))
        {
            lbChanges.Text = "";
        }
        else if (Branches.Items.Contains(branch))
        {
            ThreadHelper.FileAndForget(async () =>
            {
                // not applicable if there is no checkout yet
                string aheadBehindInfo = "";

                ObjectId currentCheckout = Module.GetCurrentCheckout();
                if (!currentCheckout.IsZero)
                {
                    aheadBehindInfo = Module.GetCommitCountString(currentCheckout, branch);
                }

                await this.SwitchToMainThreadAsync();

                lbChanges.Text = aheadBehindInfo;
            });
        }
        else
        {
            // A free-text name that is not an existing branch: querying it would only fail.
            lbChanges.Text = "";
        }

        return;

        bool LocalBranchExists(string name)
        {
            return GetLocalBranches().Any(head => head.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private IEnumerable<IGitRef> GetLocalBranches()
    {
        return _localBranches ??= Module.GetRefs(RefsFilter.Heads);
    }

    private IEnumerable<IGitRef> GetRemoteBranches()
    {
        return _remoteBranches ??= Module.GetRefs(RefsFilter.Remotes);
    }

    private void FormCheckoutBranch_Activated(object sender, EventArgs e)
    {
        Branches.Focus();
    }

    private void RecalculateSizeConstraints()
    {
        SuspendLayout();
        MinimumSize = MaximumSize = Size.Empty;

        tlpnlRemoteOptions.Visible = Remotebranch.Checked;
        tlpnlMain.RowStyles[2].Height = Remotebranch.Checked ? _controls[tlpnlRemoteOptions] : 0;
        tlpnlMain.Height = _controls.Select(c => c.Key.Visible ? c.Value : 0).Sum() + tlpnlMain.Padding.Top + tlpnlMain.Padding.Bottom;
        int height = ControlsPanel.Height + MainPanel.Padding.Top + MainPanel.Padding.Bottom
                   + tlpnlMain.Height + tlpnlMain.Margin.Top + tlpnlMain.Margin.Bottom + DpiUtil.Scale(30);

        MinimumSize = new Size(tlpnlMain.PreferredSize.Width + DpiUtil.Scale(70), height);
        MaximumSize = new Size(Screen.PrimaryScreen!.Bounds.Width, height);
        Size = new Size(Width, height);
        ResumeLayout();
    }

    private void rbReset_CheckedChanged(object sender, EventArgs e)
    {
        chkSetLocalChangesActionAsDefault.Enabled = !rbReset.Checked;
        if (rbReset.Checked)
        {
            chkSetLocalChangesActionAsDefault.Checked = false;
        }
    }

    private void txtCustomBranchName_Leave(object sender, EventArgs e)
    {
        if (!AppSettings.AutoNormaliseBranchName || !txtCustomBranchName.Text.Any(PathUtil.IsValidPathChar))
        {
            return;
        }

        int caretPosition = txtCustomBranchName.SelectionStart;
        string normalisedBranchName = _branchNameNormaliser.Normalise(txtCustomBranchName.Text, _gitBranchNameOptions);
        txtCustomBranchName.Text = normalisedBranchName;
        txtCustomBranchName.SelectionStart = caretPosition;
    }

    private void Branches_Validating(object sender, System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = Branches.SelectedIndex == -1 || !Branches.Items.Contains(Branches.Text);
        Errors.SetError(Branches, e.Cancel ? _invalidBranchName.ToString() : "");
    }

    private void Branches_TextChanged(object sender, EventArgs e)
    {
        Errors.SetError(Branches, "");
    }

    internal readonly struct TestAccessor
    {
        public static string TranslateBranchName(string previousBranchName, IReadOnlyCollection<string> branchNamesInNewMode, string preferredRemote = "", IReadOnlyCollection<string>? remoteNames = null)
            => FormCheckoutBranch.TranslateBranchName(previousBranchName, branchNamesInNewMode, preferredRemote, remoteNames);
    }
}
