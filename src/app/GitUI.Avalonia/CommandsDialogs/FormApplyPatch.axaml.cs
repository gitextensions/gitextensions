using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.HelperDialogs;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public partial class FormApplyPatch : GitModuleForm
{
    // Available: CEGHJLMNPQTUVXYZ
    // A add files
    // B abort
    // D directory
    // F file
    // I ignore whitespace
    // K skip patch
    // O sign-off
    // R Browse file
    // S solve conflicts
    // W Browse dir
    private readonly TranslationString _conflictResolvedText = new("Conflicts resolved");
    private readonly TranslationString _conflictMergetoolText = new("&Solve conflicts");
    private readonly TranslationString _selectPatchFileFilter = new("Patch file (*.Patch)");
    private readonly TranslationString _selectPatchFileCaption = new("Select patch file");
    private readonly TranslationString _noFileSelectedText = new("Please select a patch to apply");
    private readonly TranslationString _applyPatchMsgBox = new("Apply patch");

    private static readonly List<PatchFile> Skipped = [];
    private bool? _usePatchDirectory;
    private long _patchPickerRequestVersion;

    public FormApplyPatch()
    {
        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
    }

    public FormApplyPatch(IGitUICommands commands)
        : base(commands, true)
    {
        InitializeComponent();
        InitializeStaticContent();

        PatchGrid.UICommandsSource = this;
        PatchGrid.IsManagingRebase = false;
        PatchGrid.SetSkipped(Skipped);

        InitializeComplete();
    }

    private void FormApplyPatchLoad(object sender, EventArgs e)
    {
        if (Module.InTheMiddleOfPatch())
        {
            // Preserve the Designer defaults for a new patch while activating the original
            // continuation-state controller when the dialog opens during an existing patch.
            EnableButtons();
        }
    }

    // Avalonia applies named radio groups when the controls attach; clear the peer in both
    // setters so a pre-show selection has the same immediate exclusivity as WinForms.
    public void SetPatchFile(string name)
    {
        _patchPickerRequestVersion++;
        _usePatchDirectory = false;
        PatchDirMode.IsChecked = false;
        PatchFileMode.IsChecked = true;
        PatchFile.Text = name;
    }

    public void SetPatchDir(string name)
    {
        _patchPickerRequestVersion++;
        _usePatchDirectory = true;
        PatchFileMode.IsChecked = false;
        PatchDirMode.IsChecked = true;
        PatchDir.Text = name;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (_usePatchDirectory is bool usePatchDirectory)
        {
            // Named groups are finalized when Avalonia attaches the controls. Reapply an
            // explicit pre-show selection at the lifecycle point where WinForms retains it.
            PatchFileMode.IsChecked = !usePatchDirectory;
            PatchDirMode.IsChecked = usePatchDirectory;
        }

        FormApplyPatchLoad(this, e);
        MergePatch_Load(this, e);
    }

    private void InitializeStaticContent()
    {
        BrowsePatch.Click += BrowsePatch_Click;
        Apply.Click += Apply_Click;
        Mergetool.Click += Mergetool_Click;
        Skip.Click += Skip_Click;
        Abort.Click += Abort_Click;
        Resolved.Click += Resolved_Click;
        AddFiles.Click += AddFiles_Click;
        BrowseDir.Click += BrowseDir_Click;
        PatchFileMode.IsCheckedChanged += PatchFileMode_CheckedChanged;
        PatchDirMode.IsCheckedChanged += PatchFileMode_CheckedChanged;
        SolveMergeConflicts.Click += SolveMergeConflicts_Click;
        IgnoreWhitespace.IsCheckedChanged += IgnoreWhitespace_CheckedChanged;
        SignOff.IsCheckedChanged += SignOff_CheckedChanged;
    }

    private void EnableButtons()
    {
        bool inPatch = Module.InTheMiddleOfPatch();
        bool conflictedMerge = Module.InTheMiddleOfConflictedMerge();

        Apply.IsEnabled = !inPatch;
        IgnoreWhitespace.IsEnabled = !inPatch;
        SignOff.IsEnabled = !inPatch;
        PatchFileMode.IsEnabled = !inPatch;
        PatchDirMode.IsEnabled = !inPatch;
        AddFiles.IsEnabled = inPatch;
        Resolved.IsEnabled = inPatch && !conflictedMerge;
        Mergetool.IsEnabled = inPatch && conflictedMerge;
        Skip.IsEnabled = inPatch;
        Abort.IsEnabled = inPatch;

        PatchFile.IsEnabled = !inPatch && PatchFileMode.IsChecked == true;
        PatchFile.IsReadOnly = PatchFileMode.IsChecked != true;
        BrowsePatch.IsEnabled = !inPatch && PatchFileMode.IsChecked == true;
        PatchDir.IsEnabled = !inPatch && PatchDirMode.IsChecked == true;
        PatchDir.IsReadOnly = PatchDirMode.IsChecked != true;
        BrowseDir.IsEnabled = !inPatch && PatchDirMode.IsChecked == true;

        // Completing or aborting git am clears its patch state, so rebuild the inactive list.
        if (!inPatch || PatchGrid.PatchFiles is null || PatchGrid.PatchFiles.Count == 0)
        {
            PatchGrid.Initialize();
        }
        else
        {
            PatchGrid.RefreshGrid();
        }

        SolveMergeConflicts.IsVisible = conflictedMerge;

        Resolved.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_conflictResolvedText.Text);
        Mergetool.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(_conflictMergetoolText.Text);
        ContinuePanel.Background = null;
        MergeToolPanel.Background = null;

        if (conflictedMerge)
        {
            Mergetool.Content = $">{AvaloniaTranslationUtils.ToAvaloniaMnemonics(_conflictMergetoolText.Text)}<";
            Mergetool.Focus();
            AcceptButton = Mergetool;
            MergeToolPanel.Background = new SolidColorBrush(Colors.Goldenrod);
        }
        else if (inPatch)
        {
            Resolved.Content = $">{_conflictResolvedText.Text}<";
            Resolved.Focus();
            AcceptButton = Resolved;
            ContinuePanel.Background = new SolidColorBrush(Colors.Goldenrod);
        }
        else
        {
            AcceptButton = Apply;
        }
    }

    // The native storage provider returns its picker result asynchronously.
#pragma warning disable VSTHRD200 // Preserve the original picker member name.
    private async Task<string?> SelectPatchFile(string initialDirectory)
#pragma warning restore VSTHRD200
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
            Title = _selectPatchFileCaption.Text,
            FileTypeFilter =
            [
                new FilePickerFileType(_selectPatchFileFilter.Text)
                {
                    Patterns = ["*.patch"],
                },
            ],
        };
        if (!string.IsNullOrEmpty(initialDirectory))
        {
            options.SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(initialDirectory);
        }

        IXdgDesktopPortal portal = UICommands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal))
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(
            topLevel.StorageProvider, options, portal, OperatingSystem.IsLinux);
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void BrowsePatch_Click(object? sender, EventArgs e)
        => this.InvokeAndForget(async () =>
        {
            if (!IsVisible || !BrowsePatch.IsEnabled)
            {
                return;
            }

            // The native chooser can return after the source mode, repository or editable path changes.
            long request = ++_patchPickerRequestVersion;
            IGitUICommands commands = UICommands;
            string? previous = PatchFile.Text;
            string? selected = await SelectPatchFile(Environment.CurrentDirectory);
            if (!string.IsNullOrEmpty(selected) && request == _patchPickerRequestVersion
                && IsVisible && BrowsePatch.IsEnabled && ReferenceEquals(commands, UICommands)
                && PatchFile.Text == previous)
            {
                PatchFile.Text = selected;
            }
        });

    private void Apply_Click(object? sender, EventArgs e)
    {
        string patchFile = PatchFile.Text ?? string.Empty;
        string directory = PatchDir.Text ?? string.Empty;
        bool ignoreWhitespace = IgnoreWhitespace.IsChecked == true;
        bool signOff = SignOff.IsChecked == true;
        bool fileMode = PatchFileMode.IsChecked == true;

        // A retained value in the inactive input cannot supply the selected patch mode.
        if (string.IsNullOrEmpty(fileMode ? patchFile : directory))
        {
            MessageBoxes.Show(
                this,
                _noFileSelectedText.Text,
                TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        _patchPickerRequestVersion++;
        using (WaitCursorScope.Enter())
        {
            Skipped.Clear();
            bool applied = true;

            if (fileMode)
            {
                ArgumentString arguments = IsDiffFile(patchFile)
                    ? Commands.ApplyDiffPatch(ignoreWhitespace, patchFile, Module.GetPathForGitExecution)
                    : Commands.ApplyMailboxPatch(signOff, ignoreWhitespace, patchFile, Module.GetPathForGitExecution);

                applied = FormProcess.ShowDialog(this, UICommands, arguments, Module.WorkingDir, input: null, useDialogSettings: true);
            }
            else
            {
                // No need for PathUtil.GetRepoPath(), file streamed
                ArgumentString arguments = Commands.ApplyMailboxPatch(signOff, ignoreWhitespace);
                try
                {
                    Module.ApplyPatch(directory, arguments);
                }
                catch (ExternalOperationException exception)
                {
                    // A failed mailbox command can leave Git paused with active patch actions.
                    MessageBoxes.ShowError(this, exception.Message);
                    applied = false;
                }
            }

            UICommands.RepoChangedNotifier.Notify();
            EnableButtons();

            // Keep the native patch source available when Git rejects the operation.
            if (applied && !Module.InTheMiddleOfAction() && !Module.InTheMiddleOfPatch())
            {
                Close();
            }
        }
    }

    // look into patch file and try to figure out if it's a raw diff (i.e from git diff -p)
    // only looks at start, as all we want is to tell from automail format
    // returns false on any problem, never throws
    private static bool IsDiffFile(string path)
    {
        try
        {
            using StreamReader reader = new(path);
            string? line = reader.ReadLine();
            return line is not null && (line.StartsWith("diff ", StringComparison.Ordinal) || line.StartsWith("Index: ", StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    private void Mergetool_Click(object? sender, EventArgs e)
    {
        UICommands.StartResolveConflictsDialog(this);
        EnableButtons();
    }

    private void Skip_Click(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            PatchFile? applyingPatch = PatchGrid.PatchFiles?.FirstOrDefault(patch => patch.IsNext);
            if (applyingPatch is not null)
            {
                applyingPatch.IsSkipped = true;
                Skipped.Add(applyingPatch);
            }

            FormProcess.ShowDialog(this, UICommands, arguments: Commands.Skip(), Module.WorkingDir, input: null, useDialogSettings: true);
            EnableButtons();
        }
    }

    private void Resolved_Click(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            FormProcess.ShowDialog(this, UICommands, arguments: Commands.Resolved(), Module.WorkingDir, input: null, useDialogSettings: true);
            EnableButtons();
        }
    }

    private void Abort_Click(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            FormProcess.ShowDialog(this, UICommands, arguments: Commands.Abort(), Module.WorkingDir, input: null, useDialogSettings: true);
            Skipped.Clear();
            EnableButtons();
        }
    }

    private void AddFiles_Click(object? sender, EventArgs e)
        => UICommands.StartAddFilesDialog(this);

    private void MergePatch_Load(object sender, EventArgs e)
    {
        Text = $"{_applyPatchMsgBox.Text} ({Module.WorkingDir})";
        IgnoreWhitespace.IsChecked = AppSettings.ApplyPatchIgnoreWhitespace;
        SignOff.IsChecked = AppSettings.ApplyPatchSignOff;

        // Avalonia applies its initial focus after Loaded; restore the source Load focus here.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                PatchFile.Focus();
                PatchFile.SelectAll();
            },
            Avalonia.Threading.DispatcherPriority.Input);
    }

    private void BrowseDir_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || !BrowseDir.IsEnabled)
        {
            return;
        }

        // The compatibility folder picker pumps the native dispatcher while awaiting a reply.
        long request = ++_patchPickerRequestVersion;
        IGitUICommands commands = UICommands;
        string? previous = PatchDir.Text;
        string? userSelectedPath = OsShellUtil.PickFolder(this);
        if (userSelectedPath is not null && request == _patchPickerRequestVersion
            && IsVisible && BrowseDir.IsEnabled && ReferenceEquals(commands, UICommands)
            && PatchDir.Text == previous)
        {
            PatchDir.Text = userSelectedPath;
        }
    }

    private void PatchFileMode_CheckedChanged(object? sender, EventArgs e)
    {
        _patchPickerRequestVersion++;
        if (TryGetUICommands(out _))
        {
            EnableButtons();
        }
    }

    private void SolveMergeConflicts_Click(object? sender, EventArgs e)
        => Mergetool_Click(sender, e);

    private void IgnoreWhitespace_CheckedChanged(object? sender, EventArgs e)
        => AppSettings.ApplyPatchIgnoreWhitespace = IgnoreWhitespace.IsChecked == true;

    private void SignOff_CheckedChanged(object? sender, EventArgs e)
        => AppSettings.ApplyPatchSignOff = SignOff.IsChecked == true;
}
