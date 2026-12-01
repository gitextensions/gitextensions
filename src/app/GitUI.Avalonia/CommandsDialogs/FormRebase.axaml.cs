using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public partial class FormRebase : GitExtensionsDialog
{
#pragma warning disable SX1309 // Preserve the source Designer component name.
    private readonly ToolTip toolTip1 = new();
#pragma warning restore SX1309

    // Available: GHJLVWXYZ
    // A Add files
    // B Abort
    // C Continue rebase
    // D Ignore date
    // E Update dependent refs
    // F From
    // I Interactive
    // K Skip
    // M Committer date
    // N Specific range
    // O Commit...
    // P Preserve Merges
    // Q Autosquash
    // R Rebase on
    // S Solve conflicts
    // T To
    // U Auto stash
    private readonly TranslationString _continueRebaseText = new("&Continue rebase");
    private readonly TranslationString _solveConflictsText = new("&Solve conflicts");
    private readonly TranslationString _solveConflictsText2 = new(">&Solve conflicts<");
    private readonly TranslationString _continueRebaseText2 = new(">&Continue rebase<");
    private readonly TranslationString _noBranchSelectedText = new("Please select a branch");
    private readonly TranslationString _branchUpToDateText =
        new("Current branch a is up to date." + Environment.NewLine + "Nothing to rebase.");
    private readonly TranslationString _branchUpToDateCaption = new("Rebase");
    private readonly TranslationString _hoverShowImageLabelText = new("Hover to see scenario when fast forward is possible.");

    private static readonly List<PatchFile> Skipped = [];

    private readonly string? _defaultBranch;
    private readonly string? _defaultToBranch;
    private readonly bool _startRebaseImmediately;
    private bool _startingRebase;
    private long _fromRevisionRequestVersion;

    public FormRebase()
    {
        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
    }

    public FormRebase(IGitUICommands commands, string? defaultBranch)
        : this(
            commands,
            from: string.Empty,
            to: null,
            defaultBranch,
            interactive: false,
            startRebaseImmediately: false)
    {
    }

    public FormRebase(
        IGitUICommands commands,
        string? from,
        string? to,
        string? defaultBranch,
        bool interactive = false,
        bool startRebaseImmediately = true)
        : base(commands, enablePositionRestore: false)
    {
        _defaultBranch = defaultBranch;
        _defaultToBranch = to;
        _startRebaseImmediately = startRebaseImmediately;

        InitializeComponent();
        InitializeStaticContent();

        btnRebase.Click += OkClick;
        btnContinueRebase.Click += ResolvedClick;
        btnAbort.Click += AbortClick;
        btnSkip.Click += SkipClick;
        btnSolveConflicts.Click += MergetoolClick;
        btnSolveMergeconflicts.Click += SolveMergeConflictsClick;
        btnAddFiles.Click += AddFilesClick;
        btnCommit.Click += Commit_Click;
        btnEditTodo.Click += EditTodoClick;
        btnChooseFromRevision.Click += btnChooseFromRevision_Click;
        llblShowOptions.Click += ShowOptions_LinkClicked;
        chkInteractive.IsCheckedChanged += chkInteractive_CheckedChanged;
        chkIgnoreDate.IsCheckedChanged += chkIgnoreDate_CheckedChanged;
        chkCommitterDateIsAuthorDate.IsCheckedChanged += chkCommitterDateIsAuthorDate_CheckedChanged;
        chkSpecificRange.IsCheckedChanged += chkUseFromOnto_CheckedChanged;

        txtFrom.Text = from ?? string.Empty;
        chkSpecificRange.IsChecked = !string.IsNullOrEmpty(from);
        chkInteractive.IsChecked = interactive;
        chkAutosquash.IsEnabled = interactive;
        PanelLeftImage.IsVisible = !AppSettings.DontShowHelpImages;
        checkBoxUpdateRefs.IsVisible = Module.GitVersion.SupportUpdateRefs;
        PatchGrid.UICommandsSource = this;
        PatchGrid.IsManagingRebase = true;
        PatchGrid.SetSkipped(Skipped);
        if (AppSettings.AlwaysShowAdvOpt)
        {
            ShowOptions_LinkClicked(this, EventArgs.Empty);
        }

        AcceptButton = btnRebase;
        InitializeComplete();
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);

        PanelLeftImage.IsOnHoverShowImage2NoticeText = _hoverShowImageLabelText.Text;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        string selectedHead = Module.GetSelectedBranch();
        Currentbranch.Text = selectedHead;

        // Offer rebase on refs also for tags (but not stash, notes etc)
        IReadOnlyList<IGitRef> refs = _startRebaseImmediately
            ? []
            : Module.GetRefs(RefsFilter.Heads | RefsFilter.Remotes | RefsFilter.Tags);
        cboBranches.ItemsSource = refs;
        if (_defaultBranch is not null)
        {
            SetComboText(cboBranches, refs, _defaultBranch);
        }

        IReadOnlyList<IGitRef> heads = refs.Where(gitRef => gitRef.IsHead).ToList();
        cboTo.ItemsSource = heads;
        SetComboText(cboTo, heads, _defaultToBranch ?? selectedHead);

        chkStash.IsChecked = AppSettings.RebaseAutoStash;
        chkStash.IsEnabled = !Module.InTheMiddleOfRebase() && Module.IsDirtyDir();
        chkPreserveMerges.IsEnabled = Module.GitVersion.SupportRebaseMerges;

        // Honor the rebase.autosquash configuration.
        chkAutosquash.IsChecked = Module.GetEffectiveSetting<bool>("rebase.autosquash") is true;
        if (Module.GetEffectiveSetting<bool>("rebase.updaterefs") is bool updateRefs)
        {
            checkBoxUpdateRefs.IsChecked = updateRefs;
        }

        rebasePanel.IsVisible = !Module.InTheMiddleOfRebase();
        EnableButtons();
        if (Module.InTheMiddleOfRebase())
        {
            PatchGrid.Initialize();
        }

        if (_startRebaseImmediately)
        {
            OkClick(this, EventArgs.Empty);
        }
        else
        {
            ShowOptions_LinkClicked(this, EventArgs.Empty);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        PatchGrid.SelectCurrentlyApplyingPatch();
    }

    private void InitializeStaticContent()
    {
        // The Designer supplies both neutral tooltips before translation, including their CRLF key values.
        toolTip1.SetToolTip(chkIgnoreDate, "Sets the author date to the current date (same as\r\ncommit date), ignoring the original author date.");
        toolTip1.SetToolTip(chkCommitterDateIsAuthorDate, "Sets the commit date to the original author date\r\n(instead of the current date).");
        cboBranches.ItemTemplate = CreateRefTemplate();
        cboTo.ItemTemplate = CreateRefTemplate();
        PanelLeftImage.Image1 = Properties.Images.HelpCommandRebase.AdaptLightness();
        PanelLeftImage.IsOnHoverShowImage2 = false;
        btnSolveMergeconflicts.Content = $"There are unresolved merge conflicts{Environment.NewLine}";
        Activated += FocusInitialControl;
        return;

        void FocusInitialControl(object? sender, EventArgs e)
        {
            Activated -= FocusInitialControl;
            if (!_startRebaseImmediately)
            {
                cboBranches.Focus();
            }
        }
    }

    private static FuncDataTemplate<IGitRef> CreateRefTemplate()
        => new(
            (gitRef, _) => new TextBlock { Text = gitRef?.Name ?? string.Empty },
            supportsRecycling: false);

    private static void SetComboText(ComboBox comboBox, IReadOnlyList<IGitRef> refs, string text)
    {
        comboBox.SelectedItem = refs.FirstOrDefault(gitRef => gitRef.Name == text);
        comboBox.Text = text;
    }

    private static string GetComboText(ComboBox comboBox)
    {
        string text = comboBox.Text ?? string.Empty;
        return !string.IsNullOrWhiteSpace(text)
            ? text
            : (comboBox.SelectedItem as IGitRef)?.Name ?? string.Empty;
    }

    private void EnableButtons()
    {
        bool conflictedMerge = Module.InTheMiddleOfConflictedMerge();
        bool inRebase = Module.InTheMiddleOfRebase();

        cboBranches.IsEnabled = !inRebase;
        btnRebase.IsVisible = !inRebase;
        chkStash.IsEnabled = !inRebase && Module.IsDirtyDir();

        btnCommit.IsVisible = inRebase;
        btnAddFiles.IsVisible = inRebase;
        btnEditTodo.IsVisible = inRebase;
        btnContinueRebase.IsVisible = inRebase && !conflictedMerge;
        btnSolveConflicts.IsVisible = inRebase && conflictedMerge;
        btnSkip.IsVisible = inRebase;
        btnAbort.IsVisible = inRebase;
        btnSolveMergeconflicts.IsVisible = conflictedMerge;
        btnContinueRebase.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_continueRebaseText.Text);
        btnSolveConflicts.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_solveConflictsText.Text);
        MergeToolPanel.Background = null;

        if (conflictedMerge)
        {
            AcceptButton = btnSolveConflicts;
            btnSolveConflicts.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_solveConflictsText2.Text);
            MergeToolPanel.Background = new SolidColorBrush(Colors.Goldenrod);
            btnSolveConflicts.Focus();
        }
        else if (inRebase)
        {
            AcceptButton = btnContinueRebase;
            btnContinueRebase.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_continueRebaseText2.Text);
            btnContinueRebase.Focus();
        }
        else
        {
            AcceptButton = btnRebase;
        }
    }

    private void MergetoolClick(object? sender, EventArgs e)
    {
        UICommands.StartResolveConflictsDialog(this);
        EnableButtons();
    }

    private void chkInteractive_CheckedChanged(object? sender, EventArgs e)
    {
        chkAutosquash.IsEnabled = chkInteractive.IsChecked == true;
    }

    private void chkIgnoreDate_CheckedChanged(object? sender, EventArgs e)
    {
        ToggleDateCheckboxMutualExclusions();
    }

    private void chkCommitterDateIsAuthorDate_CheckedChanged(object? sender, EventArgs e)
    {
        ToggleDateCheckboxMutualExclusions();
    }

    private void ToggleDateCheckboxMutualExclusions()
    {
        chkCommitterDateIsAuthorDate.IsEnabled = chkIgnoreDate.IsChecked != true;
        chkIgnoreDate.IsEnabled = chkCommitterDateIsAuthorDate.IsChecked != true;
        chkPreserveMerges.IsEnabled =
            chkIgnoreDate.IsChecked != true
            && chkCommitterDateIsAuthorDate.IsChecked != true
            && Module.GitVersion.SupportRebaseMerges;
        chkInteractive.IsEnabled =
            chkIgnoreDate.IsChecked != true
            && chkCommitterDateIsAuthorDate.IsChecked != true;
        chkAutosquash.IsEnabled =
            chkInteractive.IsChecked == true
            && chkIgnoreDate.IsChecked != true
            && chkCommitterDateIsAuthorDate.IsChecked != true;
    }

    private void AddFilesClick(object? sender, EventArgs e)
    {
        UICommands.StartAddFilesDialog(this);
    }

    private void ResolvedClick(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            FormProcess.ShowDialog(
                this,
                UICommands,
                arguments: Commands.ContinueRebase(),
                Module.WorkingDir,
                input: null,
                useDialogSettings: true,
                out string cmdOutput);

            if (!Module.InTheMiddleOfRebase())
            {
                Close();
            }

            EnableButtons();
            if (Module.InTheMiddleOfRebase())
            {
                PatchGrid.Initialize();
            }

            if (Module.CanContinueAction(cmdOutput))
            {
                // Avalonia queues the existing continuation handler instead of WinForms BeginInvoke/PerformClick.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && btnContinueRebase.IsVisible && btnContinueRebase.IsEffectivelyEnabled)
                    {
                        ResolvedClick(btnContinueRebase, EventArgs.Empty);
                    }
                });
            }
        }
    }

    private void SkipClick(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            PatchFile? applyingPatch = PatchGrid.PatchFiles?.FirstOrDefault(patchFile => patchFile.IsNext);
            ObjectId stoppedAt = Module.RevParse("REBASE_HEAD");

            bool success = FormProcess.ShowDialog(
                this,
                UICommands,
                arguments: Commands.SkipRebase(),
                Module.WorkingDir,
                input: null,
                useDialogSettings: true);

            if (!Module.InTheMiddleOfRebase())
            {
                Close();
            }

            EnableButtons();
            if (Module.InTheMiddleOfRebase())
            {
                // A skip may fail before advancing or stop at another conflict after advancing.
                if (applyingPatch is not null
                    && (success || (!stoppedAt.IsZero && Module.RevParse("REBASE_HEAD") != stoppedAt)))
                {
                    applyingPatch.IsSkipped = true;
                    Skipped.Add(applyingPatch);
                }

                PatchGrid.RefreshGrid();
            }
        }
    }

    private void AbortClick(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            FormProcess.ShowDialog(
                this,
                UICommands,
                arguments: Commands.AbortRebase(),
                Module.WorkingDir,
                input: null,
                useDialogSettings: true);

            if (!Module.InTheMiddleOfRebase())
            {
                Skipped.Clear();
                Close();
            }

            EnableButtons();
            if (Module.InTheMiddleOfRebase())
            {
                PatchGrid.Initialize();
            }
        }
    }

    private void EditTodoClick(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            FormProcess.ShowDialog(
                this,
                UICommands,
                arguments: Commands.EditTodoRebase(),
                Module.WorkingDir,
                input: null,
                useDialogSettings: true);

            if (!Module.InTheMiddleOfRebase())
            {
                Skipped.Clear();
                Close();
            }

            EnableButtons();
            if (Module.InTheMiddleOfRebase())
            {
                PatchGrid.Initialize();
            }
        }
    }

    private void OkClick(object? sender, EventArgs e)
    {
        if (_startingRebase)
        {
            return;
        }

        // The native process window can dispatch another click while this rebase is running.
        _startingRebase = true;
        _fromRevisionRequestVersion++;
        try
        {
            StartRebase();
        }
        finally
        {
            _startingRebase = false;
        }
    }

    private void StartRebase()
    {
        using (WaitCursorScope.Enter())
        {
            string onto = GetComboText(cboBranches);
            if (string.IsNullOrEmpty(onto))
            {
                MessageBoxes.Show(
                    this,
                    _noBranchSelectedText.Text,
                    TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            AppSettings.RebaseAutoStash = chkStash.IsChecked == true;
            Skipped.Clear();

            bool wasVisible = IsVisible;
            IGitUICommands commands = UICommands;
            IGitModule module = commands.Module;
            bool? updateRefChoice = null;
            if (module.GitVersion.SupportUpdateRefs
                && module.GetEffectiveSetting<bool>("rebase.updaterefs") != checkBoxUpdateRefs.IsChecked)
            {
                updateRefChoice = checkBoxUpdateRefs.IsChecked == true;
            }

            Commands.RebaseOptions rebaseOptions = new()
            {
                Interactive = chkInteractive.IsChecked == true,
                PreserveMerges = chkPreserveMerges.IsChecked == true,
                AutoSquash = chkAutosquash.IsChecked == true,
                AutoStash = chkStash.IsChecked == true,
                IgnoreDate = chkIgnoreDate.IsChecked == true,
                CommitterDateIsAuthorDate = chkCommitterDateIsAuthorDate.IsChecked == true,
                UpdateRefs = updateRefChoice,
                SupportRebaseMerges = module.GitVersion.SupportRebaseMerges,
            };

            string from = txtFrom.Text ?? string.Empty;
            string to = GetComboText(cboTo);
            if (chkSpecificRange.IsChecked == true
                && !string.IsNullOrWhiteSpace(from)
                && !string.IsNullOrWhiteSpace(to))
            {
                // Rebase onto
                if (cboTo.SelectedItem is IGitRef branch && to == branch.CompleteName
                    && module.GitExecutable.Execute(new GitArgumentBuilder("show-ref") { "--quiet", "--verify", to }, throwOnErrorExit: false).ExitCode == 0)
                {
                    // Git checks out a short local branch name, while a complete ref detaches HEAD.
                    to = branch.Name;
                }

                rebaseOptions.OnTo = onto;
                rebaseOptions.From = from;
                rebaseOptions.BranchName = to;
            }
            else
            {
                rebaseOptions.BranchName = onto;
            }

            string command = Commands.Rebase(rebaseOptions);

            // The native process dialog exposes the Git result while retaining the original output.
            bool success = FormProcess.ShowDialog(
                this,
                commands,
                arguments: command,
                module.WorkingDir,
                input: null,
                useDialogSettings: true,
                out string commandOutput);
            if (IsCurrentOwner() && commandOutput.Trim() == "Current branch a is up to date.")
            {
                MessageBoxes.Show(
                    this,
                    _branchUpToDateText.Text,
                    _branchUpToDateCaption.Text,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Information);
            }

            if (success && !module.InTheMiddleOfAction() && !module.InTheMiddleOfPatch())
            {
                commands.RepoChangedNotifier.Notify();
                if (IsCurrentOwner())
                {
                    Close();
                }

                return;
            }

            if (!IsCurrentOwner())
            {
                return;
            }

            EnableButtons();
            if (module.InTheMiddleOfRebase())
            {
                PatchGrid.Initialize();
            }

            if (module.CanContinueAction(commandOutput))
            {
                // Avalonia queues the existing continuation handler instead of WinForms BeginInvoke/PerformClick.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && IsCurrentOwner() && btnContinueRebase.IsVisible && btnContinueRebase.IsEffectivelyEnabled)
                    {
                        ResolvedClick(btnContinueRebase, EventArgs.Empty);
                    }
                });
            }

            bool IsCurrentOwner() => (!wasVisible || IsVisible)
                && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current);
        }
    }

    private void SolveMergeConflictsClick(object? sender, EventArgs e)
    {
        MergetoolClick(sender, e);
    }

    private void ShowOptions_LinkClicked(object? sender, EventArgs e)
    {
        llblShowOptions.IsVisible = false;
        flpnlOptionsPanelTop.IsVisible = true;
        flpnlOptionsPanelBottom.IsVisible = true;
    }

    private void chkUseFromOnto_CheckedChanged(object? sender, EventArgs e)
    {
        _fromRevisionRequestVersion++;
        bool enabled = chkSpecificRange.IsChecked == true;
        txtFrom.IsEnabled = enabled;
        cboTo.IsEnabled = enabled;
        btnChooseFromRevision.IsEnabled = enabled;
    }

    private void btnChooseFromRevision_Click(object? sender, EventArgs e)
    {
        if (_startingRebase || !btnChooseFromRevision.IsEnabled)
        {
            return;
        }

        // Keep a returned commit with the range that opened the native chooser.
        long request = ++_fromRevisionRequestVersion;
        bool wasVisible = IsVisible;
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        string? previousFrom = txtFrom.Text;
        string onto = GetComboText(cboBranches);
        string to = GetComboText(cboTo);
        bool previousValueBranchFilterEnabled = AppSettings.BranchFilterEnabled;
        bool previousValueShowCurrentBranchOnly = AppSettings.ShowCurrentBranchOnly;
        bool previousValueShowReflogReferences = AppSettings.ShowReflogReferences;
        bool previousValueShowStashes = AppSettings.ShowStashes;

        try
        {
            AppSettings.ShowStashes = false;
            ObjectId firstParent = module.RevParse("HEAD~");
            string preSelectedCommit = !string.IsNullOrWhiteSpace(previousFrom)
                ? previousFrom
                : firstParent.IsZero
                    ? string.Empty
                    : firstParent.ToString();
            string? mergeBaseCommitId = null;

            if (!string.IsNullOrWhiteSpace(onto))
            {
                try
                {
                    ObjectId commit1 = module.RevParse(onto);
                    ObjectId commit2 = module.RevParse("HEAD");
                    ObjectId mergeBase = module.GetMergeBase(commit1, commit2);
                    mergeBaseCommitId = mergeBase.IsZero ? null : mergeBase.ToString();
                }
                catch (Exception)
                {
                    // if an exception occurs, display whole history
                }
            }

            using FormChooseCommit chooseForm = new(
                commands,
                preSelectedCommit,
                showCurrentBranchOnly: true,
                lastRevisionToDisplayHash: mergeBaseCommitId);
            if (chooseForm.ShowDialog(this) == WinFormsShims.DialogResult.OK
                && chooseForm.SelectedRevision is not null && request == _fromRevisionRequestVersion
                && (!wasVisible || IsVisible) && txtFrom.Text == previousFrom
                && GetComboText(cboBranches) == onto && GetComboText(cboTo) == to
                && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current))
            {
                txtFrom.Text = chooseForm.SelectedRevision.ObjectId.ToShortString();
            }
        }
        finally
        {
            AppSettings.ShowStashes = previousValueShowStashes;
            AppSettings.BranchFilterEnabled.Value = previousValueBranchFilterEnabled;
            AppSettings.ShowCurrentBranchOnly.Value = previousValueShowCurrentBranchOnly;
            AppSettings.ShowReflogReferences.Value = previousValueShowReflogReferences;
        }
    }

    private void Commit_Click(object? sender, EventArgs e)
    {
        UICommands.StartCommitDialog(this);
        EnableButtons();
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormRebase _form;

        public TestAccessor(FormRebase form)
        {
            _form = form;
        }

        public CheckBox chkInteractive => _form.chkInteractive;
        public CheckBox chkPreserveMerges => _form.chkPreserveMerges;
        public CheckBox chkAutosquash => _form.chkAutosquash;
        public CheckBox chkStash => _form.chkStash;
        public CheckBox chkIgnoreDate => _form.chkIgnoreDate;
        public CheckBox chkCommitterDateIsAuthorDate => _form.chkCommitterDateIsAuthorDate;
    }
}
