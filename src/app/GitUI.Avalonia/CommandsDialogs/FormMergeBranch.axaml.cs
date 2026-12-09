using Avalonia.Controls;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform.Host;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUIPluginInterfaces;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

/// <summary>Form to merge a branch into the current branch.</summary>
public partial class FormMergeBranch : GitModuleForm
{
    private readonly TranslationString _formMergeBranchHoverShowImageLabelText = new("Hover to see scenario when fast forward is possible.");
    private readonly string? _defaultBranch;
    private ICommitMessageManager _commitMessageManager = null!;
    private readonly WinFormsShims.Control _commitMessageManagerOwner = null!;

    public FormMergeBranch()
    {
        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
    }

    /// <summary>Initializes <see cref="FormMergeBranch"/>.</summary>
    /// <param name="defaultBranch">Branch to merge into the current branch.</param>
    public FormMergeBranch(IGitUICommands commands, string? defaultBranch)
        : base(commands, true)
    {
        InitializeComponent();
        InitializeStaticContent();

        Ok.Click += OkClick;
        NonDefaultMergeStrategy.IsCheckedChanged += NonDefaultMergeStrategy_CheckedChanged;
        strategyHelp.Click += strategyHelp_LinkClicked;
        advanced.IsCheckedChanged += advanced_CheckedChanged;
        fastForward.IsCheckedChanged += fastForward_CheckedChanged;
        noFastForward.IsCheckedChanged += noFastForward_CheckedChanged;
        addLogMessages.IsCheckedChanged += addMessages_CheckedChanged;
        addMergeMessage.IsCheckedChanged += addMergeMessage_CheckedChanged;
        nbMessages.ValueChanged += nbMessages_ValueChanged;

        _commitMessageManagerOwner = new WinFormsShims.Control();

        noCommit.IsChecked = AppSettings.DontCommitMerge;
        helpImageDisplayUserControl1.IsVisible = !AppSettings.DontShowHelpImages;
        _defaultBranch = defaultBranch;

        SettingsSource effectiveSettings = Module.GetEffectiveSettings();
        IDetachedSettings detachedSettings = effectiveSettings.Detached();
        noFastForward.IsChecked = detachedSettings.NoFastForwardMerge;
        fastForward.IsChecked = !detachedSettings.NoFastForwardMerge;
        addLogMessages.IsChecked = DetailedSettings.AddMergeLogMessages.ValueOrDefault(effectiveSettings);
        nbMessages.Value = DetailedSettings.MergeLogMessagesCount.ValueOrDefault(effectiveSettings);
        advanced.IsChecked = AppSettings.AlwaysShowAdvOpt;
        advanced_CheckedChanged(this, EventArgs.Empty);

        AcceptButton = Ok;
        InitializeComplete();
    }

    public override void TranslateItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        base.TranslateItems(translation);
        helpImageDisplayUserControl1.IsOnHoverShowImage2NoticeText = _formMergeBranchHoverShowImageLabelText.Text;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormMergeBranchLoad(this, e);
    }

    private void FormMergeBranchLoad(object sender, EventArgs e)
    {
        string selectedHead = Module.GetSelectedBranch();
        currentBranchLabel.Text = selectedHead;

        // Offer rebase on refs also for tags (but not stash, notes etc)
        Branches.BranchesToSelect = Module.GetRefs(RefsFilter.Heads | RefsFilter.Remotes | RefsFilter.Tags);

        if (_defaultBranch is not null)
        {
            Branches.SetSelectedText(_defaultBranch);
        }
        else
        {
            string merge = Module.GetRemoteBranch(selectedHead);
            if (!string.IsNullOrEmpty(merge))
            {
                // Git resolves the actual tracking ref, including custom fetch refspecs.
                ExecutionResult upstream = Module.GitExecutable.Execute("rev-parse --symbolic-full-name --verify @{upstream}", throwOnErrorExit: false);
                string mergeRef = upstream.StandardOutput.Trim();
                if (string.IsNullOrEmpty(mergeRef))
                {
                    mergeRef = merge.StartsWith("./", StringComparison.Ordinal)
                        ? GitRefName.RefsHeadsPrefix + merge[2..]
                        : GitRefName.RefsRemotesPrefix + merge;
                }

                Branches.SetSelectedText(mergeRef);
            }
        }

        Branches.Select();
    }

    protected override void OnClosed(EventArgs e)
    {
        _commitMessageManagerOwner?.Dispose();
        base.OnClosed(e);
    }

    private void InitializeStaticContent()
    {
        _NO_TRANSLATE_mergeStrategy.ItemsSource =
        new[]
        {
            "resolve",
            "recursive",
            "octopus",
            "ours",
            "subtree",
        };
        helpImageDisplayUserControl1.Image1 = Properties.Images.HelpCommandMerge.AdaptLightness();
        helpImageDisplayUserControl1.Image2 = Properties.Images.HelpCommandMergeFastForward.AdaptLightness();
    }

    private void OkClick(object? sender, EventArgs e)
    {
        // Preparing the merge message can run asynchronously with the window still open.
        if (!Ok.IsEnabled || !IsVisible)
        {
            return;
        }

        Ok.IsEnabled = false;
        this.InvokeAndForget(PerformMergeAsync);

        return;

        async Task PerformMergeAsync()
        {
            TemporaryFileExport? preparedMessage = null;
            try
            {
                // Native message preparation yields to the dispatcher. Keep the confirmed input together.
                IGitUICommands commands = UICommands;
                IGitModule module = commands.Module;
                string branch = Branches.GetSelectedText();
                bool useFastForward = fastForward.IsChecked == true;
                bool useSquash = squash.IsChecked == true;
                bool stopBeforeCommit = noCommit.IsChecked == true;
                string strategy = _NO_TRANSLATE_mergeStrategy.Text ?? string.Empty;
                bool allowUnrelated = allowUnrelatedHistories.IsChecked == true;
                string? customMessage = addMergeMessage.IsChecked == true ? mergeMessage.Text ?? string.Empty : null;
                int? numberOfLogMessages = addLogMessages.IsChecked == true ? Convert.ToInt32(nbMessages.Value) : null;

                IDetachedSettings detachedSettings = module.GetEffectiveSettings().Detached();
                detachedSettings.NoFastForwardMerge = noFastForward.IsChecked == true;
                AppSettings.DontCommitMerge.Value = stopBeforeCommit;

                bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforeMerge, this);
                if (!success || !IsVisible)
                {
                    return;
                }

                string? mergeMessagePath = null;
                if (customMessage is not null)
                {
                    // [!] Do not reset the last commit message stored in AppSettings.LastCommitMessage
                    // Use a Git-directory sibling so configured host Git can read the staged message from Flatpak.
                    preparedMessage = new TemporaryFileExport("MERGE_MSG", module.WorkingDirGitDir);
                    _commitMessageManager = new CommitMessageManager(
                        _commitMessageManagerOwner,
                        Path.GetDirectoryName(preparedMessage.FileName)!,
                        module.CommitEncoding);
                    await _commitMessageManager.WriteCommitMessageToFileAsync(
                        customMessage,
                        CommitMessageType.Merge,
                        usingCommitTemplate: false,
                        ensureCommitMessageSecondLineEmpty: false);
                    mergeMessagePath = _commitMessageManager.MergeMessagePath;
                    if (!IsVisible || !File.Exists(mergeMessagePath))
                    {
                        return;
                    }
                }

                ArgumentString command = Commands.MergeBranch(
                    branch,
                    useFastForward,
                    useSquash,
                    stopBeforeCommit,
                    strategy,
                    allowUnrelated,
                    mergeMessagePath,
                    module.GetPathForGitExecution,
                    numberOfLogMessages);
                success = FormProcess.ShowDialog(
                    this,
                    commands,
                    arguments: command,
                    module.WorkingDir,
                    input: null,
                    useDialogSettings: true,
                    out string commandOutput);

                bool wasConflict = MergeConflictHandler.HandleMergeConflicts(
                    commands,
                    this,
                    offerCommit: !stopBeforeCommit)
                    || module.CanContinueAction(commandOutput);

                if (success || wasConflict)
                {
                    ScriptsRunner.RunEventScripts(ScriptEvent.AfterMerge, this);
                    commands.RepoChangedNotifier.Notify();

                    // git merge --squash stages the changes without creating a commit.
                    // When the user has not checked "Do not commit", open the commit
                    // dialog so the staged changes can be committed, pre-filled with
                    // the merge message if one was entered.
                    bool shouldOpenCommitDialogAfterSquash = success && useSquash && !stopBeforeCommit;
                    if (shouldOpenCommitDialogAfterSquash && IsVisible)
                    {
                        commands.StartCommitDialog(this, customMessage, showOnlyWhenChanges: true);
                    }

                    Close();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBoxes.ShowError(this, ex.Message, TranslatedStrings.Error);
            }
            finally
            {
                preparedMessage?.Dispose();
                if (IsVisible)
                {
                    Ok.IsEnabled = true;
                }
            }
        }
    }

    private void NonDefaultMergeStrategy_CheckedChanged(object? sender, EventArgs e)
    {
        bool visible = NonDefaultMergeStrategy.IsChecked == true;
        _NO_TRANSLATE_mergeStrategy.IsVisible = visible;
        strategyHelp.IsVisible = visible;

        if (advanced.IsChecked != true)
        {
            _NO_TRANSLATE_mergeStrategy.Text = string.Empty;
        }
    }

    private void strategyHelp_LinkClicked(object? sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(
            GitUI.UserManual.UserManual.UrlFor("branches", "advanced-merge-options"));
    }

    private void advanced_CheckedChanged(object? sender, EventArgs e)
    {
        advancedPanel.IsVisible = advanced.IsChecked == true;
        NonDefaultMergeStrategy_CheckedChanged(this, EventArgs.Empty);

        if (advanced.IsChecked != true)
        {
            NonDefaultMergeStrategy.IsChecked = false;
            squash.IsChecked = false;
            allowUnrelatedHistories.IsChecked = false;
            addMergeMessage.IsChecked = false;
        }
    }

    private void fastForward_CheckedChanged(object? sender, EventArgs e)
    {
        if (fastForward.IsChecked == true)
        {
            helpImageDisplayUserControl1.IsOnHoverShowImage2 = true;
        }
    }

    private void noFastForward_CheckedChanged(object? sender, EventArgs e)
    {
        bool isChecked = noFastForward.IsChecked == true;
        helpImageDisplayUserControl1.IsOnHoverShowImage2 = !isChecked;
        squash.IsEnabled = !isChecked;

        if (isChecked)
        {
            squash.IsChecked = false;
        }
    }

    private void addMessages_CheckedChanged(object? sender, EventArgs e)
    {
        bool isChecked = addLogMessages.IsChecked == true;
        nbMessages.IsEnabled = isChecked;
        DetailedSettings.AddMergeLogMessages[Module.GetEffectiveSettings()] = isChecked;
    }

    private void addMergeMessage_CheckedChanged(object? sender, EventArgs e)
    {
        mergeMessage.IsEnabled = addMergeMessage.IsChecked == true;
    }

    private void nbMessages_ValueChanged(object? sender, EventArgs e)
    {
        DetailedSettings.MergeLogMessagesCount[Module.GetEffectiveSettings()] = Convert.ToInt32(nbMessages.Value);
    }
}
