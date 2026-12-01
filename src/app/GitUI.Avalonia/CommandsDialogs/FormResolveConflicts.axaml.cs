using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The conflicted-files grid is a ListBox showing file names; the WinForms grid's hidden Author
// column has no data source.
public partial class FormResolveConflicts : GitModuleForm
{
    private sealed class SortableConflictDataList : SortableBindingList<ConflictData>
    {
        static SortableConflictDataList()
        {
            AddSortableProperty(conflictData => conflictData.Filename, (x, y) => string.Compare(x.Filename, y.Filename, StringComparison.Ordinal));
        }
    }

    #region Translation
    private readonly TranslationString _uskUseCustomMergeScript = new("There is a custom merge script ({0}) for this file type." + Environment.NewLine + Environment.NewLine + "Do you want to use this custom merge script?");
    private readonly TranslationString _uskUseCustomMergeScriptCaption = new("Custom merge script");
    private readonly TranslationString _fileUnchangedAfterMerge = new("The file has not been modified by the merge. Usually this means that the file has been saved to the wrong location." + Environment.NewLine + Environment.NewLine + "The merge conflict will not be marked as solved. Please try again.");
    private readonly TranslationString _allConflictsResolved = new("All merge conflicts are resolved, you can commit." + Environment.NewLine + "Do you want to commit now?");
    private readonly TranslationString _allConflictsResolvedCaption = new("Commit");
    private readonly TranslationString _fileIsBinary = new("The selected file appears to be a binary file." + Environment.NewLine + "Are you sure you want to open this file in {0}?");
    private readonly TranslationString _askMergeConflictSolvedAfterCustomMergeScript = new("The merge conflict need to be solved and the result must be saved as:" + Environment.NewLine + "{0}" + Environment.NewLine + Environment.NewLine + "Is the merge conflict solved?");
    private readonly TranslationString _askMergeConflictSolved = new("Is the merge conflict solved?");
    private readonly TranslationString _askMergeConflictSolvedCaption = new("Conflict solved?");
    private readonly TranslationString _noMergeTool = new("There is no mergetool configured." + Environment.NewLine + "Please go to settings and set a mergetool!");
    private readonly TranslationString _noMergeToolConfigured = new("The mergetool is not correctly configured." + Environment.NewLine + "Please go to settings and configure the mergetool!");
    private readonly TranslationString _errorStartingMergetool = new("Error starting mergetool: {0}");
    private readonly TranslationString _stageFilename = new("Stage '{0}'");

    private readonly TranslationString _noBaseRevision = new("There is no base revision for '{0}'." + Environment.NewLine + "Fall back to 2-way merge?");
    private readonly TranslationString _ours = new("ours");
    private readonly TranslationString _theirs = new("theirs");
    private readonly TranslationString _fileBinaryChooseLocalBaseRemote = new("File '{0}' appears to be binary." + Environment.NewLine + "Choose to keep the local '{1}', remote '{2}' or base file.");
    private readonly TranslationString _fileChangeLocallyAndRemotely = new("The file has been changed both locally ({0}) and remotely ({1}). Merge the changes.");
    private readonly TranslationString _fileCreatedLocallyAndRemotely = new("A file with the same name has been created locally ({0}) and remotely ({1}). Choose the file you want to keep or merge the files.");
    private readonly TranslationString _fileCreatedLocallyAndRemotelyLong = new("File '{0}' does not have a base revision." + Environment.NewLine + "A file with the same name has been created locally ({1}) and remotely ({2}) causing this conflict." + Environment.NewLine + Environment.NewLine + "Choose the file you want to keep, merge the files or delete the file?");
    private readonly TranslationString _fileDeletedLocallyAndRemotely = new("The file has been deleted both locally ({0}) and remotely ({1}).");
    private readonly TranslationString _fileDeletedLocallyAndModifiedRemotely = new("The file has been deleted locally ({0}) and modified remotely ({1}). Choose to delete the file or keep the modified version.");
    private readonly TranslationString _fileDeletedLocallyAndModifiedRemotelyLong = new("File '{0}' does not have a local revision." + Environment.NewLine + "The file has been deleted locally ({1}) but modified remotely ({2})." + Environment.NewLine + Environment.NewLine + "Choose to delete the file or keep the modified version.");
    private readonly TranslationString _filesDeletedLocallyAndModifiedRemotelyLong = new("'{0}' and {1} other out of {2} selected files do not have a local revision." + Environment.NewLine + "The files have been deleted locally, but modified remotely" + Environment.NewLine + Environment.NewLine + "Choose to delete the files or keep the modified versions.");
    private readonly TranslationString _filesDeletedLocallyAndModifiedRemotelyLongNoOtherFilesSelected = new("'{0}' and {1} other selected file(s) do not have a local revision." + Environment.NewLine + "The files have been deleted locally, but modified remotely" + Environment.NewLine + Environment.NewLine + "Choose to delete the files or keep the modified versions.");
    private readonly TranslationString _fileModifiedLocallyAndDeletedRemotely = new("The file has been modified locally ({0}) and deleted remotely ({1}). Choose to delete the file or keep the modified version.");
    private readonly TranslationString _fileModifiedLocallyAndDeletedRemotelyLong = new("File '{0}' does not have a remote revision." + Environment.NewLine + "The file has been modified locally ({1}) but deleted remotely ({2})." + Environment.NewLine + Environment.NewLine + "Choose to delete the file or keep the modified version.");
    private readonly TranslationString _filesModifiedLocallyAndDeletedRemotelyLong = new("'{0}' and {1} other out of {2} selected files do not have a remote revision." + Environment.NewLine + "The files have been modified locally, but deleted remotely." + Environment.NewLine + Environment.NewLine + "Choose to delete the files or keep the modified versions.");
    private readonly TranslationString _filesModifiedLocallyAndDeletedRemotelyLongNoOtherFilesSelected = new("'{0}' and {1} other selected file(s) do not have a remote revision." + Environment.NewLine + "The files have been modified locally, but deleted remotely." + Environment.NewLine + Environment.NewLine + "Choose to delete the files or keep the modified versions.");
    private readonly TranslationString _noBase = new("no base");
    private readonly TranslationString _deleted = new("deleted");
    private readonly TranslationString _chooseLocalButtonText = new("Choose local");
    private readonly TranslationString _chooseRemoteButtonText = new("Choose remote");
    private readonly TranslationString _deleteFileButtonText = new("Delete file");
    private readonly TranslationString _keepModifiedButtonText = new("Keep modified");
    private readonly TranslationString _keepBaseButtonText = new("Keep base file");
    private readonly TranslationString _diffBaseWithModifiedButtonText = new("Diff base with modified");
    private readonly TranslationString _diffBaseWithModifiedButtonDescription = new("Opens the difftool. This dialog stays open, so solve conflict afterwards.");

    private readonly TranslationString _solveMergeConflictApplyToAllCheckBoxText = new("Apply to '{0}' and {1} other file(s)");
    private readonly TranslationString _solveMergeConflictDialogCaption = new("Solve merge conflict");

    private readonly TranslationString _conflictedFilesContextMenuText = new("Solve");
    private readonly TranslationString _openMergeToolItemText = new("Open in");
    private readonly TranslationString _button1Text = new("Open in");

    private readonly TranslationString _contextChooseLocalRebaseText = new("Choose local/current (theirs)");
    private readonly TranslationString _changesTakeOnlyLocalRebaseTooltip = new("Take only the changes from the branch you are rebasing onto");
    private readonly TranslationString _changesLocalRebaseTooltip = new("Changes from the branch you are rebasing onto");
    private readonly TranslationString _contextChooseRemoteRebaseText = new("Choose remote/incoming (ours)");
    private readonly TranslationString _changesTakeOnlyRemoteRebaseTooltip = new("Take only the changes from the branch you are rebasing");
    private readonly TranslationString _changesRemoteRebaseTooltip = new("Changes from the branch you are rebasing");

    private readonly TranslationString _contextChooseLocalMergeText = new("Choose local/current (ours)");
    private readonly TranslationString _changesTakeOnlyLocalMergeTooltip = new("Take only the changes from the current branch");
    private readonly TranslationString _changesLocalMergeTooltip = new("Changes from the current branch");
    private readonly TranslationString _contextChooseRemoteMergeText = new("Choose remote/incoming (theirs)");
    private readonly TranslationString _changesTakeOnlyRemoteMergeTooltip = new("Take only the changes from the branch you are merging");
    private readonly TranslationString _changesRemoteMergeTooltip = new("Changes from the branch you are merging");

    private readonly TranslationString _contextChooseBaseTooltip = new("Take no changes and revert to base content!");

    private readonly TranslationString _noBaseFileMergeCaption = new("Merge");

    private readonly TranslationString _chooseBaseFileFailedText = new("Choose base file failed.");
    private readonly TranslationString _chooseLocalFileFailedText = new("Choose local file failed.");
    private readonly TranslationString _chooseRemoteFileFailedText = new("Choose remote file failed.");
    private readonly TranslationString _chooseFileFailedDetailFormat = new("File: {0}");

    private readonly TranslationString _currentFormatFilter =
        new("Current format (*.{0})");
    private readonly TranslationString _allFilesFilter =
        new("All files (*.*)");

    private readonly TranslationString _abortCurrentOperation =
        new("You can abort the current conflict resolution by resetting hard." + Environment.NewLine +
            "All changes since the last commit will be deleted." + Environment.NewLine +
            Environment.NewLine + "Do you want to reset the changes?");

    private readonly TranslationString _resetCaption = new("Reset");

    private readonly TranslationString _areYouSureYouWantDeleteFiles =
        new("Are you sure you want to DELETE all changes?" + Environment.NewLine +
            Environment.NewLine + "This action cannot be made undone.");

    private readonly TranslationString _areYouSureYouWantDeleteFilesCaption = new("WARNING!");

    private readonly TranslationString _failureWhileOpenFile = new("Open temporary file failed.");
    private readonly TranslationString _failureWhileSaveFile = new("Save file failed.");

    #endregion

    private enum ConflictResolutionPreference
    {
        None = 0,
        KeepLocal = 1,
        KeepRemote = 2,
        KeepBase = 3
    }

    private readonly IFullPathResolver _fullPathResolver;
    private ConflictResolutionPreference _solveMergeConflictDialogResult;
    private bool _solveMergeConflictApplyToAll;
    private string? _solveMergeConflictDialogCheckboxText;
    private int _filesDeletedLocallyAndModifiedRemotelyCount;
    private int _filesModifiedLocallyAndDeletedRemotelyCount;
    private int _filesRemainedCount;
    private int _filesDeletedLocallyAndModifiedRemotelySolved;
    private int _filesModifiedLocallyAndDeletedRemotelySolved;
    private int _conflictItemsCount;
    private readonly CancellationTokenSequence _customDiffToolsSequence = new();
    private readonly CancellationTokenSequence _mergeToolSequence = new();
    private bool _mergeToolRunning;
    private bool _inTheMiddleOfRebase;
    private bool _sortAscending = true;
    private Action<TaskDialogPage>? _solveMergeConflictDialogPageCreatedForTests;

    public FormResolveConflicts()
    {
        InitializeComponent();
        InitializeComplete();
        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
    }

    // The single visible WinForms grid column becomes the list item template
    public FormResolveConflicts(IGitUICommands commands, bool offerCommit = true)
        : base(commands, true)
    {
        InitializeComponent();

        ConflictedFiles.ItemTemplate = new FuncDataTemplate<object>(
            (item, _) => new TextBlock { Text = item is ConflictData conflict ? conflict.Filename : string.Empty },
            supportsRecycling: false);

        // TODO the Author property does not exist on the target type
        ConflictedFiles.AddColumns(FileName, authorDataGridViewTextBoxColumn1);
        FileName.PointerReleased += FileName_ColumnHeaderMouseClick;

        ConflictedFiles.AddHandler(PointerPressedEvent, ConflictedFiles_CellMouseDown, RoutingStrategies.Tunnel);
        ConflictedFiles.SelectionChanged += ConflictedFiles_SelectionChanged;
        ConflictedFiles.DoubleTapped += ConflictedFiles_DoubleClick;
        ConflictedFiles.KeyDown += ConflictedFiles_KeyDown;
        ConflictedFilesContextMenu.Opening += ConflictedFilesContextMenu_Opening;
        OpenMergetool.Click += OpenMergetool_Click;
        customMergetool.Click += customMergetool_Click;
        ContextMarkAsSolved.Click += ContextMarkAsSolved_Click;
        ContextChooseLocal.Click += ContextChooseLocal_Click;
        ContextChooseRemote.Click += ContextChooseRemote_Click;
        ContextChooseBase.Click += ContextChooseBase_Click;
        ContextOpenLocalWith.Click += ContextOpenLocalWith_Click;
        ContextOpenRemoteWith.Click += ContextOpenRemoteWith_Click;
        ContextOpenBaseWith.Click += ContextOpenBaseWith_Click;
        ContextSaveLocalAs.Click += ContextSaveLocalAs_Click;
        ContextSaveRemoteAs.Click += ContextSaveRemoteAs_Click;
        ContextSaveBaseAs.Click += ContextSaveBaseAs_Click;
        openToolStripMenuItem.Click += openToolStripMenuItem_Click;
        openWithToolStripMenuItem.Click += openWithToolStripMenuItem_Click;
        openFolderToolStripMenuItem.Click += openFolderToolStripMenuItem_Click;
        fileHistoryToolStripMenuItem.Click += fileHistoryToolStripMenuItem_Click;
        merge.Click += merge_Click;
        openMergeToolBtn.Click += OpenMergetool_Click;
        startMergetool.Click += Mergetool_Click;
        Rescan.Click += Rescan_Click;
        Reset.Click += Reset_Click;

        AcceptButton = merge;

        InitializeComplete();
        _offerCommit = offerCommit;
        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);

        HotkeysEnabled = true;

        return;

        // Avalonia needs an explicit header action to sort and republish the items.
        void FileName_ColumnHeaderMouseClick(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left)
            {
                return;
            }

            ConflictData[] selection = ConflictedFiles.SelectedItems?.Cast<ConflictData>().ToArray() ?? [];
            SortableConflictDataList sorted = new();
            sorted.AddRange(ConflictedFiles.Items.Cast<ConflictData>());
            System.ComponentModel.PropertyDescriptor column =
                System.ComponentModel.TypeDescriptor.GetProperties(typeof(ConflictData))[nameof(ConflictData.Filename)]!;
            ((System.ComponentModel.IBindingList)sorted).ApplySort(
                column,
                _sortAscending ? System.ComponentModel.ListSortDirection.Ascending : System.ComponentModel.ListSortDirection.Descending);
            _sortAscending = !_sortAscending;
            ConflictedFiles.ItemsSource = sorted;
            foreach (ConflictData selected in selection)
            {
                ConflictedFiles.SelectedItems!.Add(selected);
            }

            e.Handled = true;
        }
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        translation.AddTranslationItem(nameof(FormResolveConflicts), nameof(FileName), "HeaderText", "Filename");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        string? text = translation.TranslateItem(nameof(FormResolveConflicts), nameof(FileName), "HeaderText", () => "Filename");
        if (!string.IsNullOrEmpty(text) && FileName.Content is TextBlock label)
        {
            label.Text = text;
        }
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        _thereWhereMergeConflicts = Module.InTheMiddleOfConflictedMerge();
        merge.Focus();

        LoadHotkeys(HotkeySettingsName);

        // WinForms raises the Load event after OnRuntimeLoad; keep that order so
        // Initialize() sees _thereWhereMergeConflicts.
        FormResolveConflicts_Load(this, e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _mergeToolSequence.Dispose();
        _customDiffToolsSequence.Dispose();
        base.OnClosed(e);
    }

    private void Mergetool_Click(object sender, EventArgs e)
    {
        RunMergeToolOperation(async (module, cancellationToken) =>
        {
            // The captured Git executable already supplies the repository working directory.
            await Task.Run(() => module.RunMergeTool(), cancellationToken);
            if (IsCurrentMergeToolOperation(module, cancellationToken))
            {
                Initialize();
            }
        });
    }

    private readonly bool _offerCommit;
    private bool _thereWhereMergeConflicts;

    private void FormResolveConflicts_Load(object sender, EventArgs e)
    {
        InitMergetool();
        Initialize();
    }

    private void Initialize()
    {
        using (WaitCursorScope.Enter())
        {
            _inTheMiddleOfRebase = Module.InTheMiddleOfRebase();

            int oldSelectedRow = 0;
            bool isLastRow = false;
            if (ConflictedFiles.SelectedIndex >= 0)
            {
                oldSelectedRow = ConflictedFiles.SelectedIndex;
                isLastRow = ConflictedFiles.ItemCount - 1 == oldSelectedRow;
            }

            SortableConflictDataList conflictDataList = new();
            conflictDataList.AddRange(ThreadHelper.JoinableTaskFactory.Run(() => Module.GetConflictsAsync()));
            _sortAscending = true;
            ConflictedFiles.ItemsSource = conflictDataList;

            // if the last row was previously selected, select the last row again
            if (isLastRow && oldSelectedRow >= ConflictedFiles.ItemCount)
            {
                oldSelectedRow = Math.Max(0, ConflictedFiles.ItemCount - 1);
            }

            // as part of replacing the items source, the selection is cleared
            // if previously another row was selected, we need to reset the selection,
            // and select the desired row
            if (ConflictedFiles.ItemCount > oldSelectedRow)
            {
                // select the desired row
                ConflictedFiles.SelectedIndex = oldSelectedRow;
                ConflictedFiles.ScrollIntoView(oldSelectedRow);
            }

            // Update UI after tool configuration is known
            UpdateConflictedFilesMenu();

            Avalonia.Automation.AutomationProperties.SetName(ConflictedFilesContextMenu, _conflictedFilesContextMenuText.Text);
            OpenMergetool.Header = _openMergeToolItemText.Text + " " + _mergetool;
            openMergeToolBtn.Content = _button1Text.Text + " " + _mergetool;

            if (_inTheMiddleOfRebase)
            {
                ContextChooseLocal.Header = _contextChooseLocalRebaseText.Text;
                ToolTip.SetTip(ContextChooseLocal, _changesTakeOnlyLocalRebaseTooltip.Text);
                labelLocalCurrent.Text = labelLocalCurrent.Text!.UpdateSuffixWithinParenthesis(_theirs.Text);
                ToolTip.SetTip(labelLocalCurrent, _changesLocalRebaseTooltip.Text);

                ContextChooseRemote.Header = _contextChooseRemoteRebaseText.Text;
                ToolTip.SetTip(ContextChooseRemote, _changesTakeOnlyRemoteRebaseTooltip.Text);
                labelRemoteIncoming.Text = labelRemoteIncoming.Text!.UpdateSuffixWithinParenthesis(_ours.Text);
                ToolTip.SetTip(labelRemoteIncoming, _changesRemoteRebaseTooltip.Text);
            }
            else
            {
                ContextChooseLocal.Header = _contextChooseLocalMergeText.Text;
                ToolTip.SetTip(ContextChooseLocal, _changesTakeOnlyLocalMergeTooltip.Text);
                labelLocalCurrent.Text = labelLocalCurrent.Text!.UpdateSuffixWithinParenthesis(_ours.Text);
                ToolTip.SetTip(labelLocalCurrent, _changesLocalMergeTooltip.Text);

                ContextChooseRemote.Header = _contextChooseRemoteMergeText.Text;
                ToolTip.SetTip(ContextChooseRemote, _changesTakeOnlyRemoteMergeTooltip.Text);
                labelRemoteIncoming.Text = labelRemoteIncoming.Text!.UpdateSuffixWithinParenthesis(_theirs.Text);
                ToolTip.SetTip(labelRemoteIncoming, _changesRemoteMergeTooltip.Text);
            }

            ToolTip.SetTip(ContextChooseBase, _contextChooseBaseTooltip.Text);

            if (!Module.InTheMiddleOfConflictedMerge() && _thereWhereMergeConflicts)
            {
                UICommands.UpdateSubmodules(this);

                if (!Module.InTheMiddleOfPatch() && !_inTheMiddleOfRebase && _offerCommit)
                {
                    bool commitConfirmed = MessageBoxes.ConfirmSuppressible(this, _allConflictsResolved.Text, _allConflictsResolvedCaption.Text, AppSettings.DontConfirmCommitAfterConflictsResolved);

                    if (commitConfirmed)
                    {
                        UICommands.StartCommitDialog(this);
                    }
                }

                Close();
            }

            LoadCustomMergetools();
        }
    }

    private void Rescan_Click(object sender, EventArgs e)
    {
        Initialize();
    }

    private string? _mergetool;
    private string? _mergetoolCmd;
    private string? _mergetoolPath;

    private ConflictData GetConflict()
    {
        return (ConflictData)ConflictedFiles.SelectedItems![0]!;
    }

    private (IReadOnlyList<ConflictData> conflicts,
        IReadOnlyList<ConflictData> filesDeletedLocallyAndModifiedRemotely,
        IReadOnlyList<ConflictData> filesModifiedLocallyAndDeletedRemotely,
        IReadOnlyList<ConflictData> filesRemaining) GetConflicts()
    {
        IReadOnlyList<ConflictData> conflicts = ConflictedFiles.SelectedItems!
            .Cast<ConflictData>()
            .ToArray();

        _conflictItemsCount = conflicts.Count;
        StartProgressBarWithMaxValue(_conflictItemsCount);

        List<ConflictData> filesDeletedLocallyAndModifiedRemotely = [];
        List<ConflictData> filesModifiedLocallyAndDeletedRemotely = [];
        List<ConflictData> filesRemaining = [];

        // Insert(0, conflictData) is needed the task dialog shows the same order of files as selected in the grid
        foreach (ConflictData conflictData in conflicts)
        {
            if (string.IsNullOrEmpty(conflictData.Local.Filename) && !string.IsNullOrEmpty(conflictData.Remote.Filename))
            {
                filesDeletedLocallyAndModifiedRemotely.Insert(0, conflictData);
            }
            else if (!string.IsNullOrEmpty(conflictData.Local.Filename) && string.IsNullOrEmpty(conflictData.Remote.Filename))
            {
                filesModifiedLocallyAndDeletedRemotely.Insert(0, conflictData);
            }
            else
            {
                filesRemaining.Insert(0, conflictData);
            }
        }

        _filesDeletedLocallyAndModifiedRemotelyCount = filesDeletedLocallyAndModifiedRemotely.Count;
        _filesModifiedLocallyAndDeletedRemotelyCount = filesModifiedLocallyAndDeletedRemotely.Count;
        _filesRemainedCount = filesRemaining.Count;
        _filesDeletedLocallyAndModifiedRemotelySolved = _filesDeletedLocallyAndModifiedRemotelyCount;
        _filesModifiedLocallyAndDeletedRemotelySolved = _filesModifiedLocallyAndDeletedRemotelyCount;

        return (conflicts, filesDeletedLocallyAndModifiedRemotely, filesModifiedLocallyAndDeletedRemotely, filesRemaining);
    }

    private string GetFileName()
    {
        return GetConflict().Filename;
    }

    private static string FixPath(string? path)
    {
        return (path ?? "").ToNativePath();
    }

    private void LoadCustomMergetools()
    {
        List<CustomDiffMergeTool> menus =
        [
            new(customMergetool, customMergetool_Click),
        ];

        const int ToolDelay = 500;
        new CustomDiffMergeToolProvider().LoadCustomDiffMergeTools(
            Module,
            menus,
            isDiff: false,
            ToolDelay,
            cancellationToken: _customDiffToolsSequence.Next());
    }

    private readonly Dictionary<string, string> _mergeScripts = new()
    {
        { ".doc", "merge-doc.js" },
        { ".docx", "merge-doc.js" },
        { ".docm", "merge-doc.js" },
        { ".ods", "merge-ods.vbs" },
        { ".odt", "merge-ods.vbs" },
        { ".sxw", "merge-ods.vbs" },
    };

    private bool TryMergeWithScript(string fileName, string? baseFileName, string? localFileName, string? remoteFileName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            string? extension = Path.GetExtension(fileName)?.ToLower();
            if (extension?.Length <= 1)
            {
                return false;
            }

            string dir = Path.Join(Path.GetDirectoryName(WinFormsShims.Application.ExecutablePath)!, "Diff-Scripts").EnsureTrailingPathSeparator();
            if (Directory.Exists(dir))
            {
                if (_mergeScripts.TryGetValue(extension!, out string? mergeScript) &&
                    File.Exists(Path.Join(dir!, mergeScript)))
                {
                    if (MessageBoxes.Show(this, string.Format(_uskUseCustomMergeScript.Text, mergeScript),
                                        _uskUseCustomMergeScriptCaption.Text, WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) ==
                        WinFormsShims.DialogResult.Yes)
                    {
                        UseMergeWithScript(fileName, Path.Join(dir, mergeScript), baseFileName, localFileName, remoteFileName);

                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, "Merge using script failed.\n" + ex, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        }

        return false;
    }

    private void UseMergeWithScript(string fileName, string mergeScript, string? baseFileName, string? localFileName, string? remoteFileName)
    {
        // get timestamp of file before merge. This is an extra check to verify if merge was successfully
        string? filePath = _fullPathResolver.Resolve(fileName);
        DateTime lastWriteTimeBeforeMerge = File.Exists(filePath) ? File.GetLastWriteTime(filePath) : DateTime.Now;

        ArgumentBuilder args =
        [
            mergeScript.Quote(),
            FixPath(filePath).Quote(),
            FixPath(remoteFileName).Quote(),
            FixPath(localFileName).Quote(),
            FixPath(baseFileName).Quote()
        ];

        new Executable("wscript", Module.WorkingDir).Start(args);

        if (MessageBoxes.Show(this, string.Format(_askMergeConflictSolvedAfterCustomMergeScript.Text,
            FixPath(filePath)), _askMergeConflictSolvedCaption.Text,
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes)
        {
            DateTime lastWriteTimeAfterMerge = File.Exists(filePath) ? File.GetLastWriteTime(filePath) : lastWriteTimeBeforeMerge;

            // The file is not modified, do not stage file and present warning
            if (lastWriteTimeBeforeMerge == lastWriteTimeAfterMerge)
            {
                MessageBoxes.Show(this, _fileUnchangedAfterMerge.Text, "Information", WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Information);
            }
            else
            {
                StageFile(fileName);
            }
        }

        Initialize();
        if (File.Exists(baseFileName))
        {
            File.Delete(baseFileName);
        }

        if (File.Exists(remoteFileName))
        {
            File.Delete(remoteFileName);
        }

        if (File.Exists(localFileName))
        {
            File.Delete(localFileName);
        }
    }

    private void Use2WayMerge(ref string arguments)
    {
        Validates.NotNull(_mergetool);
        string mergeToolLower = _mergetool.ToLowerInvariant();
        switch (mergeToolLower)
        {
            case "kdiff3":
            case "diffmerge":
            case "smerge":
                arguments = arguments.Replace("\"$BASE\"", "");
                break;
            case "tortoisemerge":
                arguments = arguments.Replace("-base:\"$BASE\"", "").Replace("/base:\"$BASE\"", "");
                arguments = arguments.Replace("mine:\"$LOCAL\"", "base:\"$LOCAL\"");
                break;
        }
    }

    private enum ItemType
    {
        File,
        Directory,
        Submodule
    }

    private ItemType GetItemType(string filename)
    {
        string? fullname = _fullPathResolver.Resolve(filename);
        if (Directory.Exists(fullname) && !File.Exists(fullname))
        {
            if (Module.IsSubmodule(filename.Trim()))
            {
                return ItemType.Submodule;
            }

            return ItemType.Directory;
        }

        return ItemType.File;
    }

    private void ConflictedFiles_DoubleClick(object sender, EventArgs e)
    {
        OpenMergeTool();
    }

    private void StopAndHideProgressBar()
    {
        progressBar.IsVisible = false;
    }

    private void IncrementProgressBarValue()
    {
        progressBar.Value++;
    }

    private void StartProgressBarWithMaxValue(int maximum)
    {
        progressBar.Minimum = 0;
        progressBar.Maximum = maximum;
        progressBar.Value = 0;
        progressBar.IsVisible = true;
    }

    private async Task ResolveItemConflictAsync(ConflictData item, IGitModule module, CancellationToken cancellationToken)
    {
        ItemType itemType = GetItemType(item.Filename);
        if (itemType == ItemType.Submodule)
        {
            using FormMergeSubmodule form = new(UICommands, item.Filename);
            if (form.ShowDialog(this) == WinFormsShims.DialogResult.OK && IsCurrentMergeToolOperation(module, cancellationToken))
            {
                StageFile(item.Filename);
            }
        }
        else if (itemType == ItemType.File)
        {
            await ResolveFilesConflictAsync(item, module, cancellationToken);
        }
    }

    private async Task ResolveFilesConflictAsync(ConflictData item, IGitModule module, CancellationToken cancellationToken)
    {
        (string? baseFile, string? localFile, string? remoteFile) = module.CheckoutConflictedFiles(item);

        try
        {
            if (CheckForLocalRevision(item) && IsCurrentMergeToolOperation(module, cancellationToken)
                && CheckForRemoteRevision(item) && IsCurrentMergeToolOperation(module, cancellationToken))
            {
                if (TryMergeWithScript(item.Filename, baseFile, localFile, remoteFile)
                    || !IsCurrentMergeToolOperation(module, cancellationToken))
                {
                    return;
                }

                if (FileHelper.IsBinaryFileName(module, item.Local.Filename))
                {
                    if (MessageBoxes.Show(this, string.Format(_fileIsBinary.Text, _mergetool),
                            TranslatedStrings.Warning, WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Warning,
                            WinFormsShims.MessageBoxDefaultButton.Button2) == WinFormsShims.DialogResult.No)
                    {
                        if (IsCurrentMergeToolOperation(module, cancellationToken))
                        {
                            BinaryFilesChooseLocalBaseRemote(item);
                        }

                        return;
                    }
                }

                if (string.IsNullOrWhiteSpace(_mergetoolCmd) || string.IsNullOrWhiteSpace(_mergetoolPath))
                {
                    using (FormBusyScope.Enter(this))
                    {
                        // mergetool is set, but arguments cannot be manipulated
                        await Task.Run(() => module.RunMergeTool(item.Filename), cancellationToken);
                    }

                    // git-mergetool does not provide exit status, do not stage
                    return;
                }

                string arguments = _mergetoolCmd;

                // Check if there is a base file. If not, ask user to fall back to 2-way merge.
                // git doesn't support 2-way merge, but we can try to adjust attributes to fix this.
                // For kdiff3 this is easy; just remove the 3rd file from the arguments. Since the
                // filenames are quoted, this takes a little extra effort. We need to remove these
                // quotes also. For other tools a little bit more magic is needed.
                if (item.Base.Filename is null)
                {
                    string text = string.Format(_noBaseRevision.Text, item.Filename);
                    WinFormsShims.DialogResult result = MessageBoxes.Show(this, text, _noBaseFileMergeCaption.Text,
                        WinFormsShims.MessageBoxButtons.YesNoCancel, WinFormsShims.MessageBoxIcon.Question);
                    if (result == WinFormsShims.DialogResult.Yes)
                    {
                        Use2WayMerge(ref arguments);
                    }

                    if (result == WinFormsShims.DialogResult.Cancel || !IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        return;
                    }
                }

                arguments = arguments.Replace("$BASE", baseFile);
                arguments = arguments.Replace("$LOCAL", localFile);
                arguments = arguments.Replace("$REMOTE", remoteFile);
                arguments = arguments.Replace("$MERGED", item.Filename);

                // get timestamp of file before merge. This is an extra check to verify if merge was successful
                string? filePath = _fullPathResolver.Resolve(item.Filename);
                DateTime lastWriteTimeBeforeMerge = File.Exists(filePath) ? File.GetLastWriteTime(filePath) : DateTime.Now;

                ExecutionResult res;
                try
                {
                    using (FormBusyScope.Enter(this))
                    {
                        res = await ExternalToolLauncher.Current.CreateExecutable(_mergetoolPath, module.WorkingDir, ref arguments).ExecuteAsync(arguments, throwOnErrorExit: false);
                    }
                }
                catch (PlatformNotSupportedException exception)
                {
                    if (IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        MessageBoxes.FailedToRunShell(this, _mergetoolPath, exception);
                    }

                    return;
                }
                catch (Exception)
                {
                    if (IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        string text = string.Format(_errorStartingMergetool.Text, _mergetoolPath);
                        MessageBoxes.Show(this, text, _noBaseFileMergeCaption.Text,
                            WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                    }

                    return;
                }

                if (!IsCurrentMergeToolOperation(module, cancellationToken))
                {
                    return;
                }

                if (res.ExitCode == 69 && FlatpakEnvironment.IsFlatpak())
                {
                    MessageBoxes.FailedToRunShell(this, _mergetoolPath, new PlatformNotSupportedException(res.AllOutput));
                    return;
                }

                DateTime lastWriteTimeAfterMerge = File.Exists(filePath) ? File.GetLastWriteTime(filePath) : lastWriteTimeBeforeMerge;

                // Check exitcode AND timestamp of the file. If exitcode is success and
                // time timestamp is changed, we are pretty sure the merge was done.
                if (res.ExitedSuccessfully && lastWriteTimeBeforeMerge != lastWriteTimeAfterMerge)
                {
                    StageFile(item.Filename);
                }

                // If the exitcode is 1, but the file is changed, ask if the merge conflict is solved.
                // If the exitcode is 0, but the file is not changed, ask if the merge conflict is solved.
                if ((res.ExitCode == 1 && lastWriteTimeBeforeMerge != lastWriteTimeAfterMerge) ||
                    (res.ExitCode == 0 && lastWriteTimeBeforeMerge == lastWriteTimeAfterMerge))
                {
                    if (MessageBoxes.Show(this, _askMergeConflictSolved.Text, _askMergeConflictSolvedCaption.Text,
                        WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes
                        && IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        StageFile(item.Filename);
                    }
                }
            }
        }
        finally
        {
            DeleteTemporaryFile(baseFile);
            DeleteTemporaryFile(localFile);
            DeleteTemporaryFile(remoteFile);
        }

        return;

        static void DeleteTemporaryFile(string? path)
        {
            if (path is not null && File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private bool InitMergetool()
    {
        // All _mergetool related is for native
        Executable nativeGit = new(AppSettings.GitCommand, Module.WorkingDir);
        EffectiveGitConfigSettings nativeSettings = new(nativeGit);
        if (GitVersion.CurrentVersion(nativeGit).SupportGuiMergeTool)
        {
            _mergetool = nativeSettings.GetValue(SettingKeyString.MergeToolKey);
        }

        // Fallback and older Git
        if (string.IsNullOrEmpty(_mergetool))
        {
            _mergetool = nativeSettings.GetValue(SettingKeyString.MergeToolNoGuiKey);
        }

        if (string.IsNullOrEmpty(_mergetool))
        {
            MessageBoxes.Show(this, _noMergeTool.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            return false;
        }

        using (WaitCursorScope.Enter())
        {
            _mergetoolCmd = nativeSettings.GetValue($"mergetool.{_mergetool}.cmd");
            _mergetoolPath = nativeSettings.GetValue($"mergetool.{_mergetool}.path");

            // Temporary compatibility with GE <3.3
            if (_mergetool == "kdiff3")
            {
                if (string.IsNullOrEmpty(_mergetoolPath))
                {
                    _mergetoolPath = "kdiff3";
                }

                if (string.IsNullOrEmpty(_mergetoolCmd))
                {
                    _mergetoolCmd = "\"$BASE\" \"$LOCAL\" \"$REMOTE\" -o \"$MERGED\"";
                }
            }

            if (OperatingSystem.IsWindows() && _mergetoolCmd is not null)
            {
                // This only works when on Windows....
                const string executablePattern = ".exe";
                int idx = _mergetoolCmd.IndexOf(executablePattern);
                if (idx >= 0)
                {
                    _mergetoolPath = _mergetoolCmd[..(idx + executablePattern.Length + 1)].Trim('\"', ' ');
                    _mergetoolCmd = _mergetoolCmd[(idx + executablePattern.Length + 1)..];
                }
            }

            // Avalonia: Unix tools and Flatpak app commands include their executable without the Windows .exe suffix.
            _mergetoolCmd = PlatformToolLocator.GetArguments(_mergetoolPath, _mergetoolCmd);

            try
            {
                // Cross-platform constraint: host executable paths must be checked in the host namespace.
                if (!ExternalToolLauncher.Current.TryFindFullPath(_mergetoolPath, out string? fullPath))
                {
                    MessageBoxes.Show(this, _noMergeToolConfigured.Text, TranslatedStrings.Warning, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Warning);
                    return false;
                }

                _mergetoolPath = fullPath;
            }
            catch (PlatformNotSupportedException exception)
            {
                MessageBoxes.FailedToRunShell(this, _mergetoolPath!, exception);
                return false;
            }
        }

        return true;
    }

    private bool ShowAbortMessage()
    {
        if (MessageBoxes.Show(_abortCurrentOperation.Text, _resetCaption.Text,
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes)
        {
            if (MessageBoxes.ConfirmSuppressible(this, _areYouSureYouWantDeleteFiles.Text, _areYouSureYouWantDeleteFilesCaption.Text, AppSettings.DontConfirmSecondAbortConfirmation, icon: TaskDialogIcon.Warning))
            {
                return true;
            }
        }

        return false;
    }

    private void Reset_Click(object sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            if (ShowAbortMessage())
            {
                Module.Reset(ResetMode.Hard);
                Close();
            }
        }
    }

    private string GetRemoteSideString() => _inTheMiddleOfRebase ? _ours.Text : _theirs.Text;

    private string GetLocalSideString() => _inTheMiddleOfRebase ? _theirs.Text : _ours.Text;

    private string GetShortHash(ConflictedFileData item)
        => $"@{(item.ObjectId.IsZero ? _deleted.Text : item.ObjectId.ToShortString())}";

    private void ConflictedFiles_SelectionChanged(object? sender, EventArgs e)
    {
        UpdateConflictedFilesMenu();
    }

    private void UpdateConflictedFilesMenu()
    {
        // NOTE we use WaitCursorScope here as Avalonia needs explicit cursor restoration after the operation
        using (WaitCursorScope.Enter(cursor: null, requiredWindow: this))
        {
            baseFileName.Text = localFileName.Text = remoteFileName.Text = "";
            if (HasMultipleRowsSelected())
            {
                HandleMultipleSelect();
            }
            else if (HasOneRowSelected())
            {
                HandleSingleSelect();
            }
        }
    }

    private bool HasOneRowSelected()
    {
        return ConflictedFiles.SelectedItems?.Count == 1;
    }

    private bool HasMultipleRowsSelected()
    {
        return ConflictedFiles.SelectedItems?.Count > 1;
    }

    private void HandleMultipleSelect()
    {
        SetAvailableCommands(false);
    }

    private void SetAvailableCommands(bool enabled)
    {
        // Disable extra GE processing if path or cmd is not set
        bool mergeToolExtrasConfigured = !string.IsNullOrWhiteSpace(_mergetoolPath) || !string.IsNullOrWhiteSpace(_mergetoolCmd);
        OpenMergetool.IsEnabled = enabled && mergeToolExtrasConfigured;
        customMergetool.IsEnabled = enabled;
        openMergeToolBtn.IsEnabled = enabled && mergeToolExtrasConfigured;
        ContextOpenLocalWith.IsEnabled = enabled;
        ContextOpenRemoteWith.IsEnabled = enabled;
        ContextOpenBaseWith.IsEnabled = enabled;
        ContextSaveLocalAs.IsEnabled = enabled;
        ContextSaveRemoteAs.IsEnabled = enabled;
        ContextSaveBaseAs.IsEnabled = enabled;
        openToolStripMenuItem.IsEnabled = enabled;
        openWithToolStripMenuItem.IsEnabled = enabled;
        openFolderToolStripMenuItem.IsEnabled = enabled;
        fileHistoryToolStripMenuItem.IsEnabled = enabled;
    }

    private void HandleSingleSelect()
    {
        SetAvailableCommands(true);

        ConflictData item = GetConflict();

        bool baseFileExists = !string.IsNullOrEmpty(item.Base.Filename);
        bool localFileExists = !string.IsNullOrEmpty(item.Local.Filename);
        bool remoteFileExists = !string.IsNullOrEmpty(item.Remote.Filename);

        string remoteSide = GetRemoteSideString();
        string localSide = GetLocalSideString();

        conflictDescription.Text = (baseFileExists, localFileExists, remoteFileExists) switch
        {
            (true, true, true) => string.Format(_fileChangeLocallyAndRemotely.Text, localSide, remoteSide),
            (false, true, true) => string.Format(_fileCreatedLocallyAndRemotely.Text, localSide, remoteSide),
            (true, false, true) => string.Format(_fileDeletedLocallyAndModifiedRemotely.Text, localSide, remoteSide),
            (true, true, false) => string.Format(_fileModifiedLocallyAndDeletedRemotely.Text, localSide, remoteSide),
            (true, false, false) => string.Format(_fileDeletedLocallyAndRemotely.Text, localSide, remoteSide),

            // Describing nothing is better than keeping the description of the file selected before
            _ => string.Empty
        };

        baseFileName.Text = baseFileExists ? item.Base.Filename : _noBase.Text;
        localFileName.Text = localFileExists ? item.Local.Filename : _deleted.Text;
        remoteFileName.Text = remoteFileExists ? item.Remote.Filename : _deleted.Text;

        ItemType itemType = GetItemType(item.Filename);
        if (itemType == ItemType.Submodule)
        {
            baseFileName.Text += GetShortHash(item.Base);
            localFileName.Text += GetShortHash(item.Local);
            remoteFileName.Text += GetShortHash(item.Remote);
        }
    }

    private void ContextChooseBase_Click(object sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            // Each context-menu action is a fresh batch: an "apply to all" choice left ticked by a
            // previous, unrelated action (e.g. choose local) must not silently carry over here.
            _solveMergeConflictApplyToAll = false;

            foreach (ConflictData conflictItem in GetConflicts().conflicts)
            {
                if (CheckForBaseRevision(conflictItem))
                {
                    ChooseBaseOnConflict(conflictItem.Base.Filename);
                }

                IncrementProgressBarValue();
            }

            StopAndHideProgressBar();
            Initialize();
        }
    }

    private void ChooseBaseOnConflict(string fileName)
    {
        if (!Module.HandleConflictSelectSide(fileName, "BASE", out string errorMessage))
        {
            MessageBoxes.ShowError(this, $"{_chooseBaseFileFailedText.Text}{Environment.NewLine}{Environment.NewLine}{string.Format(_chooseFileFailedDetailFormat.Text, fileName)}{Environment.NewLine}{errorMessage}", TranslatedStrings.Error);
        }
    }

    private void ContextChooseLocal_Click(object sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            // Each context-menu action is a fresh batch: an "apply to all" choice left ticked by a
            // previous, unrelated action (e.g. choose base) must not silently carry over here.
            _solveMergeConflictApplyToAll = false;

            foreach (ConflictData conflictItem in GetConflicts().conflicts)
            {
                if (CheckForLocalRevision(conflictItem))
                {
                    ChooseLocalOnConflict(conflictItem.Filename);
                }

                IncrementProgressBarValue();
            }

            StopAndHideProgressBar();
            Initialize();
        }
    }

    private void ChooseLocalOnConflict(string fileName)
    {
        if (!Module.HandleConflictSelectSide(fileName, "LOCAL", out string errorMessage))
        {
            MessageBoxes.ShowError(this, $"{_chooseLocalFileFailedText.Text}{Environment.NewLine}{Environment.NewLine}{string.Format(_chooseFileFailedDetailFormat.Text, fileName)}{Environment.NewLine}{errorMessage}", TranslatedStrings.Error);
        }
    }

    private void ContextChooseRemote_Click(object sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            // Each context-menu action is a fresh batch: an "apply to all" choice left ticked by a
            // previous, unrelated action (e.g. choose local) must not silently carry over here.
            _solveMergeConflictApplyToAll = false;

            foreach (ConflictData conflictItem in GetConflicts().conflicts)
            {
                if (CheckForRemoteRevision(conflictItem))
                {
                    ChooseRemoteOnConflict(conflictItem.Filename);
                }

                IncrementProgressBarValue();
            }

            StopAndHideProgressBar();
            Initialize();
        }
    }

    private void ChooseRemoteOnConflict(string fileName)
    {
        if (!Module.HandleConflictSelectSide(fileName, "REMOTE", out string errorMessage))
        {
            MessageBoxes.ShowError(this, $"{_chooseRemoteFileFailedText.Text}{Environment.NewLine}{Environment.NewLine}{string.Format(_chooseFileFailedDetailFormat.Text, fileName)}{Environment.NewLine}{errorMessage}", TranslatedStrings.Error);
        }
    }

    private TaskDialogPage CreateSolveMergeConflictTaskDialogPage(string text, string instructionText, string caption, string applyToAllCheckBoxText,
        string keepLocalButtonText, string keepRemoteButtonText, string keepBaseButtonText, (string Text, Action Show)? diff)
    {
        TaskDialogPage page = new()
        {
            Text = text,
            Heading = instructionText,
            Caption = caption,
            Buttons = { TaskDialogButton.Cancel },
            Icon = TaskDialogIcon.Error,
            Verification = new TaskDialogVerificationCheckBox
            {
                Text = applyToAllCheckBoxText
            },
            AllowCancel = true,
            SizeToContent = true
        };

        // Local
        TaskDialogCommandLinkButton btnKeepLocal = new(keepLocalButtonText);
        btnKeepLocal.Click += (s, e) =>
        {
            _solveMergeConflictDialogResult = ConflictResolutionPreference.KeepLocal;
        };

        // Remote
        TaskDialogCommandLinkButton btnKeepRemote = new(keepRemoteButtonText);
        btnKeepRemote.Click += (s, e) =>
        {
            _solveMergeConflictDialogResult = ConflictResolutionPreference.KeepRemote;
        };

        // Base
        TaskDialogCommandLinkButton btnKeepBase = new(keepBaseButtonText);
        btnKeepBase.Click += (s, e) =>
        {
            _solveMergeConflictDialogResult = ConflictResolutionPreference.KeepBase;
        };

        page.Buttons.Add(btnKeepLocal);
        page.Buttons.Add(btnKeepRemote);
        page.Buttons.Add(btnKeepBase);

        // Diff: only a look at the changes, not a resolution. The dialog stays open so that the file is
        // resolved with one of the choices above; hence the diff can never be applied to all files.
        if (diff is { } diffButton)
        {
            TaskDialogCommandLinkButton btnDiff = new(diffButton.Text, _diffBaseWithModifiedButtonDescription.Text)
            {
                AllowCloseDialog = false
            };
            btnDiff.Click += (_, _) => diffButton.Show();
            page.Buttons.Add(btnDiff);
        }

        _solveMergeConflictDialogPageCreatedForTests?.Invoke(page);

        return page;
    }

    private void OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction(Action<ConflictResolutionPreference> selectedMergeAction,
        string dialogText, string dialogInstructionText, string dialogCaption, string dialogFooterCheckboxText,
        string keepLocalButtonText, string keepRemoteButtonText, string keepBaseButtonText, (string Text, Action Show)? diff = null)
    {
        if (!_solveMergeConflictApplyToAll)
        {
            TaskDialogPage page = CreateSolveMergeConflictTaskDialogPage(dialogText, dialogInstructionText, dialogCaption, dialogFooterCheckboxText,
                keepLocalButtonText, keepRemoteButtonText, keepBaseButtonText, diff);

            TaskDialogButton answer = TaskDialog.ShowDialog(this, page);

            // Dismissing the dialog (Cancel/Esc) is not an answer, so it must not be remembered as
            // one, and the previously selected action (from _solveMergeConflictDialogResult) must
            // not be silently (re-)applied to this file.
            if (answer == TaskDialogButton.Cancel)
            {
                return;
            }

            _solveMergeConflictApplyToAll = page.Verification?.Checked ?? false;
        }

        selectedMergeAction(_solveMergeConflictDialogResult);
    }

    private void BinaryFilesChooseLocalBaseRemote(ConflictData item)
    {
        Validates.NotNull(_solveMergeConflictDialogCheckboxText);

        // solveMergeConflictDialogResult gets a value inside of the method "OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction"
        OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction((solveMergeConflictDialogResult) =>
            {
                switch (solveMergeConflictDialogResult)
                {
                    case ConflictResolutionPreference.KeepLocal:
                        // local
                        ChooseLocalOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepRemote:
                        // remote
                        ChooseRemoteOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepBase:
                        // base
                        ChooseBaseOnConflict(item.Filename);
                        break;
                    default:
                        break;
                }
            },
            string.Format(_fileBinaryChooseLocalBaseRemote.Text, item.Local.Filename, GetLocalSideString(), GetRemoteSideString()),
            item.Filename,
            _solveMergeConflictDialogCaption.Text,
            _solveMergeConflictDialogCheckboxText,
            string.Format(_chooseLocalButtonText.Text + " ({0})", GetLocalSideString()),
            string.Format(_chooseRemoteButtonText.Text + " ({0})", GetRemoteSideString()),
            _keepBaseButtonText.Text);
    }

    private bool CheckForBaseRevision(ConflictData item)
    {
        if (!string.IsNullOrEmpty(item.Base.Filename))
        {
            return true;
        }

        Validates.NotNull(_solveMergeConflictDialogCheckboxText);

        // solveMergeConflictDialogResult gets a value inside of the method "OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction"
        OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction((solveMergeConflictDialogResult) =>
            {
                switch (solveMergeConflictDialogResult)
                {
                    case ConflictResolutionPreference.KeepLocal:
                        // local
                        ChooseLocalOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepRemote:
                        // remote
                        ChooseRemoteOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepBase:
                        // delete
                        GitArgumentBuilder args = new("rm")
                        {
                            "--",
                            item.Filename.QuoteNE()
                        };
                        Module.GitExecutable.GetOutput(args);
                        break;
                    default:
                        break;
                }
            },
            string.Format(_fileCreatedLocallyAndRemotelyLong.Text, item.Filename, GetLocalSideString(), GetRemoteSideString()),
            item.Filename,
            _solveMergeConflictDialogCaption.Text,
            _solveMergeConflictDialogCheckboxText,
            string.Format(_chooseLocalButtonText.Text + " ({0})", GetLocalSideString()),
            string.Format(_chooseRemoteButtonText.Text + " ({0})", GetRemoteSideString()),
            _deleteFileButtonText.Text);

        return false;
    }

    private bool CheckForLocalRevision(ConflictData item)
    {
        if (!string.IsNullOrEmpty(item.Local.Filename))
        {
            return true;
        }

        string dialogText = "";
        if (_solveMergeConflictApplyToAll == false && _filesDeletedLocallyAndModifiedRemotelySolved == 1)
        {
            dialogText = string.Format(_fileDeletedLocallyAndModifiedRemotelyLong.Text,
                    item.Filename,
                    GetLocalSideString(),
                    GetRemoteSideString());
        }

        if (_solveMergeConflictApplyToAll == false && _filesDeletedLocallyAndModifiedRemotelySolved > 1)
        {
            if (_filesModifiedLocallyAndDeletedRemotelyCount == 0 && _filesRemainedCount == 0)
            {
                // Task Dialog shows the name of a current file, so the amount of the left files should be minus one. That's why _filesModifiedLocallyAndDeletedRemotelySolved - 1
                dialogText = string.Format(_filesDeletedLocallyAndModifiedRemotelyLongNoOtherFilesSelected.Text, item.Filename, _filesDeletedLocallyAndModifiedRemotelySolved - 1);
            }
            else
            {
                dialogText = string.Format(_filesDeletedLocallyAndModifiedRemotelyLong.Text, item.Filename, _filesDeletedLocallyAndModifiedRemotelySolved - 1, _conflictItemsCount);
            }
        }

        // solveMergeConflictDialogResult gets a value inside of the method "OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction"
        OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction((solveMergeConflictDialogResult) =>
            {
                switch (solveMergeConflictDialogResult)
                {
                    case ConflictResolutionPreference.KeepLocal:
                        // delete
                        GitArgumentBuilder args = new("rm")
                        {
                            "--",
                            item.Filename.QuoteNE()
                        };
                        Module.GitExecutable.GetOutput(args);
                        break;
                    case ConflictResolutionPreference.KeepRemote:
                        // remote
                        ChooseRemoteOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepBase:
                        // base
                        ChooseBaseOnConflict(item.Filename);
                        break;
                    default:
                        break;
                }

                _filesDeletedLocallyAndModifiedRemotelySolved--;
            },
            dialogText,
            item.Filename,
            _solveMergeConflictDialogCaption.Text,
            (_filesDeletedLocallyAndModifiedRemotelySolved > 1) ? string.Format(_solveMergeConflictApplyToAllCheckBoxText.Text, item.Filename, _filesDeletedLocallyAndModifiedRemotelySolved - 1) : string.Empty,
            string.Format(_deleteFileButtonText.Text + " ({0})", GetLocalSideString()),
            string.Format(_keepModifiedButtonText.Text + " ({0})", GetRemoteSideString()),
            string.Format(_keepBaseButtonText.Text + " ({0})", GetLocalSideString()),
            GetDiffBaseWithModified(item, item.Remote, stage: 3, GetRemoteSideString()));

        return false;
    }

    private bool CheckForRemoteRevision(ConflictData item)
    {
        if (!string.IsNullOrEmpty(item.Remote.Filename))
        {
            return true;
        }

        string dialogText = "";
        if (_solveMergeConflictApplyToAll == false && _filesModifiedLocallyAndDeletedRemotelySolved == 1)
        {
            dialogText = string.Format(_fileModifiedLocallyAndDeletedRemotelyLong.Text,
                item.Filename,
                GetLocalSideString(),
                GetRemoteSideString());
        }

        if (_solveMergeConflictApplyToAll == false && _filesModifiedLocallyAndDeletedRemotelySolved > 1)
        {
            if (_filesDeletedLocallyAndModifiedRemotelyCount == 0 && _filesRemainedCount == 0)
            {
                // Task Dialog shows the name of a current file, so the amount of the left files should be minus one. That's why _filesModifiedLocallyAndDeletedRemotelySolved - 1
                dialogText = string.Format(_filesModifiedLocallyAndDeletedRemotelyLongNoOtherFilesSelected.Text, item.Filename, _filesModifiedLocallyAndDeletedRemotelySolved - 1);
            }
            else
            {
                dialogText = string.Format(_filesModifiedLocallyAndDeletedRemotelyLong.Text, item.Filename, _filesModifiedLocallyAndDeletedRemotelySolved - 1, _conflictItemsCount);
            }
        }

        // solveMergeConflictDialogResult gets a value inside of the method "OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction"
        OpenSolveMergeConflictDialogAndExecuteSelectedMergeAction((solveMergeConflictDialogResult) =>
            {
                switch (solveMergeConflictDialogResult)
                {
                    case ConflictResolutionPreference.KeepLocal:
                        // delete
                        ChooseLocalOnConflict(item.Filename);
                        break;
                    case ConflictResolutionPreference.KeepRemote:
                        // remote
                        GitArgumentBuilder args = new("rm")
                        {
                            "--",
                            item.Filename.QuoteNE()
                        };
                        Module.GitExecutable.GetOutput(args);
                        break;
                    case ConflictResolutionPreference.KeepBase:
                        // base
                        ChooseBaseOnConflict(item.Filename);
                        break;
                    default:
                        break;
                }

                _filesModifiedLocallyAndDeletedRemotelySolved--;
            },
            dialogText,
            item.Filename,
            _solveMergeConflictDialogCaption.Text,
            (_filesModifiedLocallyAndDeletedRemotelySolved > 1) ? string.Format(_solveMergeConflictApplyToAllCheckBoxText.Text, item.Filename, _filesModifiedLocallyAndDeletedRemotelySolved - 1) : string.Empty,
            string.Format(_keepModifiedButtonText.Text + " ({0})", GetLocalSideString()),
            string.Format(_deleteFileButtonText.Text + " ({0})", GetRemoteSideString()),
            _keepBaseButtonText.Text,
            GetDiffBaseWithModified(item, item.Local, stage: 2, GetLocalSideString()));

        return false;
    }

    /// <summary>
    ///  Gets the choice to diff the base with the side which still has the file, which is what the
    ///  user needs to see to decide between keeping the modified file and deleting it.
    /// </summary>
    /// <returns><see langword="null"/> if there is no base to diff with.</returns>
    private (string Text, Action Show)? GetDiffBaseWithModified(ConflictData item, ConflictedFileData modified, int stage, string modifiedSide)
    {
        if (item.Base.Filename is not string itemBaseFileName || modified.Filename is not string modifiedFileName)
        {
            return null;
        }

        // Diff the index stages (1 = base, 2 = local, 3 = remote) rather than their blobs,
        // so that the difftool gets file names with the extension of the conflicted file.
        return (string.Format(_diffBaseWithModifiedButtonText.Text + " ({0})", modifiedSide),
            () => Module.OpenFilesWithDifftool($":1:{itemBaseFileName}", $":{stage}:{modifiedFileName}", customTool: null));
    }

    private void OpenMergeTool()
    {
        RunMergeToolOperation(async (module, cancellationToken) =>
        {
            try
            {
                (IReadOnlyList<ConflictData> conflictItems,
                    IReadOnlyList<ConflictData> filesDeletedLocallyAndModifiedRemotely,
                    IReadOnlyList<ConflictData> filesModifiedLocallyAndDeletedRemotely,
                    IReadOnlyList<ConflictData> filesRemaining)
                    = GetConflicts();

                _solveMergeConflictApplyToAll = false;
                foreach (ConflictData conflictData in filesDeletedLocallyAndModifiedRemotely)
                {
                    if (!IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        return;
                    }

                    IncrementProgressBarValue();
                    await ResolveItemConflictAsync(conflictData, module, cancellationToken);
                }

                _solveMergeConflictApplyToAll = false;
                foreach (ConflictData conflictData in filesModifiedLocallyAndDeletedRemotely)
                {
                    if (!IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        return;
                    }

                    IncrementProgressBarValue();
                    await ResolveItemConflictAsync(conflictData, module, cancellationToken);
                }

                _solveMergeConflictDialogCheckboxText = string.Empty; // Hide checkbox "apply to all"
                _solveMergeConflictApplyToAll = false;
                foreach (ConflictData conflictData in filesRemaining)
                {
                    if (!IsCurrentMergeToolOperation(module, cancellationToken))
                    {
                        return;
                    }

                    IncrementProgressBarValue();
                    await ResolveItemConflictAsync(conflictData, module, cancellationToken);
                }
            }
            finally
            {
                _solveMergeConflictApplyToAll = false;
                if (!cancellationToken.IsCancellationRequested)
                {
                    StopAndHideProgressBar();
                    if (ReferenceEquals(Module, module))
                    {
                        Initialize();
                    }
                }
            }
        });
    }

    private void OpenMergetool_Click(object sender, EventArgs e)
    {
        OpenMergeTool();
    }

    private void customMergetool_Click(object? sender, EventArgs e)
    {
        string? customTool = (sender as MenuItem)?.Tag as string;
        RunMergeToolOperation(async (module, cancellationToken) =>
        {
            foreach (ConflictData conflict in GetConflicts().conflicts)
            {
                if (!IsCurrentMergeToolOperation(module, cancellationToken))
                {
                    return;
                }

                await Task.Run(() => module.RunMergeTool(fileName: conflict.Filename, customTool: customTool), cancellationToken);
                if (!IsCurrentMergeToolOperation(module, cancellationToken))
                {
                    return;
                }

                // "main menu" clicked, cancel dropdown manually, invoke default mergetool
                Initialize();
            }
        });
    }

    // Keep the native window and repository that own an external tool request through all awaits.
    private void RunMergeToolOperation(Func<IGitModule, CancellationToken, Task> operation)
    {
        if (_mergeToolRunning || !IsVisible)
        {
            return;
        }

        IGitModule module = Module;
        _mergeToolRunning = true;
        this.InvokeAndForget(async () =>
        {
            try
            {
                CancellationToken cancellationToken = _mergeToolSequence.Next();
                using (FormBusyScope.Enter(this))
                {
                    await operation(module, cancellationToken);
                }
            }
            finally
            {
                _mergeToolRunning = false;
            }
        });
    }

    private bool IsCurrentMergeToolOperation(IGitModule module, CancellationToken cancellationToken)
        => !cancellationToken.IsCancellationRequested && ReferenceEquals(Module, module);

    private void ContextOpenBaseWith_Click(object sender, EventArgs e)
    {
        OpenSideWith("BASE");
    }

    private void ContextOpenLocalWith_Click(object sender, EventArgs e)
    {
        OpenSideWith("LOCAL");
    }

    private void OpenSideWith(string side)
    {
        using (WaitCursorScope.Enter())
        {
            ConflictData conflictData = GetConflict();
            string fileName = conflictData.Filename;
            fileName = PathUtil.GetFileName(fileName);

            string? exportPath = null;
            string? exportError = null;
            string failureMessage = $"{_failureWhileOpenFile.Text}{Environment.NewLine}{Environment.NewLine}{conflictData.Filename}";
            try
            {
                // Each opened side needs its own copy because the external editor can reopen it later.
                using TemporaryFileExport export = new(fileName);
                if (Module.HandleConflictsSaveSide(conflictData.Filename, export.FileName, side))
                {
                    exportPath = export.Retain();
                }
                else
                {
                    exportError = failureMessage;
                }
            }
            catch (Exception ex) when (ex is ExternalOperationException or IOException or UnauthorizedAccessException)
            {
                // The index stage may have disappeared since the dialog loaded the conflict.
                exportError = $"{failureMessage}{Environment.NewLine}{ex.Message}";
            }

            // Framework constraint: finish closing the popup before showing the error or opening the modal chooser.
            ConflictedFilesContextMenu.Close();
            Dispatcher.Post(() =>
            {
                if (exportError is not null)
                {
                    MessageBoxes.Show(this, exportError, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                    return;
                }

                Validates.NotNull(exportPath);
                OsShellUtil.OpenAs(exportPath);
            });
        }
    }

    private void ContextOpenRemoteWith_Click(object sender, EventArgs e)
    {
        OpenSideWith("REMOTE");
    }

    private void ConflictedFiles_CellMouseDown(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(ConflictedFiles).Properties.IsRightButtonPressed)
        {
            if (HasMultipleRowsSelected())
            {
                // do nothing, choices are limited commands already
                return;
            }

            // Select the row under the pointer (the WinForms grid does this itself).
            ListBoxItem? row = (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            int lastRow = row is null ? -1 : ConflictedFiles.IndexFromContainer(row);
            ConflictedFiles.UnselectAll();
            if (lastRow >= 0 && ConflictedFiles.ItemCount > lastRow)
            {
                ConflictedFiles.SelectedIndex = lastRow;
            }

            SetAvailableCommands(true);
        }
    }

    private void SaveAs(string side)
    {
        IXdgDesktopPortal portal = UICommands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!PortalPickerGuard.IsAvailable(portal) || !IsVisible)
        {
            return;
        }

        using (WaitCursorScope.Enter())
        {
            ConflictData conflictData = GetConflict();
            string fileName = PathUtil.GetFileName(conflictData.Filename);
            string? initialDirectory = _fullPathResolver.Resolve(Path.GetDirectoryName(conflictData.Filename));

            // The WinForms SaveFileDialog becomes the Avalonia storage provider
            // (which uses the XDG desktop portal on Linux).
            string ext = Path.GetExtension(fileName);
            string? savePath = DispatcherPump.Wait(async () =>
            {
                return await PortalPickerGuard.SaveFilePathAsync(StorageProvider, new FilePickerSaveOptions
                {
                    SuggestedFileName = fileName,
                    SuggestedStartLocation = initialDirectory is null ? null : await StorageProvider.TryGetFolderFromPathAsync(initialDirectory),
                    DefaultExtension = ext.TrimStart('.'),
                    FileTypeChoices =
                    [
                        new FilePickerFileType(string.Format(_currentFormatFilter.Text, ext.TrimStart('.'))) { Patterns = [$"*{ext}"] },
                        new FilePickerFileType(_allFilesFilter.Text) { Patterns = ["*.*"] },
                    ],
                }, portal, OperatingSystem.IsLinux);
            });

            // The native chooser can report a path after the conflict window closes.
            if (!IsVisible || savePath is null)
            {
                return;
            }

            // Publish the completed Git export with a same-directory rename, including through the Linux document portal.
            using StagedFile stagedFile = new(savePath);
            string exportError = $"{_failureWhileSaveFile.Text}{Environment.NewLine}{Environment.NewLine}{conflictData.Filename}{Environment.NewLine}{savePath}";
            try
            {
                if (Module.HandleConflictsSaveSide(conflictData.Filename, stagedFile.FileName, side))
                {
                    stagedFile.Publish();
                    return;
                }
            }
            catch (Exception ex) when (ex is ExternalOperationException or IOException or UnauthorizedAccessException)
            {
                exportError += $"{Environment.NewLine}{ex.Message}";
            }

            MessageBoxes.Show(this, exportError, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        }
    }

    private void ContextSaveBaseAs_Click(object sender, EventArgs e)
    {
        SaveAs("BASE");
    }

    private void ContextSaveLocalAs_Click(object sender, EventArgs e)
    {
        SaveAs("LOCAL");
    }

    private void ContextSaveRemoteAs_Click(object sender, EventArgs e)
    {
        SaveAs("REMOTE");
    }

    private void ContextMarkAsSolved_Click(object sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            foreach (ConflictData conflict in GetConflicts().conflicts)
            {
                StageFile(conflict.Filename);
            }

            Initialize();
        }
    }

    private void ConflictedFilesContextMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (ConflictedFiles.SelectedItems is not { Count: > 0 })
        {
            e.Cancel = true;
            return;
        }

        string fileName = GetFileName();
        ConflictedFilesContextMenu.IsEnabled = !string.IsNullOrEmpty(fileName);

        if (ConflictedFilesContextMenu.IsEnabled)
        {
            if (HasMultipleRowsSelected())
            {
                SetAvailableCommands(false);
            }
            else
            {
                SetAvailableCommands(true);
                DisableInvalidEntriesInConflictedFilesContextMenu(fileName);
            }
        }
    }

    private void DisableInvalidEntriesInConflictedFilesContextMenu(string fileName)
    {
        ConflictData conflictedFileNames = ThreadHelper.JoinableTaskFactory.Run(() =>
            Module.GetConflictAsync(fileName));
        if (string.IsNullOrEmpty(conflictedFileNames.Local.Filename))
        {
            ContextSaveLocalAs.IsEnabled = false;
            ContextOpenLocalWith.IsEnabled = false;
        }

        if (string.IsNullOrEmpty(conflictedFileNames.Remote.Filename))
        {
            ContextSaveRemoteAs.IsEnabled = false;
            ContextOpenRemoteWith.IsEnabled = false;
        }

        if (string.IsNullOrEmpty(conflictedFileNames.Base.Filename))
        {
            ContextSaveBaseAs.IsEnabled = false;
            ContextOpenBaseWith.IsEnabled = false;
        }
    }

    private void openToolStripMenuItem_Click(object sender, EventArgs e)
    {
        string fileName = GetFileName();
        string? filePath = _fullPathResolver.Resolve(fileName);
        if (filePath is not null)
        {
            OsShellUtil.Open(filePath);
        }
    }

    private void openWithToolStripMenuItem_Click(object sender, EventArgs e)
    {
        string fileName = GetFileName();
        string? filePath = _fullPathResolver.Resolve(fileName);
        if (filePath is not null)
        {
            // Framework constraint: finish closing the popup before opening the modal application chooser.
            ConflictedFilesContextMenu.Close();
            Dispatcher.Post(() => OsShellUtil.OpenAs(filePath));
        }
    }

    private void openFolderToolStripMenuItem_Click(object sender, EventArgs e)
    {
        string fileName = GetFileName();
        string? filePath = _fullPathResolver.Resolve(fileName);
        if (filePath is not null)
        {
            OsShellUtil.SelectPathInFileExplorer(filePath.ToNativePath());
        }
    }

    private void StageFile(string filename)
    {
        GitArgumentBuilder args = new("add")
        {
            "--",
            filename.QuoteNE()
        };
        string output = Module.GitExecutable.GetOutput(args);

        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        string text = string.Format(_stageFilename.Text, filename);
        FormStatus.ShowErrorDialog(this, UICommands, text, text, output);
    }

    private void merge_Click(object sender, EventArgs e)
    {
        OpenMergeTool();
    }

    private void ConflictedFiles_KeyDown(object? sender, KeyEventArgs e)
    {
        if (KeysMapper.ToKeys(e) == WinFormsShims.Keys.Enter)
        {
            OpenMergeTool();
            e.Handled = true;
        }
    }

    private void fileHistoryToolStripMenuItem_Click(object sender, EventArgs e)
    {
        UICommands.StartFileHistoryDialog(this, GetFileName());
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // The WinForms context menu ShortcutKeys work while the menu is closed.
        WinFormsShims.Keys keyData = KeysMapper.ToKeys(e);
        if (keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.D1))
        {
            ContextChooseLocal_Click(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.D2))
        {
            ContextChooseRemote_Click(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (keyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.D3))
        {
            ContextChooseBase_Click(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    #region Hotkey commands

    public static readonly string HotkeySettingsName = "FormMergeConflicts";

    internal enum Commands
    {
        Merge = 0,
        Rescan = 1,
        ChooseRemote = 2,
        ChooseLocal = 3,
        ChooseBase = 4
    }

    protected override bool ExecuteCommand(int cmd)
    {
        Commands selectedCommand = (Commands)cmd;

        switch (selectedCommand)
        {
            case Commands.Merge: OpenMergetool_Click(this, EventArgs.Empty); break;
            case Commands.Rescan: Rescan_Click(this, EventArgs.Empty); break;
            case Commands.ChooseBase: ContextChooseBase_Click(this, EventArgs.Empty); break;
            case Commands.ChooseLocal: ContextChooseLocal_Click(this, EventArgs.Empty); break;
            case Commands.ChooseRemote: ContextChooseRemote_Click(this, EventArgs.Empty); break;
            default: return base.ExecuteCommand(cmd);
        }

        return true;
    }

    #endregion

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(FormResolveConflicts form)
    {
        /// <summary>
        ///  Called with each "Solve merge conflict" dialog page before it is shown.
        /// </summary>
        public Action<TaskDialogPage>? SolveMergeConflictDialogPageCreated
        {
            get => form._solveMergeConflictDialogPageCreatedForTests;
            set => form._solveMergeConflictDialogPageCreatedForTests = value;
        }

        public bool CheckForLocalRevision(ConflictData item) => form.CheckForLocalRevision(item);

        public bool CheckForRemoteRevision(ConflictData item) => form.CheckForRemoteRevision(item);
    }
}
