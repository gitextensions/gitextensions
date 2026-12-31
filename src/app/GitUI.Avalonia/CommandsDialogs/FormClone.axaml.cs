using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Host;
using GitExtensions.Platform.Ssh;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.Infrastructure;
using Microsoft;
using ResourceManager;
using FlowLayoutPanel = GitUI.Compat.WinFormsControls.FlowLayoutPanel;
using GroupBox = GitUI.Compat.WinFormsControls.GroupBox;
using TableLayoutPanel = GitUI.Compat.WinFormsControls.TableLayoutPanel;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// Remote-branch discovery uses the Windows PuTTY prompts for Plink and reports OpenSSH errors directly.
// The history combos store repository path strings.
public sealed partial class FormClone : GitExtensionsDialog
{
    private readonly TranslationString _infoNewRepositoryLocation = new("The repository will be cloned to a new directory located here:" + Environment.NewLine + "{0}");
    private readonly TranslationString _infoDirectoryExists = new("(Directory already exists)");
    private readonly TranslationString _infoDirectoryNew = new("(New directory)");
    private readonly TranslationString _questionOpenRepo = new("The repository has been cloned successfully." + Environment.NewLine + "Do you want to open the new repository \"{0}\" now?");
    private readonly TranslationString _questionOpenRepoCaption = new("Open");
    private readonly TranslationString _branchDefaultRemoteHead = new("(default: remote HEAD)" /* Has a colon, so won't alias with any valid branch name */);
    private readonly TranslationString _branchNone = new("(none: don't checkout after clone)" /* Has a colon, so won't alias with any valid branch name */);
    private readonly TranslationString _errorDestinationNotSupplied = new("You need to specify destination folder.");
    private readonly TranslationString _errorDestinationNotRooted = new("Destination folder must be an absolute path.");
    private readonly TranslationString _errorCloneFailed = new("Clone Failed");
    private readonly TranslationString _partialCloneFilterNone = new("None (download all objects)");
    private readonly TranslationString _partialCloneFilterBlobless = new("Blobless (--filter=blob:none)");
    private readonly TranslationString _partialCloneFilterTreeless = new("Treeless (--filter=tree:0)");
    private readonly TranslationString _partialCloneFilterToolTip = new("Create a partial clone by omitting objects until needed." + Environment.NewLine + "Blobless (--filter=blob:none): downloads commits and trees; fetches file contents on demand." + Environment.NewLine + "Treeless (--filter=tree:0): downloads commits only; fetches trees and blobs on demand.");
    private readonly TranslationString _alsoFilterSubmodulesToolTip = new("Apply the selected partial clone filter to initialized submodules (--also-filter-submodules).");

    private readonly bool _openedFromProtocolHandler;
    private readonly string? _url;
    private readonly CancellationTokenSequence _branchLoaderSequence = new();
    private readonly EventHandler<GitModuleEventArgs>? _gitModuleChanged;
    private readonly IReadOnlyList<string> _defaultBranchItems;
    private string? _puttySshKey;

    public FormClone()
    {
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "clone-repository";
        ManualSectionSubfolder = "getting_started";
        WireControls();
        InitializeComplete();
        _defaultBranchItems = [];
    }

    public FormClone(IGitUICommands commands, string? url, bool openedFromProtocolHandler, EventHandler<GitModuleEventArgs>? gitModuleChanged)
        : base(commands, enablePositionRestore: false)
    {
        _gitModuleChanged = gitModuleChanged;

        // WinForms takes this open-form snapshot in its dialog base.
        ShowInTaskbar = WindowsCloseRequests.GetOpenForms().Count == 0;
        InitializeComponent();
        HelpButton = true;
        ManualSectionAnchorName = "clone-repository";
        ManualSectionSubfolder = "getting_started";
        WireControls();
        AcceptButton = Ok;

        InitializeComplete();
        _openedFromProtocolHandler = openedFromProtocolHandler;
        _url = url;
        _defaultBranchItems = new[] { _branchDefaultRemoteHead.Text, _branchNone.Text };
        _NO_TRANSLATE_Branches.SetDataSource(_defaultBranchItems);
        _NO_TRANSLATE_cbxPartialCloneFilter.SetDataSource(new[]
        {
            new PartialCloneFilterItem(PartialCloneFilter.None, _partialCloneFilterNone.Text),
            new PartialCloneFilterItem(PartialCloneFilter.Blobless, _partialCloneFilterBlobless.Text),
            new PartialCloneFilterItem(PartialCloneFilter.Treeless, _partialCloneFilterTreeless.Text),
        });
        ToolTip.SetTip(_NO_TRANSLATE_cbxPartialCloneFilter, _partialCloneFilterToolTip.Text);
        ToolTip.SetTip(chkAlsoFilterSubmodules, _alsoFilterSubmodulesToolTip.Text);
        cbIntializeAllSubmodules.IsChecked = AppSettings.CloneInitializeAllSubmodules;
        UpdateSubmoduleFilterState();
    }

    private PartialCloneFilter SelectedPartialCloneFilter
        => _NO_TRANSLATE_cbxPartialCloneFilter.SelectedItem is PartialCloneFilterItem item
            ? item.Filter
            : PartialCloneFilter.None;

    private bool AlsoFilterSubmodules => chkAlsoFilterSubmodules.IsEnabled && chkAlsoFilterSubmodules.IsChecked == true;

    private void WireControls()
    {
        Ok.Click += OkClick;
        LoadSSHKey.Click += LoadSshKeyClick;
        FromBrowse.Click += FromBrowseClick;
        ToBrowse.Click += ToBrowseClick;
        _NO_TRANSLATE_From.SelectionChanged += FromSelectedIndexChanged;
        _NO_TRANSLATE_From.PropertyChanged += FromTextUpdate;
        _NO_TRANSLATE_To.SelectionChanged += ToSelectedIndexChanged;
        _NO_TRANSLATE_To.PropertyChanged += ToTextUpdate;
        _NO_TRANSLATE_NewDirectory.TextChanged += NewDirectoryTextChanged;
        _NO_TRANSLATE_Branches.DropDownOpened += Branches_DropDown;
        cbIntializeAllSubmodules.CheckedChanged += UpdateSubmoduleFilterState;
        _NO_TRANSLATE_cbxPartialCloneFilter.SelectedIndexChanged += UpdateSubmoduleFilterState;

        EventHandler? focusInitialControl = null;
        focusInitialControl = (_, _) =>
        {
            Activated -= focusInitialControl;
            Ok.Focus();
        };
        Activated += focusInitialControl;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        base.OnRuntimeLoad(e);

        // The banner always renders two lines of text. Its designer height fits two lines of the
        // default font only - the Windows "Text size" accessibility setting enlarges the font
        // without raising the DPI, so the designer values are never scaled and the second line is
        // cut off. Take the height from the font that is actually in use.
        double fontHeight = WinFormsTextMeasurer.MeasureSize(Info.FontFamily, Info.FontStyle, Info.FontWeight,
            Info.FontSize, " ", singleLine: true, useTextRendererPadding: false).Height;
        Info.Height = Math.Ceiling((fontHeight * 2) + 12);

        // The dialog is resizable in width only; its height is the height the content needs.
        // Both constraints have to be derived from the laid out content rather than from the
        // designer values, which assume the default font size.
        double preferredHeight = PreferredMinimumHeight;
        MinWidth = Width;
        MinHeight = preferredHeight;
        MaxHeight = preferredHeight;

        IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync);
        _NO_TRANSLATE_From.SetDataSource(repositoryHistory.Select(repository => repository.Path).ToArray());

        IList<Repository> localsHistory = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Locals.LoadRecentHistoryAsync);

        // Parent directories that differ only by case are distinct on Unix.
        string[] historicPaths = [.. localsHistory.Select(x => x.GetParentPath())
                                              .Where(x => !string.IsNullOrEmpty(x))
                                              .Distinct(LocalRepositoryHistory.PathComparer)];
        _NO_TRANSLATE_To.ItemsSource = historicPaths;
        _NO_TRANSLATE_To.Text = AppSettings.DefaultCloneDestinationPath;

        if (PathUtil.CanBeGitURL(_url))
        {
            _NO_TRANSLATE_From.Text = _url;
        }
        else
        {
            if (!string.IsNullOrEmpty(_url) && Directory.Exists(_url))
            {
                _NO_TRANSLATE_To.Text = _url;
            }

            // Try to be more helpful to the user.
            // Use the clipboard text as a potential source URL.
            try
            {
                if (WinFormsShims.Clipboard.ContainsText())
                {
                    string text = WinFormsShims.Clipboard.GetText() ?? string.Empty;

                    // See if it's a valid URL.
                    if (TryExtractUrl(text, out string possibleURL))
                    {
                        _NO_TRANSLATE_From.Text = possibleURL;
                    }
                }
            }
            catch
            {
                // We tried.
            }

            // if the From field is empty, then fill it with the current repository remote URL in hope
            // that the cloned repository is hosted on the same server
            if (string.IsNullOrWhiteSpace(_NO_TRANSLATE_From.Text) && Module.IsValidGitWorkingDir())
            {
                string? currentBranchRemote = Module.GetSetting(string.Format(SettingKeyString.BranchRemote, Module.GetSelectedBranch()));
                if (string.IsNullOrEmpty(currentBranchRemote))
                {
                    IReadOnlyList<string> remotes = Module.GetRemoteNames();

                    // Git uses the configured remote name exactly when reading its URL.
                    currentBranchRemote = remotes.FirstOrDefault(name => name == "origin")
                        ?? remotes.FirstOrDefault(name => name.Equals("origin", StringComparison.OrdinalIgnoreCase))
                        ?? (remotes.Count > 0 ? remotes[0] : null);
                }

                string pushUrl = Module.GetSetting(string.Format(SettingKeyString.RemotePushUrl, currentBranchRemote));
                if (string.IsNullOrEmpty(pushUrl))
                {
                    pushUrl = Module.GetSetting(string.Format(SettingKeyString.RemoteUrl, currentBranchRemote));
                }

                _NO_TRANSLATE_From.Text = pushUrl;

                try
                {
                    // If the from directory is filled with the pushUrl from current working directory, set the destination directory to the parent
                    if (!string.IsNullOrWhiteSpace(pushUrl) && string.IsNullOrWhiteSpace(_NO_TRANSLATE_To.Text) && !string.IsNullOrWhiteSpace(Module.WorkingDir))
                    {
                        _NO_TRANSLATE_To.Text = Path.GetDirectoryName(Module.WorkingDir.TrimEnd(Path.DirectorySeparatorChar));
                    }
                }
                catch
                {
                    // Exceptions on setting the destination directory can be ignored
                }
            }
        }

        // if there is no destination directory, then use the parent of the current working directory
        // this would clone the new repo at the same level as the current one by default
        if (string.IsNullOrWhiteSpace(_NO_TRANSLATE_To.Text) && !string.IsNullOrWhiteSpace(Module.WorkingDir))
        {
            if (Module.IsValidGitWorkingDir())
            {
                if (Path.GetPathRoot(Module.WorkingDir) != Module.WorkingDir)
                {
                    _NO_TRANSLATE_To.Text = Path.GetDirectoryName(Module.WorkingDir.TrimEnd(Path.DirectorySeparatorChar));
                }
            }
            else
            {
                _NO_TRANSLATE_To.Text = Module.WorkingDir;
            }
        }

        FromTextUpdate(this, EventArgs.Empty);
        FormCloneLoad(this, e);
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        Cursor = null;
        _branchLoaderSequence.Dispose();
        base.OnClosed(e);
    }

    private string GetFromText() => _NO_TRANSLATE_From.SelectedItem as string ?? _NO_TRANSLATE_From.Text ?? string.Empty;

    private string GetToText() => _NO_TRANSLATE_To.SelectedItem as string ?? _NO_TRANSLATE_To.Text ?? string.Empty;

    private string GetBranchText() => _NO_TRANSLATE_Branches.SelectedItem as string ?? _NO_TRANSLATE_Branches.Text ?? string.Empty;

    private void OkClick(object sender, EventArgs e)
    {
        try
        {
            Cursor = null;
            _branchLoaderSequence.CancelCurrent();

            // validate if destination path is supplied
            string destination = GetToText();
            if (string.IsNullOrWhiteSpace(destination))
            {
                MessageBoxes.Show(this, _errorDestinationNotSupplied.Text, _errorCloneFailed.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                _NO_TRANSLATE_To.Focus();
                return;
            }

            // Windows can report a drive- or root-relative path as rooted.
            if (!Path.IsPathFullyQualified(destination))
            {
                MessageBoxes.Show(this, _errorDestinationNotRooted.Text, _errorCloneFailed.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                _NO_TRANSLATE_To.Focus();
                return;
            }

            string dirTo = Path.Combine(destination, _NO_TRANSLATE_NewDirectory.Text ?? string.Empty);

            // A trailing separator protects literal spaces from the shared URI and clone argument normalization.
            bool needsTrailingSeparator = FileSystemPath.HasSignificantTrailingWhitespace(dirTo);

            // this will fail if the path is anyhow invalid
            string repositoryPath = needsTrailingSeparator
                ? PathUtil.Resolve(dirTo.EnsureTrailingPathSeparator()).EnsureTrailingPathSeparator()
                : PathUtil.Resolve(dirTo);
            dirTo = needsTrailingSeparator ? Path.TrimEndingDirectorySeparator(repositoryPath) : repositoryPath;

            if (!Directory.Exists(dirTo))
            {
                Directory.CreateDirectory(dirTo);
            }

            // Shallow clone params
            int? depth = null;
            bool? isSingleBranch = null;
            if (cbDownloadFullHistory.IsChecked != true)
            {
                depth = 1;

                // Single branch considerations:
                // If neither depth nor single-branch family params are specified, then it's like no-single-branch by default.
                // If depth is specified, then single-branch is assumed.
                // But with single-branch it's really nontrivial to switch to another branch in the GUI, and it's very hard in cmdline (obvious choices to fetch another branch lead to local repo corruption).
                // So let's reset it to no-single-branch to (a) have the same branches behavior as with full clone, and (b) make it easier for users when switching branches.
                isSingleBranch = false;
            }

            // Branch name param
            string? branch = GetBranchText();
            if (branch == _branchDefaultRemoteHead.Text)
            {
                branch = "";
            }
            else if (branch == _branchNone.Text)
            {
                branch = null;
            }

            string from = GetFromText();

            // A separator preserves literal Unix source whitespace through the shared clone argument trim.
            bool preserveSourceWhitespace = Path.IsPathFullyQualified(from) && FileSystemPath.HasSignificantTrailingWhitespace(from);
            bool literalSourceFile = preserveSourceWhitespace && File.Exists(from);
            string sourcePath = preserveSourceWhitespace && (literalSourceFile || Directory.Exists(from))
                ? from.EnsureTrailingPathSeparator()
                : from;

            // Use a commands instance rooted at the destination so that path conversion and
            // git-executable selection (Windows vs WSL) match the destination directory, not the
            // currently open module which may live on a different subsystem.
            IGitUICommands destUICommands = UICommands.WithWorkingDirectory(repositoryPath);

            Func<string?, string?> getPathForGitExecution = destUICommands.Module.GetPathForGitExecution;
            if (literalSourceFile)
            {
                // Git needs the exact file path after the builder trims the operands.
                getPathForGitExecution = path => destUICommands.Module.GetPathForGitExecution(
                    string.Equals(path, sourcePath, StringComparison.Ordinal) ? from : path);
            }

            AppSettings.CloneInitializeAllSubmodules.Value = cbIntializeAllSubmodules.IsChecked == true;

            ArgumentString cloneCmd = Commands.Clone(
                sourcePath,
                repositoryPath,
                getPathForGitExecution,
                CentralRepository.IsChecked == true,
                cbIntializeAllSubmodules.IsChecked == true,
                branch,
                depth,
                isSingleBranch,
                SelectedPartialCloneFilter,
                AlsoFilterSubmodules);

            using FormRemoteProcess fromProcess = new(destUICommands, cloneCmd);
            string sourceRepo = PathUtil.IsLocalFile(from)
                ? destUICommands.Module.GetPathForGitExecution(from)
                : from;
            fromProcess.SetUrlTryingToConnect(sourceRepo);
            fromProcess.ShowDialog(this);
            bool success = !fromProcess.ErrorOccurred();

            // The destination clone completes independently of mail patches in the original repository.
            if (!success)
            {
                return;
            }

            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await RepositoryHistoryManager.Remotes.AddAsMostRecentAsync(from);
                await LocalRepositoryHistory.Manager.AddAsMostRecentAsync(dirTo);
            });

            if (!string.IsNullOrEmpty(_puttySshKey))
            {
                GitModule clonedGitModule = new(UICommands.GetRequiredService<IGitExecutorProvider>(), repositoryPath);
                clonedGitModule.SetSetting(string.Format(SettingKeyString.RemotePuttySshKey, "origin"), _puttySshKey);
            }

            if (_openedFromProtocolHandler && AskIfNewRepositoryShouldBeOpened(dirTo))
            {
                Hide();
                IGitUICommands uiCommands = UICommands.WithWorkingDirectory(repositoryPath);
                uiCommands.StartBrowseDialog(owner: null);
            }
            else if (!ShowInTaskbar && _gitModuleChanged is not null &&
                AskIfNewRepositoryShouldBeOpened(dirTo))
            {
                _gitModuleChanged(this, new GitModuleEventArgs(new GitModule(UICommands.GetRequiredService<IGitExecutorProvider>(), repositoryPath)));
            }

            Close();
        }
        catch (Exception ex)
        {
            MessageBoxes.Show(this, "Exception: " + ex.Message, _errorCloneFailed.Text, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        }
    }

    private bool AskIfNewRepositoryShouldBeOpened(string dirTo)
    {
        return MessageBoxes.Show(this, string.Format(_questionOpenRepo.Text, dirTo), _questionOpenRepoCaption.Text,
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) == WinFormsShims.DialogResult.Yes;
    }

    private void UpdateSubmoduleFilterState(object? sender = null, EventArgs? e = null)
    {
        chkAlsoFilterSubmodules.IsEnabled = cbIntializeAllSubmodules.IsChecked == true && SelectedPartialCloneFilter != PartialCloneFilter.None;
    }

    private void FromBrowseClick(object sender, EventArgs e)
    {
        string? userSelectedPath = OsShellUtil.PickFolder(this, GetFromText());

        if (userSelectedPath is not null)
        {
            _NO_TRANSLATE_From.Text = userSelectedPath;
        }

        FromTextUpdate(sender, e);
    }

    private void ToBrowseClick(object sender, EventArgs e)
    {
        string? userSelectedPath = OsShellUtil.PickFolder(this, GetToText());

        if (userSelectedPath is not null)
        {
            _NO_TRANSLATE_To.Text = userSelectedPath;
        }

        ToTextUpdate(sender, e);
    }

    private void LoadSshKeyClick(object sender, EventArgs e)
    {
        this.InvokeAndForget(() =>
        {
            if (!IsVisible || !LoadSSHKey.IsVisible || !PuttyTools.IsPlink)
            {
                return;
            }

            string? sshKeyFile = BrowseForPrivateKey.Browse(this);
            if (!PuttyTools.IsPlink)
            {
                return;
            }

            _puttySshKey = !string.IsNullOrEmpty(sshKeyFile) && PuttyHelpers.StartPageantIfConfigured(() => sshKeyFile)
                ? sshKeyFile
                : null;
        });
    }

    private void FormCloneLoad(object sender, EventArgs e)
    {
        LoadSSHKey.IsVisible = PuttyTools.IsPlink;
    }

    private void FromSelectedIndexChanged(object sender, EventArgs e)
    {
        FromTextUpdate(sender, e);
    }

    private void FromTextUpdate(object sender, EventArgs e)
    {
        if (e is Avalonia.AvaloniaPropertyChangedEventArgs args && args.Property != ComboBox.TextProperty)
        {
            return;
        }

        string path = PathUtil.GetRepositoryName(GetFromText());

        if (path != "")
        {
            _NO_TRANSLATE_NewDirectory.Text = path;
        }

        _NO_TRANSLATE_Branches.SetDataSource(_defaultBranchItems);
        TextBox? branchEditor = _NO_TRANSLATE_Branches.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(editor => editor.Name == "PART_EditableTextBox");
        if (branchEditor is not null)
        {
            branchEditor.SelectionStart = 0;   // Kill full selection on the default branch text
            branchEditor.SelectionEnd = 0;
        }

        ToTextUpdate(sender, e);
    }

    private void ToTextUpdate(object sender, EventArgs e)
    {
        if (e is Avalonia.AvaloniaPropertyChangedEventArgs args && args.Property != ComboBox.TextProperty)
        {
            return;
        }

        string toText = GetToText();
        string newDirectoryText = _NO_TRANSLATE_NewDirectory.Text ?? string.Empty;
        bool destinationUnfilled = string.IsNullOrEmpty(toText) || toText.IndexOfAny(Delimiters.InvalidPathCharsSearchValues) >= 0;
        bool subDirectoryUnfilled = string.IsNullOrEmpty(newDirectoryText) || newDirectoryText.IndexOfAny(Delimiters.InvalidPathCharsSearchValues) >= 0;

        string destinationDirectory = destinationUnfilled ? $@"[{AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(destinationLabel.Content as string ?? "")}]" : toText;
        string destinationSubDirectory = subDirectoryUnfilled ? $@"[{AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(subdirectoryLabel.Content as string ?? "")}]" : newDirectoryText;

        string destinationPath = Path.Combine(destinationDirectory, destinationSubDirectory);

        string newRepositoryLocationInfo = string.Format(_infoNewRepositoryLocation.Text, destinationPath);

        if (destinationUnfilled || subDirectoryUnfilled)
        {
            Info.Text = newRepositoryLocationInfo;
            Info[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsInfoErrorForegroundBrush");
            return;
        }

        if (Directory.Exists(destinationPath) && Directory.EnumerateFileSystemEntries(destinationPath).Any())
        {
            Info.Text = $@"{newRepositoryLocationInfo} {_infoDirectoryExists.Text}";
            Info[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsInfoErrorForegroundBrush");
            return;
        }

        Info.Text = $@"{newRepositoryLocationInfo} {_infoDirectoryNew.Text}";
        Info[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsKnownColorControlTextBrush");
    }

    private void NewDirectoryTextChanged(object sender, EventArgs e)
    {
        ToTextUpdate(sender, e);
    }

    private void ToSelectedIndexChanged(object sender, EventArgs e)
    {
        ToTextUpdate(sender, e);
    }

    private void UpdateBranches(RemoteActionResult<IReadOnlyList<IGitRef>> branchList)
    {
        Cursor = null;

        if (branchList.HostKeyFail)
        {
            string remoteUrl = GetFromText();

            if (FormRemoteProcess.AskForCacheHostkey(this, remoteUrl))
            {
                LoadBranches();
            }
        }
        else if (branchList.AuthenticationFail)
        {
            if (FormPuttyError.AskForKey(this, out _))
            {
                LoadBranches();
            }
        }
        else
        {
            Validates.NotNull(branchList.Result);
            string text = GetBranchText();
            List<string> names = [.. _defaultBranchItems, .. branchList.Result.Select(branch => branch.LocalName)];
            _NO_TRANSLATE_Branches.SetDataSource(names);
            if (names.Any(a => a == text))
            {
                // Avalonia matches edited text without case. Preserve the exact listed Git ref.
                _NO_TRANSLATE_Branches.SelectedItem = text;
            }
        }
    }

    private void LoadBranches()
    {
        string from = GetFromText();
        Cursor = new Cursor(StandardCursorType.Wait);

        CancellationToken cancellationToken = _branchLoaderSequence.Next();
        ThreadHelper.FileAndForget(async () =>
        {
            IReadOnlyList<IGitRef> refs = [];
            string? errorOutput;
            try
            {
                refs = Module.GetRemoteServerRefs(from, false, true, out errorOutput, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                errorOutput = ex.Message;
            }

            await this.SwitchToMainThreadAsync();
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            // The completion returns to the Avalonia dispatcher and any host-key prompt must still refer to its source.
            if (!string.Equals(from, GetFromText(), StringComparison.Ordinal))
            {
                Cursor = null;
                return;
            }

            // The portable dialog uses PuTTY recovery only for the configured Windows Plink client.
            bool plink = PuttyTools.IsPlink;
            RemoteActionResult<IReadOnlyList<IGitRef>> branchList;
            if (string.IsNullOrWhiteSpace(errorOutput))
            {
                branchList = new(result: refs, authenticationFail: false, hostKeyFail: false);
            }
            else if (plink && errorOutput.Contains("FATAL ERROR") && errorOutput.Contains("authentication"))
            {
                // If the authentication failed because of a missing key, ask the user to supply one.
                branchList = new(result: null, authenticationFail: true, hostKeyFail: false);
            }
            else if (plink && errorOutput.Contains("the server's host key is not cached in the registry", StringComparison.InvariantCultureIgnoreCase))
            {
                branchList = new(result: null, authenticationFail: false, hostKeyFail: true);
            }
            else
            {
                Cursor = null;
                MessageBoxes.ShowError(this, errorOutput);
                return;
            }

            UpdateBranches(branchList);
        });
    }

    private void Branches_DropDown(object sender, EventArgs e)
    {
        LoadBranches();
    }

    /// <summary>
    /// Check whether the given string contains one or more valid git URLs and extracts
    /// the first URL that exists, if any.
    /// </summary>
    /// <remarks>
    /// PathUtil.CanBeGitURL is used as a standard way to detect a git URL.
    /// The first URL extracted from <paramref name="contents"/> is assigned to
    /// <paramref name="url"/>. If <paramref name="contents"/> contains more than one URL,
    /// subsequent URLs are not extracted.
    /// </remarks>
    /// <param name="contents">A string to attempt to extract URLs from.</param>
    /// <param name="url">A <see cref="string"/> that contains the URL, if any, extracted from <paramref name="contents"/>.</param>
    /// <returns><see langword="true"/> if a URL was extracted; otherwise <see langword="false"/>.</returns>
    private static bool TryExtractUrl(string contents, out string url)
    {
        url = "";

        if (string.IsNullOrEmpty(contents))
        {
            return false;
        }

        string[] parts = contents.Split(' ');
        foreach (string s in parts)
        {
            if (PathUtil.CanBeGitURL(s))
            {
                url = s;
                break;
            }
        }

        return !string.IsNullOrEmpty(url);
    }

    private readonly record struct PartialCloneFilterItem(PartialCloneFilter Filter, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormClone _form;

        public TestAccessor(FormClone form)
        {
            _form = form;
        }

        public bool TryExtractUrl(string text, out string url) => FormClone.TryExtractUrl(text, out url);

        public CheckBox AlsoFilterSubmodules => _form.chkAlsoFilterSubmodules;

        public GroupBox CloneOptions => _form.gbxCloneOptions;

        public TableLayoutPanel CloneOptionsTable => _form.tlpnlCloneOptions;

        public Button FromBrowse => _form.FromBrowse;

        public TextBlock Info => _form.Info;

        public CheckBox InitializeAllSubmodules => _form.cbIntializeAllSubmodules;

        public FlowLayoutPanel OptionsPanel => _form.optionsPanel;

        public ComboBox PartialCloneFilterComboBox => _form._NO_TRANSLATE_cbxPartialCloneFilter;

        public TableLayoutPanel RepositoryFields => _form.tableLayoutPanel1;

        public GroupBox RepositoryType => _form.groupBox1;

        public StackPanel RepositoryTypeOptions => _form.flpnlRepositoryType;

        public PartialCloneFilter SelectedPartialCloneFilter => _form.SelectedPartialCloneFilter;

        public Button ToBrowse => _form.ToBrowse;
    }
}
