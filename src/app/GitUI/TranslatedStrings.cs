using GitCommands;
using GitExtensions.Extensibility.Translations;
using ResourceManager;

namespace GitUI;

internal sealed class TranslatedStrings : Translate
{
    private readonly TranslationString _connectBuildServer = new("""
        The repository at {0} requests a connection to this build server:

        {1}

        Connecting may send your access token or Windows credentials to this server. Allow this connection for this repository until you close the current Git Extensions window?
        """);
    private readonly TranslationString _done = new("Done");
    private readonly TranslationString _error = new("Error");
    private readonly TranslationString _warning = new("Warning");
    private readonly TranslationString _yes = new("Yes");
    private readonly TranslationString _no = new("No");
    private readonly TranslationString _okText = new("OK");
    private readonly TranslationString _cancelText = new("Cancel");
    private readonly TranslationString _closeText = new("Close");
    private readonly TranslationString _dontShowAgain = new("&Don't show me this message again");

    private readonly TranslationString _buttonCheckoutBranch = new("Checkout branch");
    private readonly TranslationString _buttonContinue = new("Continue");
    private readonly TranslationString _buttonCreateBranch = new("Create branch");
    private readonly TranslationString _buttonIgnore = new("Ignore");
    private readonly TranslationString _buttonPush = new("&Push");
    private readonly TranslationString _buttonReportBug = new("Report bug!");
    private readonly TranslationString _buttonViewDetails = new("View details");

    private readonly TranslationString _containedInCurrentCommitText = new("'{0}' is contained in the currently selected commit");
    private readonly TranslationString _containedInBranchesText = new("Contained in branches:");
    private readonly TranslationString _containedInNoBranchText = new("Contained in no branch");
    private readonly TranslationString _containedInTagsText = new("Contained in tags:");
    private readonly TranslationString _containedInNoTagText = new("Contained in no tag");
    private readonly TranslationString _invisibleCommitText = new("'{0}' is not currently visible");
    private readonly TranslationString _addUpstreamRemote = new("Add upstream remote");
    private readonly TranslationString _viewPullRequest = new("View pull requests");
    private readonly TranslationString _createPullRequest = new("Create pull request");
    private readonly TranslationString _forkCloneRepo = new("Fork or clone a repository");
    private readonly TranslationString _branchText = new("Branch");
    private readonly TranslationString _branchesText = new("Branches");
    private readonly TranslationString _remotesText = new("Remotes");
    private readonly TranslationString _tagsText = new("Tags");
    private readonly TranslationString _stashesText = new("Stashes");
    private readonly TranslationString _submodulesText = new("Submodules");
    private readonly TranslationString _worktreesText = new("Worktrees");
    private readonly TranslationString _bisectText = new("Bisect");
    private readonly TranslationString _bodyNotLoaded = new("\n\nFull message text is not present in older commits.\nSelect this commit to populate the full message.");
    private readonly TranslationString _searchingFor = new("Searching for: ");
    private readonly TranslationString _loadingDataText = new("Loading data...");
    private readonly TranslationString _uninterestingDiffOmitted = new("Uninteresting diff hunks are omitted.");
    private readonly TranslationString _openReport = new("Open report");
    private readonly TranslationString _noResultsFound = new("<No results found>");
    private readonly TranslationString _local = new("Local");
    private readonly TranslationString _tag = new("Tag");
    private readonly TranslationString _remote = new("Remote");
    private readonly TranslationString _openWithGitExtensions = new("&Open with Git Extensions");
    private readonly TranslationString _contScrollToNextFileOnlyWithAlt = new("Enable automatic continuous scroll (without ALT button)");
    private readonly TranslationString _noRevision = new("No revision");

    private readonly TranslationString _authored = new("authored");
    private readonly TranslationString _committed = new("committed");
    private readonly TranslationString _authoredAndCommitted = new("authored and committed");
    private readonly TranslationString _markBisectAsGood = new("Marked as good in bisect");
    private readonly TranslationString _markBisectAsBad = new("Marked as bad in bisect");

    private readonly TranslationString _errorCaptionFailedDeleteFile = new("Failed to delete file");
    private readonly TranslationString _errorCaptionFailedDeleteFolder = new("Failed to delete directory");
    private readonly TranslationString _errorCaptionNotOnBranch = new("Not on a branch");

    private readonly TranslationString _isLocalBranch = new("is a local branch");
    private readonly TranslationString _isRemoteBranch = new("is a remote branch");
    private readonly TranslationString _isTag = new("is a tag");
    private readonly TranslationString _isTrackedBy_Branch_AheadBehind = new("is tracked by [{0}]   {1}");
    private readonly TranslationString _isTracking_Remote = new("is tracking [{0}]");
    private readonly TranslationString _wasTracking_Remote = new("was tracking [{0}], but the remote is gone");

    private readonly TranslationString _mainInstructionNotOnBranch = new("You are not working on a branch");

    private readonly TranslationString _noBranch = new("no branch");
    private readonly TranslationString _removeSelectedInvalidRepository = new("Remove the selected invalid repository");
    private readonly TranslationString _removeAllInvalidRepositories = new("Remove all {0} invalid repositories");
    private readonly TranslationString _open = new("Open");
    private readonly TranslationString _directoryIsNotAValidRepository = new("The selected item is not a valid git repository.");

    private readonly TranslationString _sortBy = new("&Sort by");
    private readonly TranslationString _sortGroupBy = new("&Sort and group by");
    private readonly TranslationString _sortOrder = new("&Sort order");

    private readonly TranslationString _diffSelectedWithRememberedFile = new("&Diff with \"{0}\"");
    private readonly TranslationString _diffWithParent = new("Diff with A ");
    private readonly TranslationString _diffBaseWith = new("Diff BASE with");
    private readonly TranslationString _diffRange = new("Range diff");
    private readonly TranslationString _combinedDiff = new("Combined diff");

    private readonly TranslationString _showDiffForAllParentsText = new("Show file differences for all parents in browse dialog");
    private readonly TranslationString _showDiffForAllParentsTooltip = new(@"Show all differences between the selected commits, not limiting to only one difference.

- For a single selected commit, show the difference with its parent commit.
- For a single selected merge commit, show the difference with all parents.
- For two selected commits with a common ancestor (BASE), show the difference
between the commits as well as the difference from BASE to the selected commits.
See documentation for more details about icons and range diffs.
- For multiple selected commits (up to four), show the difference for
all the first selected with the last selected commit.
- For more than four selected commits, show the difference from the first to
the last selected commit.");

    private readonly TranslationString _stageSelectedLines = new("Stage selected line(s)");
    private readonly TranslationString _unstageSelectedLines = new("Unstage selected line(s)");
    private readonly TranslationString _stageHunk = new("Stage hunk");
    private readonly TranslationString _unstageHunk = new("Unstage hunk");
    private readonly TranslationString _resetSelectedLines = new("Reset selected line(s)");
    private readonly TranslationString _resetSelectedLinesConfirmation = new("Are you sure you want to reset the changes to the selected lines?");
    private readonly TranslationString _resetHunk = new("Reset hunk");
    private readonly TranslationString _resetHunkConfirmation = new("Are you sure you want to reset the changes in the hunk?");
    private readonly TranslationString _resetChangesCaption = new("Reset changes");

    private readonly TranslationString _rotInactive = new("[ Inactive ]");

    private readonly TranslationString _argumentsText = new("Arguments");
    private readonly TranslationString _commandText = new("Command");
    private readonly TranslationString _exitCodeText = new("Exit code");
    private readonly TranslationString _workingDirectoryText = new("Working directory");
    private readonly TranslationString _reportBugText = new("If you think this was caused by Git Extensions, you can report a bug for the team to investigate.");
    private readonly TranslationString _reportIssueDescription = new($"for the team to investigate - if you think this was caused by {AppSettings.ApplicationName}");
    private readonly TranslationString _externalErrorDescription = new("error from git or from other external application");

    private readonly TranslationString _filterFileInGrid = new("Filter file in &grid");

    private readonly TranslationString _remoteInError = new("{0}\n\nRemote: {1}");

    private readonly TranslationString _noChanges = new("No changes");

    private readonly TranslationString _settingsTypeToFind = new("Type to find");

    // FormRevisionFilter
    private readonly TranslationString _since = new("Since");
    private readonly TranslationString _until = new("Until");
    private readonly TranslationString _author = new("Author");
    private readonly TranslationString _committer = new("Committer");
    private readonly TranslationString _message = new("Message");
    private readonly TranslationString _diffContent = new("Diff contains");
    private readonly TranslationString _pathFilter = new("Path filter");
    private readonly TranslationString _showOnlyFirstParent = new("Show only first parent");
    private readonly TranslationString _showReflog = new("Show reflog");
    private readonly TranslationString _showReflogTooltip = new("Show all reflog references");
    private readonly TranslationString _showCurrentBranchOnly = new("Show current branch only");
    private readonly TranslationString _simplifyByDecoration = new("Simplify by decoration");

    private readonly TranslationString _stashDropConfirmTitle = new("Drop Stash Confirmation");
    private readonly TranslationString _cannotBeUndone = new("This action cannot be undone.");
    private readonly TranslationString _areYouSure = new("Are you sure you want to drop the stash? This action cannot be undone.");

    private readonly TranslationString _switchWorktreeConfirmation = new("Switch to worktree at {0}?");
    private readonly TranslationString _switchWorktreeCaption = new("Open worktree");
    private readonly TranslationString _deleteWorktreeConfirmation = new("Are you sure you want to delete the worktree at {0}?");
    private readonly TranslationString _deleteWorktreeCaption = new("Delete worktree");
    private readonly TranslationString _deleteWorktreeFailed = new("Failed to delete worktree: {0}");
    private readonly TranslationString _deleteMainWorktreeRefused = new("{0} is the main worktree of the repository.\n\nDeleting it would delete the repository itself, with all of its branches and stashes, so git refuses to remove it as well.");
    private readonly TranslationString _deleteWorktreesConfirmation = new("Are you sure you want to delete these {0} worktrees?\n\n{1}");
    private readonly TranslationString _deleteWorktreesKept = new("These worktrees are kept:\n\n{0}");
    private readonly TranslationString _deleteWorktreesCaption = new("Delete worktrees");
    private readonly TranslationString _worktreeKeptMain = new("{0} (main worktree)");
    private readonly TranslationString _worktreeKeptCurrent = new("{0} (current worktree)");
    private readonly TranslationString _worktreeKeptContains = new("{0} (contains the kept worktree {1})");
    private readonly TranslationString _worktreeNotListed = new("git no longer lists it as a worktree");
    private readonly TranslationString _worktreeMissing = new("Its directory is missing");
    private readonly TranslationString _worktreeContainsNotDeleted = new("It contains {0}, which was not deleted");
    private readonly TranslationString _worktreeKeptOtherRepository = new("{0} (its .git file does not point into this repository)");
    private readonly TranslationString _worktreeKeptMissing = new("{0} (missing, use Prune worktrees)");
    private readonly TranslationString _worktreeKeptLocked = new("{0} (locked)");
    private readonly TranslationString _worktreeKeptLockedWithReason = new("{0} (locked: {1})");
    private readonly TranslationString _worktreesMore = new("...and {0} more");

    private readonly TranslationString _createWorktree = new("Create worktree...");
    private readonly TranslationString _pruneWorktrees = new("Prune worktrees");
    private readonly TranslationString _manageWorktrees = new("Manage worktrees...");
    private readonly TranslationString _worktreeDirectoryNotFound = new("Worktree directory does not exist: {0}");
    private readonly TranslationString _worktreeLocked = new("Locked");
    private readonly TranslationString _worktreeLockedWithReason = new("Locked: {0}");
    private readonly TranslationString _worktreePrunable = new("Prunable: {0}");
    private readonly TranslationString _branchCheckedOutInWorktree = new("Checked out in worktree {0}");

    private readonly TranslationString _nonexistingGitRevision = new("Git revision does not exist");
    private readonly TranslationString _ignoringReference = new("\"{0}\" is not a Git revision and will be ignored.");

    private readonly TranslationString _errorPuTTYNotFound = new("SSH agent could not be found");
    private readonly TranslationString _errorSshKeyNotFound = new("SSH key file could not be found");
    private readonly TranslationString _errorSshPuTTYInstalled = new("Is PuTTY installed?");
    private readonly TranslationString _errorSshPuTTYNotConfigured = new("PuTTY is not configured as SSH client");
    private readonly TranslationString _errorSshPuTTYWhereConfigure = new("SSH client can be configured in Settings > SSH.");

    // Dubious ownership popup
    private readonly TranslationString _gitSecurityError = new("Git security error");
    private readonly TranslationString _gitDubiousOwnershipHeader = new("Do you want to trust this repository by adding a security exception?");
    private readonly TranslationString _gitDubiousOwnershipText = new(@"Git detected a security problem that prevents opening the repository.
Git-tracked directories are considered unsafe if they are owned by someone other than the current user.

To be able to open this repository, you need to either:
- add a security exception for the repository to make git trust it, or
- correct the ownership of the repository.");
    private readonly TranslationString _gitDubiousOwnershipTrustRepository = new("Trust this repository");
    private readonly TranslationString _gitDubiousOwnershipOpenRepositoryFolder = new("Open repository in Explorer");
    private readonly TranslationString _gitDubiousOwnershipSeeGitCommandOutput = new("See git command output...");
    private readonly TranslationString _gitDubiousOwnershipHideGitCommandOutput = new("Hide git command output...");

    private readonly TranslationString _seeErrorMessage = new("See error message...");
    private readonly TranslationString _hideErrorMessage = new("Hide error message...");
    private readonly TranslationString _reportIssue = new("Report the issue");
    private readonly TranslationString _reportReproducedIssueDescription = new("If you can consistently reproduce the issue, please report it.");
    private readonly TranslationString _restartApplication = new($"Restart {AppSettings.ApplicationName}");
    private readonly TranslationString _restartApplicationDescription = new("Usually restarting the application solves the issue.\r\nSometimes Windows may need to be restarted too.");
    private readonly TranslationString _failedToLoadAnAssembly = new("Failed to load an assembly");
    private readonly TranslationString _failedToLoadFileOrAssemblyFormat = new("Could not load file or assembly '{0}'.");
    private readonly TranslationString _failedToLoadFileOrAssemblyText = new("Most of the times the error is temporary, likely caused by Windows Update.");
    private readonly TranslationString _notConfigured = new("{0} not configured");

    private readonly TranslationString _failedToLoadPlugin = new("Plugin loading failure");
    private readonly TranslationString _failedToLoadPluginPopupText = new(@"Fail to load a plugin. Error:

{0}

Copy error details to clipboard?");

    // public only because of FormTranslate
    public TranslatedStrings()
    {
        Translator.Translate(this, AppSettings.CurrentTranslation);
    }

    private static Lazy<TranslatedStrings> _instance = new();

    public static void Reinitialize()
    {
        if (_instance.IsValueCreated)
        {
            _instance = new();
        }
    }

    /// <summary>
    ///  Confirmation for a build server supplied by a repository.
    /// </summary>
    public static string ConnectBuildServer => _instance.Value._connectBuildServer.Text;

    public static string Done => _instance.Value._done.Text;
    public static string Error => _instance.Value._error.Text;
    public static string Warning => _instance.Value._warning.Text;
    public static string Yes => _instance.Value._yes.Text;
    public static string No => _instance.Value._no.Text;
    public static string OK => _instance.Value._okText.Text;
    public static string Cancel => _instance.Value._cancelText.Text;
    public static string Close => _instance.Value._closeText.Text;
    public static string DontShowAgain => _instance.Value._dontShowAgain.Text;

    public static string ButtonContinue => _instance.Value._buttonContinue.Text;
    public static string ButtonCheckoutBranch => _instance.Value._buttonCheckoutBranch.Text;
    public static string ButtonCreateBranch => _instance.Value._buttonCreateBranch.Text;
    public static string ButtonIgnore => _instance.Value._buttonIgnore.Text;
    public static string ButtonPush => _instance.Value._buttonPush.Text;
    public static string ButtonReportBug => _instance.Value._buttonReportBug.Text;
    public static string ButtonViewDetails => _instance.Value._buttonViewDetails.Text;

    public static string ContainedInCurrentCommit => _instance.Value._containedInCurrentCommitText.Text;
    public static string ContainedInBranches => _instance.Value._containedInBranchesText.Text;
    public static string ContainedInNoBranch => _instance.Value._containedInNoBranchText.Text;
    public static string ContainedInTags => _instance.Value._containedInTagsText.Text;
    public static string ContainedInNoTag => _instance.Value._containedInNoTagText.Text;
    public static string InvisibleCommit => _instance.Value._invisibleCommitText.Text;

    public static string CreatePullRequest => _instance.Value._createPullRequest.Text;
    public static string ForkCloneRepo => _instance.Value._forkCloneRepo.Text;
    public static string ViewPullRequest => _instance.Value._viewPullRequest.Text;
    public static string AddUpstreamRemote => _instance.Value._addUpstreamRemote.Text;

    public static string Branch => _instance.Value._branchText.Text;
    public static string Branches => _instance.Value._branchesText.Text;
    public static string Remotes => _instance.Value._remotesText.Text;
    public static string Tags => _instance.Value._tagsText.Text;
    public static string Stashes => _instance.Value._stashesText.Text;
    public static string Submodules => _instance.Value._submodulesText.Text;
    public static string Worktrees => _instance.Value._worktreesText.Text;
    public static string Bisect => _instance.Value._bisectText.Text;

    public static string BodyNotLoaded => _instance.Value._bodyNotLoaded.Text;
    public static string SearchingFor => _instance.Value._searchingFor.Text;

    public static string LoadingData => _instance.Value._loadingDataText.Text;
    public static string UninterestingDiffOmitted => _instance.Value._uninterestingDiffOmitted.Text;
    public static string NoResultsFound => _instance.Value._noResultsFound.Text;
    public static string Local => _instance.Value._local.Text;
    public static string Tag => _instance.Value._tag.Text;
    public static string Remote => _instance.Value._remote.Text;
    public static string OpenWithGitExtensions => _instance.Value._openWithGitExtensions.Text;
    public static string FilterFileInGrid => _instance.Value._filterFileInGrid.Text;
    public static string ContScrollToNextFileOnlyWithAlt => _instance.Value._contScrollToNextFileOnlyWithAlt.Text;
    public static string NoRevision => _instance.Value._noRevision.Text;

    public static string OpenReport => _instance.Value._openReport.Text;

    public static string Authored => _instance.Value._authored.Text;
    public static string Committed => _instance.Value._committed.Text;
    public static string AuthoredAndCommitted => _instance.Value._authoredAndCommitted.Text;

    public static string MarkBisectAsGood => _instance.Value._markBisectAsGood.Text;
    public static string MarkBisectAsBad => _instance.Value._markBisectAsBad.Text;

    public static string ErrorCaptionFailedDeleteFile => _instance.Value._errorCaptionFailedDeleteFile.Text;
    public static string ErrorCaptionFailedDeleteFolder => _instance.Value._errorCaptionFailedDeleteFolder.Text;
    public static string ErrorCaptionNotOnBranch => _instance.Value._errorCaptionNotOnBranch.Text;

    public static string ErrorFileNotFound => _instance.Value._errorPuTTYNotFound.Text;
    public static string ErrorSshKeyNotFound => _instance.Value._errorSshKeyNotFound.Text;
    public static string ErrorSshPuTTYInstalled => _instance.Value._errorSshPuTTYInstalled.Text;
    public static string ErrorSshPuTTYNotConfigured => _instance.Value._errorSshPuTTYNotConfigured.Text;
    public static string ErrorSshPuTTYWhereConfigure => _instance.Value._errorSshPuTTYWhereConfigure.Text;

    public static string IsLocalBranch => _instance.Value._isLocalBranch.Text;
    public static string IsRemoteBranch => _instance.Value._isRemoteBranch.Text;
    public static string IsTag => _instance.Value._isTag.Text;
    public static string IsTrackedBy_Branch_AheadBehind => _instance.Value._isTrackedBy_Branch_AheadBehind.Text;
    public static string IsTracking_Remote => _instance.Value._isTracking_Remote.Text;
    public static string WasTracking_Remote => _instance.Value._wasTracking_Remote.Text;

    public static string ErrorInstructionNotOnBranch => _instance.Value._mainInstructionNotOnBranch.Text;

    public static string NoBranch => _instance.Value._noBranch.Text;
    public static string RemoveSelectedInvalidRepository => _instance.Value._removeSelectedInvalidRepository.Text;
    public static string RemoveAllInvalidRepositories => _instance.Value._removeAllInvalidRepositories.Text;
    public static string Open => _instance.Value._open.Text;
    public static string DirectoryInvalidRepository => _instance.Value._directoryIsNotAValidRepository.Text;

    public static string SortBy => _instance.Value._sortBy.Text;
    public static string SortGroupBy => _instance.Value._sortGroupBy.Text;
    public static string SortOrder => _instance.Value._sortOrder.Text;

    public static string DiffSelectedWithRememberedFile => _instance.Value._diffSelectedWithRememberedFile.Text;
    public static string DiffWithParent => _instance.Value._diffWithParent.Text;
    public static string DiffBaseWith => _instance.Value._diffBaseWith.Text;
    public static string DiffRange => _instance.Value._diffRange.Text;
    public static string CombinedDiff => _instance.Value._combinedDiff.Text;
    public static string ShowDiffForAllParentsText => _instance.Value._showDiffForAllParentsText.Text;
    public static string ShowDiffForAllParentsTooltip => _instance.Value._showDiffForAllParentsTooltip.Text;

    public static string StageSelectedLines => _instance.Value._stageSelectedLines.Text;
    public static string UnstageSelectedLines => _instance.Value._unstageSelectedLines.Text;
    public static string StageHunk => _instance.Value._stageHunk.Text;
    public static string UnstageHunk => _instance.Value._unstageHunk.Text;
    public static string ResetSelectedLines => _instance.Value._resetSelectedLines.Text;
    public static string ResetSelectedLinesConfirmation => _instance.Value._resetSelectedLinesConfirmation.Text;
    public static string ResetHunk => _instance.Value._resetHunk.Text;
    public static string ResetHunkConfirmation => _instance.Value._resetHunkConfirmation.Text;
    public static string ResetChangesCaption => _instance.Value._resetChangesCaption.Text;

    public static string Inactive => _instance.Value._rotInactive.Text;

    public static string Arguments => _instance.Value._argumentsText.Text;
    public static string Command => _instance.Value._commandText.Text;
    public static string ExitCode => _instance.Value._exitCodeText.Text;
    public static string WorkingDirectory => _instance.Value._workingDirectoryText.Text;
    public static string ReportBug => _instance.Value._reportBugText.Text;
    public static string ReportIssueDescription => _instance.Value._reportIssueDescription.Text;
    public static string ExternalErrorDescription => _instance.Value._externalErrorDescription.Text;

    public static string RemoteInError => _instance.Value._remoteInError.Text;
    public static string NoChanges => _instance.Value._noChanges.Text;

    public static string SettingsTypeToFind => _instance.Value._settingsTypeToFind.Text;

    public static string Since = _instance.Value._since.Text;
    public static string Until = _instance.Value._until.Text;
    public static string Author = _instance.Value._author.Text;
    public static string Committer = _instance.Value._committer.Text;
    public static string Message = _instance.Value._message.Text;
    public static string DiffContent = _instance.Value._diffContent.Text;
    public static string PathFilter = _instance.Value._pathFilter.Text;
    public static string ShowOnlyFirstParent = _instance.Value._showOnlyFirstParent.Text;
    public static string ShowReflog = _instance.Value._showReflog.Text;
    public static string ShowReflogTooltip = _instance.Value._showReflogTooltip.Text;
    public static string ShowCurrentBranchOnly = _instance.Value._showCurrentBranchOnly.Text;
    public static string SimplifyByDecoration = _instance.Value._simplifyByDecoration.Text;

    #region Scripts

    private readonly TranslationString _scriptConfirmExecuteText = new("Do you want to execute script");
    private readonly TranslationString _scriptRememberTarget = new("&Don't ask again for this script and target until restart");
    private readonly TranslationString _scriptConfirmOpenTarget = new("""
        This script wants to open the following target:

        {0}

        Opening it may run a program on your computer. Open it anyway?
        """);
    private readonly TranslationString _scriptErrorCantFindText = new("Unable to find script");
    private readonly TranslationString _scriptErrorFailedToExecuteText = new("Failed to execute script");
    private readonly TranslationString _scriptErrorOptionWithoutRevisionGridText = new("option is only supported when invoked from the revision grid");
    private readonly TranslationString _scriptErrorOptionWithoutRevisionText = new("A valid revision is required to substitute the argument options");
    private readonly TranslationString _scriptText = new("Script");
    private readonly TranslationString _scriptUserInputCaption = new("User input for script '{0}'");
    private readonly TranslationString _scriptUserCanceledRun = new("Script not started.");

    public static string ScriptConfirmExecute => _instance.Value._scriptConfirmExecuteText.Text;

    /// <summary>
    ///  Confirmation for opening a script target outside the browser link policy.
    /// </summary>
    public static string ScriptConfirmOpenTarget => _instance.Value._scriptConfirmOpenTarget.Text;

    /// <summary>
    ///  Limits approval to the current application session.
    /// </summary>
    public static string ScriptRememberTarget => _instance.Value._scriptRememberTarget.Text;
    public static string ScriptErrorCantFind => _instance.Value._scriptErrorCantFindText.Text;
    public static string ScriptErrorFailedToExecute => _instance.Value._scriptErrorFailedToExecuteText.Text;
    public static string ScriptErrorOptionWithoutRevisionGridText => _instance.Value._scriptErrorOptionWithoutRevisionGridText.Text;
    public static string ScriptErrorOptionWithoutRevisionText => _instance.Value._scriptErrorOptionWithoutRevisionText.Text;
    public static string ScriptText => _instance.Value._scriptText.Text;
    public static string ScriptUserInputCaption => _instance.Value._scriptUserInputCaption.Text;
    public static string ScriptUserCanceledRun => _instance.Value._scriptUserCanceledRun.Text;

    #endregion

    public static string StashDropConfirmTitle => _instance.Value._stashDropConfirmTitle.Text;
    public static string CannotBeUndone => _instance.Value._cannotBeUndone.Text;
    public static string AreYouSure => _instance.Value._areYouSure.Text;

    public static string SwitchWorktreeConfirmation => _instance.Value._switchWorktreeConfirmation.Text;
    public static string SwitchWorktreeCaption => _instance.Value._switchWorktreeCaption.Text;
    public static string DeleteWorktreeConfirmation => _instance.Value._deleteWorktreeConfirmation.Text;
    public static string DeleteWorktreeCaption => _instance.Value._deleteWorktreeCaption.Text;
    public static string DeleteWorktreeFailed => _instance.Value._deleteWorktreeFailed.Text;
    public static string DeleteMainWorktreeRefused => _instance.Value._deleteMainWorktreeRefused.Text;
    public static string DeleteWorktreesConfirmation => _instance.Value._deleteWorktreesConfirmation.Text;
    public static string DeleteWorktreesKept => _instance.Value._deleteWorktreesKept.Text;
    public static string DeleteWorktreesCaption => _instance.Value._deleteWorktreesCaption.Text;
    public static string WorktreeKeptMain => _instance.Value._worktreeKeptMain.Text;
    public static string WorktreeKeptCurrent => _instance.Value._worktreeKeptCurrent.Text;
    public static string WorktreeKeptContains => _instance.Value._worktreeKeptContains.Text;
    public static string WorktreeNotListed => _instance.Value._worktreeNotListed.Text;
    public static string WorktreeMissing => _instance.Value._worktreeMissing.Text;
    public static string WorktreeContainsNotDeleted => _instance.Value._worktreeContainsNotDeleted.Text;
    public static string WorktreeKeptOtherRepository => _instance.Value._worktreeKeptOtherRepository.Text;
    public static string WorktreeKeptMissing => _instance.Value._worktreeKeptMissing.Text;
    public static string WorktreeKeptLocked => _instance.Value._worktreeKeptLocked.Text;
    public static string WorktreeKeptLockedWithReason => _instance.Value._worktreeKeptLockedWithReason.Text;
    public static string WorktreesMore => _instance.Value._worktreesMore.Text;

    public static string CreateWorktree => _instance.Value._createWorktree.Text;
    public static string PruneWorktrees => _instance.Value._pruneWorktrees.Text;
    public static string ManageWorktrees => _instance.Value._manageWorktrees.Text;
    public static string WorktreeDirectoryNotFound => _instance.Value._worktreeDirectoryNotFound.Text;
    public static string WorktreeLocked => _instance.Value._worktreeLocked.Text;
    public static string WorktreeLockedWithReason => _instance.Value._worktreeLockedWithReason.Text;
    public static string WorktreePrunable => _instance.Value._worktreePrunable.Text;
    public static string BranchCheckedOutInWorktree => _instance.Value._branchCheckedOutInWorktree.Text;
    public static string NonexistingGitRevision => _instance.Value._nonexistingGitRevision.Text;
    public static string IgnoringReference => _instance.Value._ignoringReference.Text;

    public static string GitSecurityError => _instance.Value._gitSecurityError.Text;
    public static string GitDubiousOwnershipHeader => _instance.Value._gitDubiousOwnershipHeader.Text;
    public static string GitDubiousOwnershipText => _instance.Value._gitDubiousOwnershipText.Text;
    public static string GitDubiousOwnershipTrustRepository => _instance.Value._gitDubiousOwnershipTrustRepository.Text;
    public static string GitDubiousOwnershipOpenRepositoryFolder => _instance.Value._gitDubiousOwnershipOpenRepositoryFolder.Text;
    public static string GitDubiousOwnershipSeeGitCommandOutput => _instance.Value._gitDubiousOwnershipSeeGitCommandOutput.Text;
    public static string GitDubiousOwnershipHideGitCommandOutput => _instance.Value._gitDubiousOwnershipHideGitCommandOutput.Text;

    public static string SeeErrorMessage => _instance.Value._seeErrorMessage.Text;
    public static string HideErrorMessage => _instance.Value._hideErrorMessage.Text;
    public static string ReportIssue => _instance.Value._reportIssue.Text;
    public static string ReportReproducedIssueDescription => _instance.Value._reportReproducedIssueDescription.Text;
    public static string RestartApplication => _instance.Value._restartApplication.Text;
    public static string RestartApplicationDescription => _instance.Value._restartApplicationDescription.Text;
    public static string FailedToLoadAnAssembly => _instance.Value._failedToLoadAnAssembly.Text;
    public static string FailedToLoadFileOrAssemblyFormat => _instance.Value._failedToLoadFileOrAssemblyFormat.Text;
    public static string FailedToLoadFileOrAssemblyText => _instance.Value._failedToLoadFileOrAssemblyText.Text;
    public static string NotConfigured => _instance.Value._notConfigured.Text;
    public static string FailedToLoadPlugin => _instance.Value._failedToLoadPlugin.Text;
    public static string FailedToLoadPluginPopupText => _instance.Value._failedToLoadPluginPopupText.Text;
}
