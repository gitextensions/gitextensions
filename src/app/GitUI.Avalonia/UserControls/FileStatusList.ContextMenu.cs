using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extended;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtUtils;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI;

partial class FileStatusList
{
    /* Mnemonics
        A Save as
        B Blame
        C Find in commit files, Commit submodule
        D Open with difftool
        E Edit, Reset submodule, Select all (on folder)
        F Find file
        G Filter in grid
        H History
        I Show in folder
        J
        K Skip worktree
        L Delete, Show "Find in commit files"
        M Move, Assume unchanged
        N Open temp
        O Open (on file), Open (submodule), Collapse all (folder)
        P Copy paths
        Q
        R Reset files
        S Stage, Sort and group by, Collapse root folders (file tree only)
        T Show in file tree, Stash submodule
        U Unstage, Update submodule
        V Open in VS
        W Open temp with
        X Add file to .git/info/exclude, Expand all (on folder)
        Y Cherry pick
        Z
        . Add file to .gitignore

        Without mnemonic but with hotkey
        - Open with

        Not important
        - Stop tracking this file
        - Reset chunk of file
        - Interactive add
    */
    private Action? _blame;
    private Action? _cherryPickChanges;
    private Action? _filterFileInGrid;
    private Action<bool>? _openInFileTreeTab_AsBlame;
    private Action? _refreshParent;
    private Action? _stage;
    private Action? _unstage;
    private Func<GitRevision?>? _getCurrentRevision;
    private Func<int>? _getLineNumber;
    private Func<string>? _getSelectedText;
    private Func<bool>? _getSupportLinePatching;
    private readonly CancellationTokenSequence _customDiffToolsSequence = new();
    private readonly IFindFilePredicateProvider _findFilePredicateProvider = new FindFilePredicateProvider();
    private readonly IFileStatusListContextMenuController _itemContextMenuController = new FileStatusListContextMenuController();
    private readonly CancellationTokenSequence _interactiveAddResetChunkSequence = new();

    // The native reset confirmation can dispatch a second reset from the same list.
    private bool _resetInProgress;
    private readonly RememberFileContextMenuController _rememberFileContextMenuController = RememberFileContextMenuController.Default;
    private readonly TranslationString _aiCaption = new("AI prompt");
    private readonly TranslationString _aiNoChanges = new("No changes found for the selected files.");
    private readonly TranslationString _aiPromptCopied = new("AI prompt with {0} chars copied to clipboard.");
    private readonly TranslationString _deleteSelectedFilesCaption = new("Delete");
    private readonly TranslationString _deleteSelectedFiles = new("Are you sure you want to delete the selected file(s)?");
    private readonly TranslationString _deleteFailed = new("Delete file failed");
    private readonly TranslationString _firstRevision = new("First: A ");
    private readonly TranslationString _multipleDescription = new("<multiple>");
    private readonly TranslationString _newName = new("New name");
    private readonly TranslationString _resetSelectedChangesText = new("Are you sure you want to reset all selected files to {0}?");
    private readonly TranslationString _saveFileFilterAllFiles = new("All files");
    private readonly TranslationString _saveFileFilterCurrentFormat = new("Current format");
    private readonly TranslationString _selectedRevision = new("Second: B ");
    private readonly TranslationString _stopTrackingFail = new("Fail to stop tracking the file '{0}'.");
    private readonly TranslationString _skipWorktreeToolTip = new("Hide already tracked files that will change but that you don\'t want to commit."
        + Environment.NewLine + "Suitable for some config files modified locally.");
    private readonly TranslationString _assumeUnchangedToolTip = new("Tell git to not check the status of this file for performance benefits."
        + Environment.NewLine + "Use this feature when a file is big and never change."
        + Environment.NewLine + "Git will never check if the file has changed that will improve status check performance.");

    private void AddFileToGitIgnore_Click(object sender, EventArgs e)
    {
        AddFileToIgnoreFile(localExclude: false);
    }

    private void AddFileToGitInfoExclude_Click(object sender, EventArgs e)
    {
        AddFileToIgnoreFile(localExclude: true);
    }

    private void AddFileToIgnoreFile(bool localExclude)
    {
        string[] paths = SelectedFolder is { Length: > 0 } selectedFolder
            ? [selectedFolder + "/"]
            : [.. SelectedItems.Select(item => item.Item.Name)];
        if (paths.Any(path => path.Contains('\r') || path.Contains('\n')))
        {
            MessageBoxes.ShowError(GetOwner(), "Git ignore rules cannot represent filenames containing line breaks.", TranslatedStrings.Error);
            return;
        }

        // Status names are literal even though the dialog also accepts manually entered Git patterns.
        string[] fileNames = [.. paths.Select(EscapeGitIgnorePath)];
        if (fileNames.Length > 0
            && TryGetUICommandsDirect(out IGitUICommands? commands)
            && commands.StartAddToGitIgnoreDialog(GetOwner(), localExclude, fileNames))
        {
            RequestRefresh();
        }

        return;

        static string EscapeGitIgnorePath(string path)
        {
            StringBuilder pattern = new("/");
            foreach (char character in path)
            {
                if (character is '\\' or '*' or '?' or '[' or ']' or ' ')
                {
                    pattern.Append('\\');
                }

                pattern.Append(character);
            }

            return pattern.ToString();
        }
    }

    private void AssumeUnchanged_Click(object sender, EventArgs e)
    {
        GitIndexPaths.AssumeUnchangedFiles(Module, SelectedItems.Items(), tsmiAssumeUnchanged.IsChecked);
        RequestRefresh();
    }

    /// <summary>
    ///  Binds worktree/index actions supplied by a staging consumer.
    /// </summary>
    public void BindContextMenu(Action refreshParent, bool canAutoRefresh, Action? stage, Action? unstage)
    {
        _refreshParent = refreshParent;
        _stage = stage;
        _unstage = unstage;
        btnRefresh.IsVisible = canAutoRefresh;
    }

    /// <summary>
    ///  Binds the stash-level cherry-pick action.
    /// </summary>
    public void BindContextMenu(Action cherryPickChanges, Func<bool> getSupportLinePatching)
    {
        _cherryPickChanges = cherryPickChanges;
        _getSupportLinePatching = getSupportLinePatching;
    }

    /// <summary>
    ///  Binds revision-diff actions supplied by the owning view.
    /// </summary>
    public void BindContextMenu(
        Action? blame,
        Action cherryPickChanges,
        Action filterFileInGrid,
        Action refreshParent,
        Action<bool>? openInFileTreeTab_AsBlame,
        Func<GitRevision?>? getCurrentRevision,
        Func<int> getLineNumber,
        Func<string>? getSelectedText,
        Func<bool> getSupportLinePatching)
    {
        _blame = blame;
        _cherryPickChanges = cherryPickChanges;
        _filterFileInGrid = filterFileInGrid;
        _openInFileTreeTab_AsBlame = openInFileTreeTab_AsBlame;
        _refreshParent = refreshParent;
        _getCurrentRevision = getCurrentRevision;
        _getLineNumber = getLineNumber;
        _getSelectedText = getSelectedText;
        _getSupportLinePatching = getSupportLinePatching;
    }

    private void Blame_Click(object sender, EventArgs e)
    {
        if (_blame is not null)
        {
            _blame();
        }
        else
        {
            StartFileHistoryDialog(showBlame: true);
        }
    }

    public void CancelLoadCustomDifftools()
    {
        _customDiffToolsSequence.CancelCurrent();
    }

    /// <summary>
    /// Return whether it is possible to reset to the first commit.
    /// </summary>
    /// <param name="parentId">The parent commit id.</param>
    /// <param name="selectedItems">The selected file status items.</param>
    /// <returns><see langword="true"/> if it is possible to reset to first id.</returns>
    private static bool CanResetToFirst(ObjectId parentId, IEnumerable<FileStatusItem> selectedItems)
    {
        return CanResetToSecond(parentId) || (parentId == ObjectId.IndexId && selectedItems.SecondIds().All(i => i == ObjectId.WorkTreeId));
    }

    /// <summary>
    /// Return whether it is possible to reset to the second (selected) commit.
    /// </summary>
    /// <param name="resetId">The selected commit id.</param>
    /// <returns><see langword="true"/> if it is possible to reset to first id.</returns>
    private static bool CanResetToSecond(ObjectId resetId) => !resetId.IsZeroOrArtificial;

    private void CherryPickChanges_Click(object sender, EventArgs e)
    {
        _cherryPickChanges?.Invoke();
    }

    private void CopyAiPromptToClipboard_Click(object sender, EventArgs e)
    {
        List<FileStatusItem> selectedItems = [.. SelectedItems];
        IGitModule module = Module;

        // Avalonia requires a live top level to resolve the clipboard before the asynchronous diff read.
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        ThreadHelper.FileAndForget(async () =>
            {
                StringBuilder prompt = new();
                SettingsSource effectiveSettings = module.GetEffectiveSettings();
                prompt.AppendLine(DetailedSettings.AiDiffPromptPrefix.ValueOrDefault(effectiveSettings));
                int lengthBeforeDiffs = prompt.Length;

                const int contextLinesForAi = 10;
                await DiffProvider.AppendDiffsAsync(prompt, selectedItems, module, contextLinesForAi);

                await this.SwitchToMainThreadAsync();

                if (prompt.Length == lengthBeforeDiffs)
                {
                    MessageBoxes.Show(GetOwner(), _aiNoChanges.Text, _aiCaption.Text, WinFormsShims.MessageBoxButtons.OK);
                    return;
                }

                prompt.Append(DetailedSettings.AiDiffPromptSuffix.ValueOrDefault(effectiveSettings));

                if (clipboard is not null)
                {
                    await clipboard.SetTextAsync(prompt.ToString());
                    MessageBoxes.Show(GetOwner(), string.Format(_aiPromptCopied.Text, prompt.Length), _aiCaption.Text, WinFormsShims.MessageBoxButtons.OK);
                }
            });
    }

    private void CommitSubmoduleChanges_Click(object sender, EventArgs e)
    {
        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        string[] submodules = [.. SelectedItems.Where(item => item.Item.IsSubmodule).Select(item => item.Item.Name).Distinct()];
        foreach (string name in submodules)
        {
            commands.WithWorkingDirectory(name.EnsureTrailingPathSeparator()).StartCommitDialog(GetOwner());
        }

        RequestRefresh();
    }

    private void DeleteFile_Click(object sender, EventArgs e)
    {
        FileStatusItem[] selected = [.. SelectedItems];
        if (selected.Length == 0)
        {
            return;
        }

        try
        {
            IGitModule module = Module;
            (string? Path, bool? IsDirectory)[] targets = [.. selected.Where(item => !item.Item.IsSubmodule)
                .Select(item =>
                {
                    string? path = _fullPathResolver.Resolve(item.Item.Name);
                    return (path, GetDirectoryState(path));
                })];
            if (MessageBoxes.Show(
                GetOwner(),
                _deleteSelectedFiles.Text,
                _deleteSelectedFilesCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Warning) != WinFormsShims.DialogResult.Yes)
            {
                return;
            }

            try
            {
                // The native confirmation can dispatch file changes before it returns.
                foreach ((string? path, bool? isDirectory) in targets)
                {
                    if (GetDirectoryState(path) != isDirectory)
                    {
                        throw new IOException($"The selected path changed while the delete confirmation was open.{Environment.NewLine}{path}");
                    }
                }

                StoreNextItemToSelect();

                // If any file is staged, it must be unstaged
                GitIndexPaths.BatchUnstageFiles(module, selected
                    .Where(item => item.Item.Staged == StagedStatus.Index)
                    .Select(item => item.Item));
                foreach ((string? path, bool? isDirectory) in targets)
                {
                    if (isDirectory is true && Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: true);
                    }
                    else if (isDirectory is false && File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }
            finally
            {
                RequestRefresh();
            }
        }
        catch (Exception exception)
        {
            MessageBoxes.Show(
                GetOwner(),
                _deleteFailed.Text + Environment.NewLine + exception.Message,
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
        }

        return;

        static bool? GetDirectoryState(string? path)
        {
            if (Directory.Exists(path))
            {
                return true;
            }

            return File.Exists(path) ? false : null;
        }
    }

    /// <summary>
    /// Provide a description for the first selected or parent to the "primary" selected last.
    /// </summary>
    /// <returns>A description of the selected parent.</returns>
    private string? DescribeRevisions(List<GitRevision> parents)
    {
        return parents.Count switch
        {
            1 => GetDescriptionForRevision(parents[0]?.ObjectId ?? default(ObjectId)),
            > 1 => _multipleDescription.Text,
            _ => null
        };
    }

    private void DiffFirstToLocal_Click(object? sender, EventArgs e)
        => OpenFilesWithDiffTool(RevisionDiffKind.DiffALocal, sender);

    private void DiffFirstToSelected_Click(object? sender, EventArgs e)
        => OpenFilesWithDiffTool(RevisionDiffKind.DiffAB, sender);

    private void DiffSelectedToLocal_Click(object? sender, EventArgs e)
        => OpenFilesWithDiffTool(RevisionDiffKind.DiffBLocal, sender);

    private void DiffTwoSelected_Click(object? sender, EventArgs e)
    {
        // "main menu" clicked, dropdown closes automatically, invoke default difftool
        List<FileStatusItem> diffFiles = [.. SelectedItems];
        if (diffFiles.Count != 2)
        {
            return;
        }

        // The order is always the order in the list, not clicked order, but the (last) selected is known
        int firstIndex = SelectedFileStatusItem == diffFiles[0] ? 1 : 0;
        int secondIndex = 1 - firstIndex;

        // Fallback to first revision if second revision cannot be used
        bool firstUsesSecondRevision = _rememberFileContextMenuController.ShouldEnableFirstItemDiff(diffFiles[firstIndex], isSecondRevision: true);
        string? first = _rememberFileContextMenuController.GetGitCommit(Module.GetFileBlobHash, diffFiles[firstIndex], firstUsesSecondRevision);
        bool secondUsesSecondRevision = _rememberFileContextMenuController.ShouldEnableSecondItemDiff(diffFiles[secondIndex], isSecondRevision: true);
        string? second = _rememberFileContextMenuController.GetGitCommit(Module.GetFileBlobHash, diffFiles[secondIndex], secondUsesSecondRevision);
        Module.OpenFilesWithDifftool(first, second, GetCustomTool(sender));
    }

    private void DiffWithRemembered_Click(object? sender, EventArgs e)
    {
        // "main menu" clicked, dropdown closes automatically, invoke default difftool
        FileStatusItem? selected = SelectedFileStatusItem;

        // For first item, the second revision is explicitly remembered
        string? first = _rememberFileContextMenuController.GetGitCommit(
            Module.GetFileBlobHash,
            _rememberFileContextMenuController.RememberedDiffFileItem,
            isSecondRevision: true);

        // Fallback to first revision if second cannot be used
        bool useSecondRevision = _rememberFileContextMenuController.ShouldEnableSecondItemDiff(selected, isSecondRevision: true);
        string? second = _rememberFileContextMenuController.GetGitCommit(Module.GetFileBlobHash, selected, useSecondRevision);
        Module.OpenFilesWithDifftool(first, second, GetCustomTool(sender));
    }

    private void EditWorkingDirectoryFile_Click(object sender, EventArgs e)
    {
        if (GetSelectedAbsolutePath() is string path && TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            commands.StartFileEditorDialog(path);
            RequestRefresh();
        }
    }

    internal bool ExecuteCommand(RevisionDiffControl.Command cmd)
        => ExecuteCommand((int)cmd);

    protected override bool ExecuteCommand(int cmd)
    {
        if ((FilterFilesByNameRegexFocused || FindInCommitFilesGitGrepFocused) && IsTextEditKey(GetShortcutKeys(cmd)))
        {
            return false;
        }

        UpdateStatusOfMenuItems();

        switch ((RevisionDiffControl.Command)cmd)
        {
            case RevisionDiffControl.Command.DeleteSelectedFiles: tsmiDeleteFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.ShowHistory: tsmiFileHistory.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.Blame: tsmiBlame.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.OpenWithDifftool: OpenFilesWithDiffTool(RevisionDiffKind.DiffAB); break;
            case RevisionDiffControl.Command.OpenWithDifftoolFirstToLocal: OpenFilesWithDiffTool(RevisionDiffKind.DiffALocal); break;
            case RevisionDiffControl.Command.OpenWithDifftoolSelectedToLocal: OpenFilesWithDiffTool(RevisionDiffKind.DiffBLocal); break;
            case RevisionDiffControl.Command.OpenWorkingDirectoryFile: tsmiOpenWorkingDirectoryFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.OpenWorkingDirectoryFileWith: tsmiOpenWorkingDirectoryFileWith.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.EditFile: tsmiEditWorkingDirectoryFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.OpenAsTempFile: tsmiOpenRevisionFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.OpenAsTempFileWith: tsmiOpenRevisionFileWith.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.ResetSelectedFiles: return ResetSelectedFilesWithConfirmation();
            case RevisionDiffControl.Command.StageSelectedFile: tsmiStageFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.UnStageSelectedFile: tsmiUnstageFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.ShowFileTree: tsmiShowInFileTree.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.FilterFileInGrid: tsmiFilterFileInGrid.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.SelectFirstGroupChanges: return SelectFirstGroupChangesIfFocused();
            case RevisionDiffControl.Command.FindFile: tsmiFindFile.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_DiffTab:
                if (_isFileTreeMode)
                {
                    return false;
                }

                tsmiOpenFindInCommitFilesGitGrepDialog.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                break;
            case RevisionDiffControl.Command.FindInCommitFilesUsingGitGrep_FileTreeTab:
                if (!_isFileTreeMode)
                {
                    return false;
                }

                tsmiOpenFindInCommitFilesGitGrepDialog.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                break;
            case RevisionDiffControl.Command.OpenInVisualStudio: tsmiOpenInVisualStudio.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            case RevisionDiffControl.Command.AddFileToGitIgnore: return AddFileToGitIgnore();
            case RevisionDiffControl.Command.RenameMove: tsmiMove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); break;
            default:
                return base.ExecuteCommand(cmd);
        }

        return true;

        bool AddFileToGitIgnore()
        {
            if (!Focused)
            {
                return false;
            }

            tsmiAddFileToGitIgnore.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            return true;
        }

        bool ResetSelectedFilesWithConfirmation()
        {
            if (!Focused)
            {
                return false;
            }

            InitResetFileToToolStripMenuItem();
            if (!tsmiResetFileToParent.IsEnabled)
            {
                // Hotkey executed when menu is disabled
                return true;
            }

            // Reset to first (parent)
            ResetSelectedItemsWithConfirmation(resetToParent: true);
            return true;
        }

        bool SelectFirstGroupChangesIfFocused()
        {
            if (!Focused)
            {
                return false;
            }

            SelectedItems = FirstGroupItems;
            return true;
        }
    }

    private void FileHistory_Click(object sender, EventArgs e)
    {
        if (AppSettings.OpenSubmoduleDiffInSeparateWindow && (SelectedItem?.Item.IsSubmodule ?? false))
        {
            this.InvokeAndForget(OpenSubmoduleAsync);
        }
        else
        {
            StartFileHistoryDialog(showBlame: false);
        }
    }

    private void FilterFileInGrid_Click(object sender, EventArgs e)
    {
        _filterFileInGrid?.Invoke();
    }

    private void FindFile_Click(object sender, EventArgs e)
    {
        if (LoadingFiles.IsVisible)
        {
            this.InvokeAndForget(async () =>
            {
                while (LoadingFiles.IsVisible)
                {
                    await Task.Delay(100);
                }

                FindFile_Click(this, EventArgs.Empty);
            });
            return;
        }

        IReadOnlyList<GitItemStatus> candidates = GitItemStatuses;

        IEnumerable<GitItemStatus> FindDiffFilesMatches(string name)
        {
            Func<string?, bool> predicate = _findFilePredicateProvider.Get(name, Module.WorkingDir);
            return candidates.Where(item => predicate(item.Name) || predicate(item.OldName));
        }

        GitItemStatus? selectedItem;
        using (SearchWindow<GitItemStatus> searchWindow = new(FindDiffFilesMatches))
        {
            searchWindow.ShowDialog(GetOwner());
            selectedItem = searchWindow.SelectedItem;
        }

        if (selectedItem is not null)
        {
            SelectedGitItem = selectedItem;
        }
    }

    private ContextMenuDiffToolInfo GetContextMenuDiffToolInfo()
    {
        // Some items are not supported if more than one revision is selected
        List<GitRevision> revisions = [.. SelectedItems.SecondRevs()];
        GitRevision? selectedRev = revisions.Count == 1 ? revisions[0] : null;

        List<ObjectId> parentIds = [.. SelectedItems.FirstIds()];
        bool firstIsParent = _gitRevisionTester.AllFirstAreParentsToSelected(parentIds, selectedRev);
        bool localExists = _gitRevisionTester.AnyLocalFileExists(SelectedItems.Select(i => i.Item));

        bool allAreNew = SelectedItems.All(i => i.Item.IsNew);
        bool allAreDeleted = SelectedItems.All(i => i.Item.IsDeleted);

        return new ContextMenuDiffToolInfo(
            selectedRevision: selectedRev,
            selectedItemParentRevs: parentIds,
            allAreNew: allAreNew,
            allAreDeleted: allAreDeleted,
            firstIsParent: firstIsParent,
            localExists: localExists);
    }

    private int GetLineNumber()
        => _getLineNumber is not null
            ? _getLineNumber()
            : int.Parse(FindScriptOptionsProvider().GetValues(ScriptOptionsProvider._lineNumber).FirstOrDefault("0"));

    private static ContextMenuSelectionInfo GetSelectionInfo(FileStatusItem[] selectedItems, RelativePath? selectedFolder, bool isBareRepository, bool supportLinePatching, IFullPathResolver fullPathResolver)
    {
        // Some items are not supported if more than one revision is selected
        List<GitRevision> revisions = [.. selectedItems.SecondRevs()];
        GitRevision? selectedRev = revisions.Count == 1 ? revisions[0] : null;

        // First (A) is parent if one revision selected or if parent, then selected
        List<ObjectId> parentIds = [.. selectedItems.FirstIds()];

        // Combined diff, range diff etc are for display only, no manipulations
        bool isStatusOnly = selectedItems.Any(item => item.Item.IsRangeDiff || item.Item.IsStatusOnly);
        bool isDisplayOnlyDiff = parentIds.Contains(ObjectId.CombinedDiffId) || isStatusOnly;
        int selectedGitItemCount = selectedItems.Length;

        bool isAnyTracked = selectedItems.Any(item => item.Item.IsTracked);
        bool isAnyIndex = selectedItems.Any(item => item.Item.Staged == StagedStatus.Index);
        bool isAnyWorkTree = selectedItems.Any(item => item.Item.Staged == StagedStatus.WorkTree);
        bool supportPatches = selectedGitItemCount == 1 && supportLinePatching;
        bool isDeleted = selectedItems.Any(item => item.Item.IsDeleted);
        bool isAnySubmodule = selectedItems.Any(item => item.Item.IsSubmodule);
        (bool allFilesExist, bool allDirectoriesExist, bool allFilesOrUntrackedDirectoriesExist) = FileOrUntrackedDirExists(selectedItems, fullPathResolver);

        ContextMenuSelectionInfo selectionInfo = new(
            SelectedRevision: selectedRev,
            SelectedFolder: selectedFolder,
            IsDisplayOnlyDiff: isDisplayOnlyDiff,
            IsStatusOnly: isStatusOnly,
            SelectedGitItemCount: selectedGitItemCount,
            IsAnyItemIndex: isAnyIndex,
            IsAnyItemWorkTree: isAnyWorkTree,
            IsBareRepository: isBareRepository,
            AllFilesExist: allFilesExist,
            AllDirectoriesExist: allDirectoriesExist,
            AllFilesOrUntrackedDirectoriesExist: allFilesOrUntrackedDirectoriesExist,
            IsAnyTracked: isAnyTracked,
            SupportPatches: supportPatches,
            IsDeleted: isDeleted,
            IsAnySubmodule: isAnySubmodule);
        return selectionInfo;

        static (bool allFilesExist, bool allDirectoriesExist, bool allFilesOrUntrackedDirectoriesExist) FileOrUntrackedDirExists(FileStatusItem[] items, IFullPathResolver fullPathResolver)
        {
            bool allFilesExist = items.Length != 0;
            bool allDirectoriesExist = allFilesExist;
            bool allFilesOrUntrackedDirectoriesExist = allFilesExist;
            foreach (FileStatusItem item in items)
            {
                string? path = fullPathResolver.Resolve(item.Item.Name);
                bool fileExists = File.Exists(path);
                bool directoryExists = Directory.Exists(path);
                allFilesExist &= fileExists;
                allDirectoriesExist &= directoryExists;
                bool fileOrUntrackedDirectoryExists = fileExists || (!item.Item.IsTracked && allDirectoriesExist);
                allFilesOrUntrackedDirectoriesExist &= fileOrUntrackedDirectoryExists;

                if (!allFilesExist && !allDirectoriesExist && !allFilesOrUntrackedDirectoriesExist)
                {
                    break;
                }
            }

            return (allFilesExist, allDirectoriesExist, allFilesOrUntrackedDirectoriesExist);
        }
    }

    public void InitializeContextMenuAndToolbar()
    {
        tsmiShowUntrackedFiles.IsChecked = Module.GetEffectiveSetting("status.showuntrackedfiles") != "no";
    }

    public void InitResetFileToToolStripMenuItem()
    {
        // Multiple parent/child can be selected, only the the first is shown.
        // The only artificial commit that can be reset to is Index<-WorkTree
        ObjectId selectedId = SelectedItems.SecondIds().FirstOrDefault();
        ObjectId parentId = SelectedItems.FirstIds().FirstOrDefault();

        bool canResetToSecond = CanResetToSecond(selectedId);
        tsmiResetFileToSelected.IsEnabled = canResetToSecond;
        tsmiResetFileToSelected.IsVisible = canResetToSecond;
        if (canResetToSecond)
        {
            tsmiResetFileToSelected.Header = _selectedRevision.Text + GetDescriptionForRevision(selectedId);
        }

        bool canResetToFirst = CanResetToFirst(parentId, SelectedItems);
        tsmiResetFileToParent.IsEnabled = canResetToFirst;
        tsmiResetFileToParent.IsVisible = canResetToFirst;
        if (canResetToFirst)
        {
            tsmiResetFileToParent.Header = _firstRevision.Text + GetDescriptionForRevision(parentId);
        }

        bool canReset = canResetToSecond || canResetToFirst;
        tsmiResetFileTo.IsEnabled = canReset;
    }

    private void InteractiveAdd_Click(object sender, EventArgs e)
    {
        if (SelectedGitItem is not GitItemStatus item)
        {
            return;
        }

        CancellationToken token = _interactiveAddResetChunkSequence.Next();
        ThreadHelper.FileAndForget(async () =>
        {
            await Module.AddInteractiveAsync(item);
            await this.SwitchToMainThreadAsync(token);
            RequestRefresh();
        });
    }

    public void LoadCustomDifftools()
    {
        List<CustomDiffMergeTool> menus =
        [
            new(tsmiDiffFirstToSelected, DiffFirstToSelected_Click),
            new(tsmiDiffSelectedToLocal, DiffSelectedToLocal_Click),
            new(tsmiDiffFirstToLocal, DiffFirstToLocal_Click),
            new(tsmiDiffWithRemembered, DiffWithRemembered_Click),
            new(tsmiDiffTwoSelected, DiffTwoSelected_Click),
        ];

        new CustomDiffMergeToolProvider().LoadCustomDiffMergeTools(
            Module,
            menus,
            isDiff: true,
            cancellationToken: _customDiffToolsSequence.Next());
    }

    private void Move_Click(object sender, EventArgs e)
    {
        string? oldName = SelectedItem?.Item.Name;
        bool isFolder = oldName is null;
        oldName ??= SelectedFolder?.Value;
        if (oldName is null || !TryGetUICommandsDirect(out IGitUICommands? commands)
            || GetOwner() is not WinFormsShims.IWin32Window owner)
        {
            return;
        }

        string? title = tsmiMove.Header?.ToString();
        ISimplePromptCreator promptCreator = commands.GetRequiredService<ISimplePromptCreator>();
        MoveCommand moveCommand = new(commands.Module.GitExecutable);
        string newName = oldName;

        // Repeat if name not different or if failed, let the user cancel explicitly
        while (true)
        {
            // A closed Avalonia window cannot be shown again, so keep the input in a new prompt.
            using IUserInputPrompt prompt = promptCreator.Create(title, _newName.Text, newName);
            if (prompt.ShowDialog(owner) != WinFormsShims.DialogResult.OK)
            {
                return;
            }

            newName = prompt.UserInput;
            MoveCommand.Arguments arguments = new(isFolder, GetGitPath(oldName), GetGitPath(newName));
            if (!moveCommand.Validate(arguments))
            {
                continue;
            }

            try
            {
                moveCommand.Execute(arguments);
                return;
            }
            catch (Exception exception)
            {
                MessageBoxes.Show(
                    GetOwner(),
                    exception.Message,
                    title ?? _newName.Text,
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Error);
            }
            finally
            {
                RequestRefresh();
            }
        }

        // The shared command accepts paths as operands, so make a leading dash relative explicitly.
        static string GetGitPath(string path) => path.StartsWith('-') ? $"./{path}" : path;
    }

    private void OpenFilesWithDiffTool(RevisionDiffKind diffKind, object? sender)
    {
        // "main menu" clicked, dropdown closes automatically, invoke default mergetool
        OpenFilesWithDiffTool(diffKind, GetCustomTool(sender));
    }

    private void OpenFilesWithDiffTool(RevisionDiffKind diffKind, string? toolName = null)
    {
        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        foreach (FileStatusItem item in SelectedItems)
        {
            if (item.FirstRevision?.ObjectId == ObjectId.CombinedDiffId)
            {
                // CombinedDiff cannot be viewed in a difftool
                // Disabled in menus but can be activated from shortcuts, just ignore
                continue;
            }

            // If item.FirstRevision is null, compare to root commit
            GitRevision?[] revisions = [item.SecondRevision, item.FirstRevision];
            commands.OpenWithDifftool(
                GetOwner(),
                revisions,
                item.Item.Name,
                item.Item.OldName,
                diffKind,
                item.Item.IsTracked,
                toolName);
        }
    }

    private void OpenFindInCommitFilesGitGrepDialog_Click(object sender, EventArgs e)
    {
        ShowFindInCommitFileGitGrepDialog(_getSelectedText?.Invoke() ?? string.Empty);
    }

    private void OpenInVisualStudio_Click(object sender, EventArgs e)
    {
        if (OperatingSystem.IsWindows()
            && VisualStudioIntegration.IsVisualStudioInstalled
            && GetSelectedAbsolutePath() is string itemName)
        {
            VisualStudioIntegration.OpenFile(itemName, GetLineNumber());
        }
    }

    private void OpenRevisionFile_Click(object sender, EventArgs e)
    {
        SaveSelectedItemToTempFile(OsShellUtil.Open);
    }

    private void OpenRevisionFileWith_Click(object sender, EventArgs e)
    {
        SaveSelectedItemToTempFile(OsShellUtil.OpenAs);
    }

    private void OpenWithDifftool_DropDownOpening(object sender, EventArgs e)
    {
        List<FileStatusItem> selected = [.. SelectedItems];
        List<GitRevision> secondRevisions = [.. selected.SecondRevs()];
        List<GitRevision> firstRevisions = [.. selected.FirstRevs()];
        tsmiSecondDiffCaption.Header = _selectedRevision.Text + DescribeRevisions(secondRevisions);
        tsmiFirstDiffCaption.Header = _firstRevision.Text + DescribeRevisions(firstRevisions);
        MenuUtil.SetAsCaptionMenuItem(tsmiSecondDiffCaption, tsmiOpenWithDifftool);
        MenuUtil.SetAsCaptionMenuItem(tsmiFirstDiffCaption, tsmiOpenWithDifftool);

        ContextMenuDiffToolInfo info = GetContextMenuDiffToolInfo();
        tsmiDiffFirstToSelected.IsEnabled = _itemContextMenuController.ShouldShowMenuFirstToSelected(info);
        tsmiDiffFirstToLocal.IsEnabled = _itemContextMenuController.ShouldShowMenuFirstToLocal(info);
        tsmiDiffSelectedToLocal.IsEnabled = _itemContextMenuController.ShouldShowMenuSelectedToLocal(info);
        bool hideToLocal = _itemContextMenuController.ShouldHideToLocal(info);
        tsmiDiffFirstToLocal.IsVisible = !hideToLocal;
        tsmiDiffSelectedToLocal.IsVisible = !hideToLocal;

        sepDifftoolRemember.IsVisible = selected.Count is 1 or 2;

        // The order is always the order in the list, not clicked order, but the (last) selected is known
        int firstIndex = selected.Count == 2 && SelectedFileStatusItem == selected[0] ? 1 : 0;
        int secondIndex = 1 - firstIndex;

        tsmiDiffTwoSelected.IsVisible = selected.Count == 2;
        tsmiDiffTwoSelected.IsEnabled = selected.Count == 2
                                         && _rememberFileContextMenuController.ShouldEnableFirstItemDiff(selected[firstIndex])
                                         && _rememberFileContextMenuController.ShouldEnableSecondItemDiff(selected[secondIndex]);
        tsmiDiffWithRemembered.IsVisible = selected.Count == 1 && _rememberFileContextMenuController.RememberedDiffFileItem is not null;
        tsmiDiffWithRemembered.IsEnabled = tsmiDiffWithRemembered.IsVisible
                                           && selected[0] != _rememberFileContextMenuController.RememberedDiffFileItem
                                           && _rememberFileContextMenuController.ShouldEnableSecondItemDiff(selected[0]);
        tsmiDiffWithRemembered.Header = _rememberFileContextMenuController.RememberedDiffFileItem is FileStatusItem remembered
            ? string.Format(TranslatedStrings.DiffSelectedWithRememberedFile, remembered.Item.Name)
            : string.Empty;
        tsmiRememberSecondRevDiff.IsVisible = selected.Count == 1;
        tsmiRememberSecondRevDiff.IsEnabled = selected.Count == 1
                                              && _rememberFileContextMenuController.ShouldEnableFirstItemDiff(selected[0], isSecondRevision: true);
        tsmiRememberFirstRevDiff.IsVisible = selected.Count == 1;
        tsmiRememberFirstRevDiff.IsEnabled = selected.Count == 1
                                             && _rememberFileContextMenuController.ShouldEnableFirstItemDiff(selected[0], isSecondRevision: false);
    }

    private void OpenWorkingDirectoryFile_Click(object sender, EventArgs e)
    {
        if (GetSelectedAbsolutePath() is string path && File.Exists(path))
        {
            OsShellUtil.Open(path);
        }
    }

    private void OpenWorkingDirectoryFileWith_Click(object sender, EventArgs e)
    {
        if (GetSelectedAbsolutePath() is string path && File.Exists(path))
        {
            // Framework constraint: finish closing the popup before opening the modal application chooser.
            ItemContextMenu.Close();
            Dispatcher.Post(() => OsShellUtil.OpenAs(path));
        }
    }

    public void RepositoryChanged()
        => _rememberFileContextMenuController.RememberedDiffFileItem = null;

    public void ReloadHotkeys()
    {
        HotkeysEnabled = true;
        LoadHotkeys(RevisionDiffControl.HotkeySettingsName);
        tsmiDeleteFile.InputGesture = GetGesture(RevisionDiffControl.Command.DeleteSelectedFiles);
        tsmiFileHistory.InputGesture = GetGesture(RevisionDiffControl.Command.ShowHistory);
        tsmiBlame.InputGesture = GetGesture(RevisionDiffControl.Command.Blame);
        tsmiDiffFirstToSelected.InputGesture = GetGesture(RevisionDiffControl.Command.OpenWithDifftool);
        tsmiEditWorkingDirectoryFile.InputGesture = GetGesture(RevisionDiffControl.Command.EditFile);
        tsmiOpenRevisionFile.InputGesture = GetGesture(RevisionDiffControl.Command.OpenAsTempFile);
        tsmiOpenRevisionFileWith.InputGesture = GetGesture(RevisionDiffControl.Command.OpenAsTempFileWith);
        tsmiDiffFirstToLocal.InputGesture = GetGesture(RevisionDiffControl.Command.OpenWithDifftoolFirstToLocal);
        tsmiDiffSelectedToLocal.InputGesture = GetGesture(RevisionDiffControl.Command.OpenWithDifftoolSelectedToLocal);
        tsmiResetFileToParent.InputGesture = GetGesture(RevisionDiffControl.Command.ResetSelectedFiles);
        tsmiStageFile.InputGesture = GetGesture(RevisionDiffControl.Command.StageSelectedFile);
        tsmiUnstageFile.InputGesture = GetGesture(RevisionDiffControl.Command.UnStageSelectedFile);
        tsmiShowInFileTree.InputGesture = GetGesture(RevisionDiffControl.Command.ShowFileTree);
        tsmiFilterFileInGrid.InputGesture = GetGesture(RevisionDiffControl.Command.FilterFileInGrid);
        tsmiFindFile.InputGesture = GetGesture(RevisionDiffControl.Command.FindFile);
        tsmiOpenWorkingDirectoryFileWith.InputGesture = GetGesture(RevisionDiffControl.Command.OpenWorkingDirectoryFileWith);
        tsmiOpenWorkingDirectoryFile.InputGesture = GetGesture(RevisionDiffControl.Command.OpenWorkingDirectoryFile);
        tsmiMove.InputGesture = GetGesture(RevisionDiffControl.Command.RenameMove);

        Avalonia.Input.KeyGesture? GetGesture(RevisionDiffControl.Command command)
            => KeysMapper.ToKeyGesture(Hotkeys.FirstOrDefault(hotkey => hotkey.CommandCode == (int)command)?.KeyData);
    }

    private void RememberFirstRevDiff_Click(object sender, EventArgs e)
    {
        if (SelectedFileStatusItem is not { FirstRevision: not null } selected)
        {
            return;
        }

        _rememberFileContextMenuController.RememberedDiffFileItem = new FileStatusItem(
            selected.SecondRevision,
            selected.FirstRevision,
            selected.Item);
    }

    private void RememberSecondRevDiff_Click(object sender, EventArgs e)
        => _rememberFileContextMenuController.RememberedDiffFileItem = SelectedFileStatusItem;

    private void RequestRefresh()
    {
        if (_refreshParent is not null)
        {
            _refreshParent();
            return;
        }

        _refreshAction?.Invoke();
    }

    private void ResetChunkOfFile_Click(object sender, EventArgs e)
    {
        if (SelectedGitItem is not GitItemStatus item)
        {
            return;
        }

        CancellationToken token = _interactiveAddResetChunkSequence.Next();
        ThreadHelper.FileAndForget(async () =>
        {
            await Module.ResetInteractiveAsync(item);
            await this.SwitchToMainThreadAsync(token);
            RequestRefresh();
        });
    }

    private void ResetFile_Click(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, tsmiResetFileTo))
        {
            sender = tsmiResetFileToParent;
            if (!tsmiResetFileToParent.IsEnabled)
            {
                return;
            }
        }

        ResetSelectedItemsWithConfirmation(resetToParent: ReferenceEquals(sender, tsmiResetFileToParent));
    }

    /// <summary>
    ///  Checks whether resetting any of the items could delete a file from the working directory,
    ///  i.e. whether offering the option to delete new files can have any effect.
    /// </summary>
    /// <param name="items">The items which are about to be reset.</param>
    /// <param name="fullPathResolver">Resolves the working directory path of an item.</param>
    /// <returns><see langword="true"/> if a file which may be deleted exists; otherwise <see langword="false"/>.</returns>
    internal static bool HasFilesWhichMayBeDeleted(IReadOnlyList<FileStatusItem> items, IFullPathResolver fullPathResolver)
    {
        // A changed file is never deleted, and nothing can be deleted for a path which does not exist
        // in the working directory, e.g. when restoring a file deleted in the selected revision.
        // The name of a rename is inverted when resetting to the selected revision, so check both names.
        foreach (FileStatusItem item in items)
        {
            if (item.Item.IsChanged)
            {
                continue;
            }

            if (PathExists(item.Item.Name) || (item.Item.OldName is string oldName && PathExists(oldName)))
            {
                return true;
            }
        }

        return false;

        bool PathExists(string name)
        {
            string? path = fullPathResolver.Resolve(name);
            return File.Exists(path) || Directory.Exists(path);
        }
    }

    public void ResetSelectedItemsWithConfirmation(bool resetToParent)
    {
        if (_resetInProgress)
        {
            return;
        }

        FileStatusItem[] items = [.. SelectedItems];
        if (items.Length == 0)
        {
            return;
        }

        IGitModule module = Module;
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        FullPathResolver fullPathResolver = new(() => module.WorkingDir);

        // The "new" state could change when resetting, allow user to tick the checkbox.
        // If there are only changed files, it is safe to disable the checkboc (also for restting to selected).
        bool hasNewFiles = HasFilesWhichMayBeDeleted(items, fullPathResolver);
        bool hasExistingFiles = items.Any(item => !(item.Item.IsUncommittedAdded || IsRenamedIndexItem(item)));
        string description = resetToParent
            ? $"{_firstRevision.Text}{DescribeRevisions([.. items.FirstRevs()])}"
            : $"{_selectedRevision.Text}{DescribeRevisions([.. items.SecondRevs()])}";
        _resetInProgress = true;
        try
        {
            FormResetChanges.ActionEnum resetType = FormResetChanges.ShowResetDialog(
                GetOwner(),
                hasExistingFiles,
                hasNewFiles,
                string.Format(_resetSelectedChangesText.Text, description));
            if (resetType == FormResetChanges.ActionEnum.Cancel || !OwnsReset(topLevel, module))
            {
                return;
            }

            bool resetAndDelete = resetType == FormResetChanges.ActionEnum.ResetAndDelete;
            ResetSelectedItemsTo(resetToParent, resetAndDelete);
        }
        finally
        {
            _resetInProgress = false;
        }

        return;

        static bool IsRenamedIndexItem(FileStatusItem item) => item.Item.IsRenamed && item.Item.Staged == StagedStatus.Index;

        void ResetSelectedItemsTo(bool resetToParent, bool resetAndDelete)
        {
            // The native modal can dispatch a repository or selection refresh while the user reads it.
            try
            {
                foreach (ObjectId id in resetToParent ? items.FirstIds() : items.SecondIds())
                {
                    if (!OwnsReset(topLevel, module))
                    {
                        return;
                    }

                    FileStatusItem[] group = [.. items.Where(item =>
                        (resetToParent ? item.FirstRevision?.ObjectId : item.SecondRevision.ObjectId) == id)];
                    if (resetToParent ? !CanResetToFirst(id, group) : !CanResetToSecond(id))
                    {
                        // Cannot reset to artificial commit, may be included in multi selections
                        continue;
                    }

                    GitItemStatus[] resetItems = resetToParent
                        ? [.. group.Items()]
                        : [.. group.Items().Select(item => item.InvertStatus())];
                    GitResetChanges.ResetChanges(
                        module,
                        id,
                        resetItems,
                        resetAndDelete,
                        fullPathResolver,
                        out System.Text.StringBuilder output,
                        progressAction: null);
                    if (output.Length > 0 && OwnsReset(topLevel, module))
                    {
                        MessageBoxes.Show(
                            GetOwner(),
                            output.ToString(),
                            TranslatedStrings.ResetChangesCaption,
                            WinFormsShims.MessageBoxButtons.OK,
                            WinFormsShims.MessageBoxIcon.Error);
                    }
                }
            }
            finally
            {
                if (OwnsReset(topLevel, module))
                {
                    RequestRefresh();
                }
            }
        }
    }

    private void ResetSubmoduleChanges_Click(object sender, EventArgs e)
    {
        if (_resetInProgress)
        {
            return;
        }

        // The native confirmation can dispatch a selection or repository change before resetting.
        string[] submodules = [.. SelectedItems.Where(item => item.Item.IsSubmodule).Select(item => item.Item.Name).Distinct()];
        IGitModule module = Module;
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        _resetInProgress = true;
        try
        {
            // Show a form asking the user if they want to reset the changes.
            FormResetChanges.ActionEnum resetType = FormResetChanges.ShowResetDialog(GetOwner(), true, true);
            if (resetType == FormResetChanges.ActionEnum.Cancel || !OwnsReset(topLevel, module))
            {
                return;
            }

            foreach (string name in submodules)
            {
                module.GetSubmodule(name).ResetAllChanges(clean: resetType == FormResetChanges.ActionEnum.ResetAndDelete);
            }

            RequestRefresh();
        }
        finally
        {
            _resetInProgress = false;
        }
    }

    // An Avalonia list can detach or change repositories during a native confirmation.
    private bool OwnsReset(TopLevel? topLevel, IGitModule module)
        => ReferenceEquals(TopLevel.GetTopLevel(this), topLevel) && ReferenceEquals(Module, module);

    private void SaveAs_Click(object sender, EventArgs e)
    {
        this.InvokeAndForget(SaveAsAsync);
    }

    private void SaveSelectedItemToTempFile(Action<string> onSaved)
    {
        if (SelectedFileStatusItem is not FileStatusItem item)
        {
            return;
        }

        IGitModule module = Module;
        ThreadHelper.FileAndForget(async () =>
        {
            ObjectId blob = module.GetFileBlobHash(item.Item.Name, item.SecondRevision.ObjectId);
            if (blob.IsZero)
            {
                return;
            }

            // External applications can reopen the original snapshot after a later command opens the same basename.
            using TemporaryFileExport export = new(PathUtil.GetFileName(item.Item.Name));
            await module.SaveBlobAsAsync(export.FileName, blob.ToString());
            if (File.Exists(export.FileName))
            {
                onSaved(export.Retain());
            }
        });
    }

    private void ShowFindInCommitFilesGitGrep_Click(object sender, EventArgs e)
    {
        bool visible = tsmiShowFindInCommitFilesGitGrep.IsChecked == true;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = visible;

        // The native context menu returns keyboard focus to the list when its popup closes.
        Dispatcher.UIThread.Post(() => SetFindInCommitFilesGitGrepVisibility(visible));
    }

    private void ShowInFileTree_Click(object sender, EventArgs e)
    {
        if (!_isFileTreeMode)
        {
            _openInFileTreeTab_AsBlame?.Invoke(false);
        }
    }

    private void ShowInFolder_Click(object sender, EventArgs e)
    {
        FormBrowse.OpenContainingFolder(this, Module);
    }

    private void SkipWorktree_Click(object sender, EventArgs e)
    {
        IGitModule module = Module;
        GitItemStatus[] files = [.. SelectedItems.Items()];
        bool skipWorktree = tsmiSkipWorktree.IsChecked;
        this.InvokeAndForget(async () =>
        {
            await GitIndexPaths.SkipWorktreeFilesAsync(module, files, skipWorktree);
            RequestRefresh();
        });
    }

    private void StageFile_Click(object sender, EventArgs e)
    {
        if (_stage is not null)
        {
            _stage();
            return;
        }

        GitItemStatus[] files = [.. SelectedItems
            .Where(item => item.Item.Staged == StagedStatus.WorkTree)
            .Select(item => item.Item)];
        GitIndexPaths.StageFiles(Module, files, out _);
        RequestRefresh();
    }

    private void StartFileHistoryDialog(bool showBlame)
    {
        (string? fileName, GitRevision? revision) = SelectedFolder is RelativePath relativePath
            ? (relativePath.Length == 0 ? null : relativePath.Value, _getCurrentRevision?.Invoke())
            : SelectedFileStatusItem is FileStatusItem item && item.Item.IsTracked
                ? (item.Item.Name, item.SecondRevision)
                : (null, null);
        if (fileName is null)
        {
            return;
        }

        UICommands.StartFileHistoryDialog(
            GetOwner(),
            fileName,
            revision,
            showBlame: showBlame);
    }

    private void StashSubmoduleChanges_Click(object sender, EventArgs e)
    {
        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        foreach (string name in SelectedItems.Where(item => item.Item.IsSubmodule).Select(item => item.Item.Name).Distinct())
        {
            commands.WithGitModule(Module.GetSubmodule(name)).StashSave(GetOwner(), AppSettings.IncludeUntrackedFilesInManualStash);
        }

        RequestRefresh();
    }

    private void StopTracking_Click(object sender, EventArgs e)
    {
        if (SelectedItem?.Item.Name is not string fileName)
        {
            return;
        }

        if (GitIndexPaths.StopTrackingFile(Module, fileName))
        {
            RequestRefresh();
            return;
        }

        MessageBoxes.Show(
            GetOwner(),
            string.Format(_stopTrackingFail.Text, fileName),
            TranslatedStrings.Error,
            WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error);
    }

    private void UnstageFile_Click(object sender, EventArgs e)
    {
        if (_unstage is not null)
        {
            _unstage();
            return;
        }

        GitItemStatus[] files = [.. SelectedItems
            .Where(item => item.Item.Staged == StagedStatus.Index)
            .Select(item => item.Item)];
        GitIndexPaths.BatchUnstageFiles(Module, files);
        RequestRefresh();
    }

    public void UpdateStatusOfMenuItems()
    {
        FileStatusItem[] selectedItems = [.. SelectedItems];
        bool isBareRepository = TryGetUICommandsDirect(out IGitUICommands? commands) && commands.Module.IsBareRepository();
        ContextMenuSelectionInfo selectionInfo = GetSelectionInfo(selectedItems, SelectedFolder, isBareRepository, supportLinePatching: _getSupportLinePatching?.Invoke() ?? false, _fullPathResolver);

        // Many options have no meaning for artificial commits or submodules
        // Hide the obviously no action options when single selected, handle them in actions if multi select

        // open submodule is added in FileStatusList
        tsmiUpdateSubmodule.IsVisible
            = tsmiResetSubmoduleChanges.IsVisible
            = tsmiStashSubmoduleChanges.IsVisible
            = tsmiCommitSubmoduleChanges.IsVisible
            = sepSubmodule.IsVisible
            = _revisionDiffController.ShouldShowSubmoduleMenus(selectionInfo);

        tsmiStageFile.IsEnabled
            = tsmiStageFile.IsVisible
            = _revisionDiffController.ShouldShowMenuStage(selectionInfo);
        tsmiUnstageFile.IsEnabled
            = tsmiUnstageFile.IsVisible
            = _revisionDiffController.ShouldShowMenuUnstage(selectionInfo);
        InitResetFileToToolStripMenuItem();
        tsmiResetFileTo.IsVisible = _revisionDiffController.ShouldShowResetFileMenus(selectionInfo);
        if (!tsmiResetFileTo.IsVisible)
        {
            tsmiResetFileTo.IsEnabled = false;
        }

        tsmiCherryPickChanges.IsVisible = _revisionDiffController.ShouldShowMenuCherryPick(selectionInfo);
        tsmiCherryPickChanges.IsEnabled = tsmiCherryPickChanges.IsVisible;

        sepFile.IsVisible = _revisionDiffController.ShouldShowDifftoolMenus(selectionInfo)
            || _revisionDiffController.ShouldShowMenuDeleteFile(selectionInfo)
            || _revisionDiffController.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo)
            || _revisionDiffController.ShouldShowMenuOpenRevision(selectionInfo);

        tsmiOpenWithDifftool.IsEnabled = _revisionDiffController.ShouldShowDifftoolMenus(selectionInfo);
        tsmiOpenWithDifftool.IsVisible = tsmiOpenWithDifftool.IsEnabled;
        tsmiOpenWorkingDirectoryFileWith.IsVisible = _revisionDiffController.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo);
        tsmiOpenRevisionFile.IsVisible = _revisionDiffController.ShouldShowMenuOpenRevision(selectionInfo);
        tsmiOpenRevisionFile.IsEnabled = _revisionDiffController.ShouldShowMenuShowInFileTree(selectionInfo);
        tsmiOpenRevisionFileWith.IsVisible = _revisionDiffController.ShouldShowMenuOpenRevision(selectionInfo);
        tsmiOpenRevisionFileWith.IsEnabled = _revisionDiffController.ShouldShowMenuShowInFileTree(selectionInfo);
        tsmiSaveAs.IsVisible = _revisionDiffController.ShouldShowMenuSaveAs(selectionInfo);
        tsmiShowInFolder.IsVisible = _revisionDiffController.ShouldShowMenuShowInFolder(selectionInfo);
        tsmiEditWorkingDirectoryFile.IsVisible = _revisionDiffController.ShouldShowMenuEditWorkingDirectoryFile(selectionInfo);
        tsmiOpenInVisualStudio.IsVisible = OperatingSystem.IsWindows()
            && commands is not null
            && VisualStudioIntegration.IsVisualStudioInstalled
            && tsmiEditWorkingDirectoryFile.IsVisible;
        tsmiMove.IsVisible = _revisionDiffController.ShouldShowMenuMove(selectionInfo);
        tsmiDeleteFile.Header = ResourceManager.TranslatedStrings.GetDeleteFile(selectionInfo.SelectedGitItemCount);
        tsmiDeleteFile.IsEnabled = _revisionDiffController.ShouldShowMenuDeleteFile(selectionInfo);
        tsmiDeleteFile.IsVisible = tsmiDeleteFile.IsEnabled;

        tsmiCopyPaths.IsEnabled = _revisionDiffController.ShouldShowMenuCopyFileName(selectionInfo);
        tsmiShowInFolder.IsEnabled = selectedItems.Any(item => _fullPathResolver.Resolve(item.Item.Name) is string filePath && FormBrowseUtil.FileOrParentDirectoryExists(filePath));

        tsmiShowInFileTree.IsVisible = !_isFileTreeMode && _openInFileTreeTab_AsBlame is not null && _revisionDiffController.ShouldShowMenuShowInFileTree(selectionInfo);
        tsmiFilterFileInGrid.IsVisible = _filterFileInGrid is not null;
        tsmiFilterFileInGrid.IsEnabled = _filterFileInGrid is not null && _revisionDiffController.ShouldShowMenuFileHistory(selectionInfo);
        tsmiFileHistory.IsEnabled = _revisionDiffController.ShouldShowMenuFileHistory(selectionInfo);
        tsmiBlame.IsEnabled = AppSettings.UseDiffViewerForBlame || _blame is null
            ? _revisionDiffController.ShouldShowMenuBlame(selectionInfo)
            : _revisionDiffController.ShouldShowMenuShowInFileTree(selectionInfo);
        if (!tsmiBlame.IsEnabled)
        {
            tsmiBlame.IsChecked = false;
        }

        tsmiFindFile.IsVisible = true;
        tsmiOpenFindInCommitFilesGitGrepDialog.IsVisible = CanUseFindInCommitFilesGitGrep;
        tsmiShowFindInCommitFilesGitGrep.IsVisible = CanUseFindInCommitFilesGitGrep;
        tsmiShowFindInCommitFilesGitGrep.IsChecked = FindInCommitFilesGitGrepVisible;

        bool isSubmodule = selectionInfo.SelectedGitItemCount == 1 && selectionInfo.IsAnySubmodule;
        bool isSingleFile = selectionInfo.SelectedGitItemCount == 1 && !isSubmodule;

        bool canResetAddInteractively = selectionInfo.IsAnyItemWorkTree && isSingleFile;
        tsmiResetChunkOfFile.IsVisible = canResetAddInteractively;
        tsmiInteractiveAdd.IsVisible = canResetAddInteractively;

        bool canOpenFile = selectionInfo.SelectedGitItemCount == 1 && selectionInfo.AllFilesExist;
        tsmiOpenWorkingDirectoryFile.IsVisible = canOpenFile;
        tsmiOpenWorkingDirectoryFileWith.IsVisible = canOpenFile;

        bool canIgnoreFiles = selectionInfo.IsAnyItemWorkTree && !isSubmodule;
        bool canStopTracking = isSingleFile && selectionInfo.IsAnyTracked;

        sepIgnore.IsVisible = canIgnoreFiles || canStopTracking;

        tsmiAddFileToGitIgnore.IsVisible = canIgnoreFiles;
        tsmiAddFileToGitInfoExclude.IsVisible = canIgnoreFiles;
        tsmiSkipWorktree.IsVisible = canIgnoreFiles && selectionInfo.IsAnyTracked;
        tsmiAssumeUnchanged.IsVisible = canIgnoreFiles && selectionInfo.IsAnyTracked;
        tsmiSkipWorktree.IsChecked = selectedItems.Any(item => item.Item.IsSkipWorktree);
        tsmiAssumeUnchanged.IsChecked = selectedItems.Any(item => item.Item.IsAssumeUnchanged);

        tsmiStopTracking.IsVisible = canStopTracking;

        ToolTip.SetTip(tsmiSkipWorktree, _skipWorktreeToolTip.Text);
        ToolTip.SetTip(tsmiAssumeUnchanged, _assumeUnchangedToolTip.Text);

        tsmiCopyAiPromptToClipboard.IsEnabled = selectionInfo.SelectedGitItemCount > 0;
    }

    private void UpdateSubmodule_Click(object sender, EventArgs e)
    {
        if (!TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return;
        }

        string[] submodules = [.. SelectedItems.Where(item => item.Item.IsSubmodule).Select(item => item.Item.Name).Distinct()];
        FormProcess.ShowDialog(
            GetOwner(),
            commands,
            Commands.SubmoduleUpdate(submodules),
            Module.WorkingDir,
            input: null,
            useDialogSettings: true);
        RequestRefresh();
    }

    private void WireContextMenu()
    {
        ItemContextMenu.Opening += ItemContextMenu_Opening;
        tsmiStageFile.Click += StageFile_Click;
        tsmiUnstageFile.Click += UnstageFile_Click;
        tsmiResetChunkOfFile.Click += ResetChunkOfFile_Click;
        tsmiInteractiveAdd.Click += InteractiveAdd_Click;
        tsmiCherryPickChanges.Click += CherryPickChanges_Click;
        btnRefresh.Click += (_, _) => RequestRefresh();
        tsmiOpenWorkingDirectoryFile.Click += OpenWorkingDirectoryFile_Click;
        tsmiShowInFolder.Click += ShowInFolder_Click;
        tsmiShowInFileTree.Click += ShowInFileTree_Click;
        tsmiFilterFileInGrid.Click += FilterFileInGrid_Click;
        tsmiFileHistory.Click += FileHistory_Click;
        tsmiBlame.Click += Blame_Click;
        tsmiFindFile.Click += FindFile_Click;
        tsmiUpdateSubmodule.Click += UpdateSubmodule_Click;
        tsmiResetSubmoduleChanges.Click += ResetSubmoduleChanges_Click;
        tsmiStashSubmoduleChanges.Click += StashSubmoduleChanges_Click;
        tsmiCommitSubmoduleChanges.Click += CommitSubmoduleChanges_Click;
        tsmiResetFileTo.Click += ResetFile_Click;
        tsmiResetFileToSelected.Click += ResetFile_Click;
        tsmiResetFileToParent.Click += ResetFile_Click;
        tsmiOpenWithDifftool.SubmenuOpened += OpenWithDifftool_DropDownOpening;
        tsmiOpenWithDifftool.Click += DiffFirstToSelected_Click;
        tsmiDiffFirstToSelected.Click += DiffFirstToSelected_Click;
        tsmiDiffSelectedToLocal.Click += DiffSelectedToLocal_Click;
        tsmiDiffFirstToLocal.Click += DiffFirstToLocal_Click;
        tsmiDiffTwoSelected.Click += DiffTwoSelected_Click;
        tsmiDiffWithRemembered.Click += DiffWithRemembered_Click;
        tsmiRememberSecondRevDiff.Click += RememberSecondRevDiff_Click;
        tsmiRememberFirstRevDiff.Click += RememberFirstRevDiff_Click;
        tsmiOpenWorkingDirectoryFileWith.Click += OpenWorkingDirectoryFileWith_Click;
        tsmiOpenRevisionFile.Click += OpenRevisionFile_Click;
        tsmiOpenRevisionFileWith.Click += OpenRevisionFileWith_Click;
        tsmiEditWorkingDirectoryFile.Click += EditWorkingDirectoryFile_Click;
        tsmiOpenInVisualStudio.Click += OpenInVisualStudio_Click;
        tsmiSaveAs.Click += SaveAs_Click;
        tsmiMove.Click += Move_Click;
        tsmiDeleteFile.Click += DeleteFile_Click;
        tsmiCopyAiPromptToClipboard.Click += CopyAiPromptToClipboard_Click;
        tsmiAddFileToGitIgnore.Click += AddFileToGitIgnore_Click;
        tsmiAddFileToGitInfoExclude.Click += AddFileToGitInfoExclude_Click;
        tsmiSkipWorktree.Click += SkipWorktree_Click;
        tsmiAssumeUnchanged.Click += AssumeUnchanged_Click;
        tsmiStopTracking.Click += StopTracking_Click;
        tsmiOpenFindInCommitFilesGitGrepDialog.Click += OpenFindInCommitFilesGitGrepDialog_Click;
        tsmiShowFindInCommitFilesGitGrep.Click += ShowFindInCommitFilesGitGrep_Click;
        CreateTreeContextMenuItems();
    }

    private string? GetSelectedAbsolutePath()
    {
        string? relativePath = SelectedFolder?.Value;
        if (relativePath is null && SelectedGitItems is [GitItemStatus item])
        {
            relativePath = item.Name;
        }

        if (relativePath is null || !TryGetUICommandsDirect(out IGitUICommands? commands))
        {
            return null;
        }

        return new FullPathResolver(() => commands.Module.WorkingDir).Resolve(relativePath)?.ToNativePath();
    }

    private WinFormsShims.IWin32Window? GetOwner()
        => TopLevel.GetTopLevel(this) as WinFormsShims.IWin32Window;

    private static string? GetCustomTool(object? sender)
        => (sender as MenuItem)?.Tag as string;

    private async Task SaveAsAsync()
    {
        FileStatusItem[] selected = [.. SelectedItems];
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (selected.Length == 0 || topLevel is null)
        {
            return;
        }

        IGitModule module = Module;
        string commonDirectory = StatusSorter.GetCommonDirectory(selected.Select(item => item.Item.Path)).Value;
        string? sourceDirectory = _fullPathResolver.Resolve(commonDirectory.Length == 0 ? "." : commonDirectory);
        IXdgDesktopPortal portal = UICommands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal) || !IsPickerOwnerCurrent())
        {
            return;
        }

        IStorageProvider storageProvider = topLevel.StorageProvider;
        IStorageFolder? startLocation = sourceDirectory is null ? null : await storageProvider.TryGetFolderFromPathAsync(sourceDirectory);
        if (!IsPickerOwnerCurrent())
        {
            return;
        }

        if (selected.Length == 1)
        {
            FileStatusItem item = selected[0];
            string extension = Path.GetExtension(item.Item.Name);
            string? target = await PortalPickerGuard.SaveFilePathAsync(storageProvider, new FilePickerSaveOptions
            {
                SuggestedStartLocation = startLocation,
                SuggestedFileName = Path.GetFileName(item.Item.Name),
                DefaultExtension = extension.Length == 0 ? null : extension[1..],
                FileTypeChoices =
                [
                    new FilePickerFileType(_saveFileFilterCurrentFormat.Text)
                    {
                        Patterns = [string.IsNullOrEmpty(extension) ? "*" : $"*{extension}"]
                    },
                    new FilePickerFileType(_saveFileFilterAllFiles.Text)
                    {
                        Patterns = ["*"]
                    }
                ]
            }, portal, OperatingSystem.IsLinux);
            if (target is not null && IsPickerOwnerCurrent())
            {
                await SaveFileAsync(item, target, createDirectory: false);
            }

            return;
        }

        IReadOnlyList<IStorageFolder> folders = await PortalPickerGuard.OpenFolderPickerAsync(storageProvider, new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
        }, portal, OperatingSystem.IsLinux);
        if (folders is not [IStorageFolder folder] || !IsPickerOwnerCurrent())
        {
            return;
        }

        // Retain filesystem path segments so spaces in a source directory stay spaces.
        int relativeStart = commonDirectory.Length == 0 ? 0 : commonDirectory.Length + 1;
        foreach (FileStatusItem item in selected)
        {
            string target = Path.Combine(folder.Path.LocalPath, item.Item.Name[relativeStart..].ToNativePath());
            await SaveFileAsync(item, target, createDirectory: true);
        }

        // A native picker can reply after this control detaches or its repository changes.
        bool IsPickerOwnerCurrent()
            => topLevel is { IsVisible: true } && ReferenceEquals(topLevel, TopLevel.GetTopLevel(this))
                && TryGetUICommandsDirect(out IGitUICommands? commands) && ReferenceEquals(module, commands.Module);

        async Task SaveFileAsync(FileStatusItem item, string target, bool createDirectory)
        {
            await TaskScheduler.Default;

            // A diff can include a deletion. The shared writer receives an empty stream for a missing blob.
            ObjectId blob = module.GetFileBlobHash(item.Item.Name, item.SecondRevision.ObjectId);
            if (blob.IsZero)
            {
                return;
            }

            if (createDirectory)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            }

            await module.SaveBlobAsAsync(target, blob.ToString());
        }
    }
}
