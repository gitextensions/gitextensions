using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GitCommands;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using MessageBoxes = GitUI.MessageBoxes;
using TextBox = Avalonia.Controls.TextBox;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensions.Plugins.DeleteUnusedBranches;

public sealed partial class DeleteUnusedBranchesForm : GitExtensionsFormBase
{
    private readonly TranslationString _deleteCaption = new("Delete");
    private readonly TranslationString _selectBranchesToDelete = new("Select branches to delete using checkboxes in '{0}' column.");
    private readonly TranslationString _areYouSureToDelete = new("Are you sure to delete {0} selected branches?");
    private readonly TranslationString _sessionRefsMayBeInUse = new("{0} of them are agentic session refs.\nAI agents may still need these refs, e.g. for the checkpoints of an active session.\nDo not delete them while an agentic session is in progress.");
    private readonly TranslationString _dangerousAction = new("DANGEROUS ACTION!\nBranches will be deleted on the remote '{0}'. This can not be undone.\nAre you sure you want to continue?");
    private readonly TranslationString _deletingBranches = new("Deleting branches...");
    private readonly TranslationString _deletingUnmergedBranches = new("Deleting unmerged branches will result in dangling commits. Use with caution!");
    private readonly TranslationString _chooseBranchesToDelete = new("Choose branches to delete. Only branches that are fully merged in '{0}' will be deleted.");
    private readonly TranslationString _pressToSearch = new("Press '{0}' to search for branches to delete.");
    private readonly TranslationString _cancel = new("Cancel");
    private readonly TranslationString _searchBranches = new("Search branches");
    private readonly TranslationString _loading = new("Loading...");
    private readonly TranslationString _branchesSelected = new("{0}/{1} branches selected.");
    private readonly DeleteUnusedBranchesFormSettings _settings;

    private readonly SortableBranchesList _branches = [];
    private Dictionary<string, string> _branchTips = [];
    private readonly IGitModule? _gitCommands;
    private readonly IGitUICommands? _gitUiCommands;
    private readonly IGitPlugin? _gitPlugin;
    private readonly GitBranchOutputCommandParser _commandOutputParser;

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _operations = GitUI.Compat.DesignTimeTaskManager.Create();
    private CancellationTokenSource? _refreshCancellation;
    private string? _sortColumn;
    private bool _sortAscending = true;
    private bool _updatingHeader;
    private bool _isClosed;
    private bool _isDeleting;
    private bool _isConfirmingDeletion;

    public bool HasDeletedBranch { get; internal set; }

    public DeleteUnusedBranchesForm()
    {
        _settings = new DeleteUnusedBranchesFormSettings(
            daysOlderThan: 30,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: false,
            regexFilter: "/(feature|develop)/",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        _commandOutputParser = new GitBranchOutputCommandParser();

        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public DeleteUnusedBranchesForm(DeleteUnusedBranchesFormSettings settings, IGitModule gitCommands, IGitUICommands? gitUiCommands, IGitPlugin gitPlugin)
    {
        _settings = settings;
        _gitCommands = gitCommands;
        _gitUiCommands = gitUiCommands;
        _gitPlugin = gitPlugin;
        _commandOutputParser = new GitBranchOutputCommandParser();

        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        BranchesGrid.ItemTemplate = new FuncDataTemplate<Branch>(CreateBranchRow, supportsRecycling: false);
        checkBoxHeaderCell.IsCheckedChanged += CheckBoxHeader_OnCheckBoxClicked;
        nameDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        dateDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        Author.PointerReleased += Header_PointerReleased;
        Delete.Click += Delete_Click;
        Cancel.Click += Cancel_Click;
        buttonSettings.Click += buttonSettings_Click;
        CancelButton = Cancel;
        RefreshBtn.Click += Refresh_Click;
        IncludeRemoteBranches.IsCheckedChanged += ClearResults;
        _NO_TRANSLATE_Remote.PropertyChanged += ClearResults;
        useRegexFilter.IsCheckedChanged += ClearResults;
        regexFilter.PropertyChanged += ClearResults;
        mergedIntoBranch.PropertyChanged += ClearResults;
        olderThanDays.ValueChanged += ClearResults;
        includeUnmergedBranches.IsCheckedChanged += includeUnmergedBranches_CheckedChanged;
        useRegexCaseInsensitive.IsCheckedChanged += ClearResults;
        regexDoesNotMatch.IsCheckedChanged += ClearResults;
        includeSessionRefs.IsCheckedChanged += ClearResults;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        LoadSettings();
        if (_gitUiCommands is not null)
        {
            _operations.FileAndForget(RefreshObsoleteBranchesAsync);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _refreshCancellation?.Cancel();
        if (!_isConfirmingDeletion)
        {
            _operations.JoinPendingOperations();
        }

        _refreshCancellation?.Dispose();
        _refreshCancellation = null;
        base.OnClosed(e);
    }

    private void LoadSettings()
    {
        mergedIntoBranch.Text = _settings.MergedInBranch;
        olderThanDays.Value = _settings.DaysOlderThan;
        IncludeRemoteBranches.IsChecked = _settings.DeleteRemoteBranchesFromFlag;
        _NO_TRANSLATE_Remote.Text = _settings.RemoteName;
        useRegexFilter.IsChecked = _settings.UseRegexToFilterBranchesFlag;
        regexFilter.Text = _settings.RegexFilter;
        useRegexCaseInsensitive.IsChecked = _settings.RegexCaseInsensitiveFlag;
        regexDoesNotMatch.IsChecked = _settings.RegexInvertedFlag;
        includeUnmergedBranches.IsChecked = _settings.IncludeUnmergedBranchesFlag;
        includeSessionRefs.IsChecked = _settings.IncludeSessionRefsFlag;
        ClearResults(this, EventArgs.Empty);
    }

    private Avalonia.Controls.Control CreateBranchRow(Branch? branch, INameScope? nameScope)
    {
        Grid row = new()
        {
            // Shared auto columns reproduce the source grid's AllCells sizing.
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "BranchCheck" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "BranchName" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "BranchDate" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "BranchAuthor" },
                new ColumnDefinition(GridLength.Star),
            },
        };
        if (branch is null)
        {
            return row;
        }

        Avalonia.Controls.CheckBox delete = new()
        {
            Classes = { "gitextensions-grid-check" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = branch.Delete,
        };

        delete.IsCheckedChanged += BranchesGrid_CellContentClick;
        row.Children.Add(delete);
        row.Children.Add(CreateCell(branch.Name, column: 1));
        row.Children.Add(CreateCell(branch.Date.ToString(), column: 2));
        row.Children.Add(CreateCell(branch.Author, column: 3));
        row.Children.Add(CreateCell(branch.Message, column: 4));
        GitUI.Compat.ListGridLines.AddColumnDividers(row);
        return row;

        static TextBlock CreateCell(string text, int column)
        {
            TextBlock cell = new()
            {
                Text = text,
                Classes = { "gitextensions-data-grid-cell" },
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private IEnumerable<Branch> GetObsoleteBranches(RefreshContext context, string curBranch)
    {
        DateTime oldBranchLimitDate = DateTime.Now - context.ObsolescenceDuration;
        IEnumerable<(string Name, bool IsSessionRef)> candidates = GetObsoleteBranchNames(context, curBranch).Select(name => (name, false));
        if (context.SessionRefsFilters is not null)
        {
            // Session refs are offered independently of the "merged into" and regex filters, which are meant for branches.
            // Like branches, they are preselected for deletion only if their commit is older than the obsolescence duration.
            candidates = candidates.Concat(SessionRefs.GetRefs(context.Commands.GitExecutable, context.SessionRefsFilters).Select(name => (name, true)));
        }

        foreach ((string branchName, bool isSessionRef) in candidates)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            // Read metadata from the same Git object that qualified the branch for deletion.
            GitArgumentBuilder args = new("log")
            {
                "--pretty=\"format:%ci\n%an\n%s\"",
                "--max-count=1",
                isSessionRef ? branchName.Quote() : context.BranchTips[branchName],
                "--",
            };

            // A ref which cannot be resolved, e.g. a dangling session ref, fails "git log" without aborting the whole listing
            ExecutionResult logResult = context.Commands.GitExecutable.Execute(args, throwOnErrorExit: false);
            string[] commitLog = logResult.StandardOutput.Split('\n', StringSplitOptions.TrimEntries);

            DateTime commitDate = DateTime.MinValue;
            if (logResult.ExitedSuccessfully && commitLog.Length > 0 && !DateTime.TryParse(commitLog[0], out commitDate))
            {
                Trace.WriteLine($"Failed to parse commit date from git log output: '{commitLog[0]}' from {commitLog}");
            }

            string authorName = commitLog.Length > 1 ? commitLog[1] : string.Empty;
            string message = commitLog.Length > 2 ? commitLog[2] : string.Empty;

            yield return new Branch(branchName, commitDate, authorName, message, commitDate < oldBranchLimitDate, isSessionRef);
        }
    }

    private IEnumerable<string> GetObsoleteBranchNames(RefreshContext context, string curBranch)
    {
        RegexOptions options = context.RegexIgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
        bool regexMustMatch = !context.RegexDoesNotMatch;

        // A short merge reference can name a branch and a tag.
        string reference = context.ReferenceBranch;
        if (reference.Length > 0 && reference != "HEAD" && !reference.StartsWith("refs/", StringComparison.Ordinal))
        {
            IReadOnlyList<IGitRef> refs = context.Commands.GetRefs(RefsFilter.Heads | RefsFilter.Remotes);
            reference = refs.FirstOrDefault(branch => branch.IsHead && branch.Name == reference)?.CompleteName
                ?? refs.FirstOrDefault(branch => branch.IsRemote && branch.Name == reference)?.CompleteName
                ?? reference;
        }

        string refPrefix = context.RemoteBranches ? GitRefName.RefsRemotesPrefix : GitRefName.RefsHeadsPrefix;
        string referenceName = reference.StartsWith(refPrefix, StringComparison.Ordinal) ? reference[refPrefix.Length..] : reference;
        GitArgumentBuilder args = new("branch")
        {
            "--list",
            "--format=\"  %(refname:strip=2) %(objectname)\"",
            { context.RemoteBranches, "-r" },
            { !context.IncludeUnmerged, reference.Length == 0 ? "--merged" : $"--merged={reference.Quote()}" },
        };

        ExecutionResult result = context.Commands.GitExecutable.Execute(args, throwOnErrorExit: false);
        if (!result.ExitedSuccessfully)
        {
            throw new InvalidOperationException($"git {args}{Environment.NewLine}{result.AllOutput}");
        }

        // Overlapping remote names in existing configuration can share a tracking ref.
        string remotePrefix = context.RemoteRepositoryName + "/";
        string[] otherRemotePrefixes = context.RemoteBranches
            ? [.. context.Commands.GetRemoteNames()
                .Where(remote => remote != context.RemoteRepositoryName)
                .Select(remote => remote + "/")]
            : [];

        bool withoutRegexFilter = string.IsNullOrEmpty(context.RegexFilter);
        foreach (string line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string? branchName = _commandOutputParser.GetBranchNames(line, context.RemoteBranches).FirstOrDefault();
            if (branchName is null || branchName == curBranch || branchName == referenceName
                || (context.RemoteBranches && (!branchName.StartsWith(remotePrefix, StringComparison.Ordinal)
                    || otherRemotePrefixes.Any(prefix => branchName.StartsWith(prefix, StringComparison.Ordinal))))
                || (!withoutRegexFilter && Regex.IsMatch(branchName, context.RegexFilter!, options) != regexMustMatch))
            {
                continue;
            }

            context.BranchTips.Add(branchName, line[(line.LastIndexOf(' ') + 1)..].TrimEnd());
            yield return branchName;
        }
    }

    private void Delete_Click(object? sender, EventArgs e)
    {
        if (!_isClosed && !_isDeleting && !IsRefreshing)
        {
            _operations.FileAndForget(DeleteSelectedBranchesAsync);
        }
    }

    private async Task DeleteSelectedBranchesAsync()
    {
        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (_isClosed || _isDeleting || IsRefreshing)
        {
            return;
        }

        // The asynchronous deletion and refresh can yield to another Delete request.
        _isDeleting = true;
        try
        {
            await DeleteSelectedBranchesCoreAsync();
        }
        finally
        {
            await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
            _isDeleting = false;
        }
    }

    // Retain the reviewed rows and filters while deletion runs off the dispatcher.
    private async Task DeleteSelectedBranchesCoreAsync()
    {
        List<Branch> selectedBranches = [.. _branches.Where(branch => branch.Delete)];
        if (selectedBranches.Count == 0)
        {
            MessageBoxes.Show(
                string.Format(_selectBranchesToDelete.Text, string.Empty),
                _deleteCaption.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error);
            return;
        }

        List<Branch> sessionRefs = [.. selectedBranches.Where(branch => branch.IsSessionRef)];
        string confirmation = string.Format(_areYouSureToDelete.Text, selectedBranches.Count);
        if (sessionRefs.Count > 0)
        {
            confirmation += $"{Environment.NewLine}{Environment.NewLine}{string.Format(_sessionRefsMayBeInUse.Text, sessionRefs.Count)}";
        }

        string remoteName = _NO_TRANSLATE_Remote.Text ?? string.Empty;
        string remoteBranchPrefix = remoteName + "/";
        List<Branch> remoteBranches = IncludeRemoteBranches.IsChecked == true
            ? [.. selectedBranches.Where(branch => !branch.IsSessionRef && branch.Name.StartsWith(remoteBranchPrefix, StringComparison.Ordinal))]
            : [];
        Dictionary<string, string> branchTips = _branchTips;
        bool includeUnmerged = includeUnmergedBranches.IsChecked == true;

        if (!ConfirmDeletion(confirmation)
            || (remoteBranches.Count > 0 && !ConfirmDeletion(string.Format(_dangerousAction.Text, remoteName))))
        {
            return;
        }

        Validates.NotNull(_gitCommands);
        IGitModule gitCommands = _gitCommands;
        bool deleted = false;
        List<Branch> localBranches = [.. selectedBranches.Except(remoteBranches).Except(sessionRefs)];
        SetWorkingState(isWorking: true);
        lblStatus.Text = _deletingBranches.Text;

        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
        List<string> failedSessionRefs = [];

        try
        {
            // Delete branches one by one, because it is possible one fails
            foreach (Branch remoteBranch in remoteBranches)
            {
                // A short deletion refspec can resolve to a tag when the remote branch has disappeared.
                string remoteRef = GitRefName.RefsHeadsPrefix + remoteBranch.Name[remoteBranchPrefix.Length..];
                GitArgumentBuilder args = new("push")
                {
                    $"--force-with-lease={remoteRef}:{branchTips[remoteBranch.Name]}",
                    remoteName,
                    $":{remoteRef}",
                };
                ExecutionResult result = gitCommands.GitExecutable.Execute(args, throwOnErrorExit: false);
                if (!result.ExitedSuccessfully)
                {
                    throw new InvalidOperationException($"git {args}{Environment.NewLine}{result.AllOutput}");
                }

                deleted = true;
            }

            // Delete branches one by one, because it is possible one fails
            foreach (Branch localBranch in localBranches)
            {
                GitArgumentBuilder args = new("branch")
                {
                    includeUnmerged ? "-D" : "-d",
                    localBranch.Name,
                };
                deleted |= gitCommands.GitExecutable.RunCommand(args);
            }

            foreach (Branch sessionRef in sessionRefs)
            {
                // Delete session refs one by one without throwing on a non-zero exit, so a missing or protected ref does not block the remaining ones
                (bool succeeded, string error) = await DeleteSessionRefAsync(gitCommands.GitExecutable, SessionRefs.GetDeleteRefArgs(sessionRef.Name));
                if (!succeeded)
                {
                    failedSessionRefs.Add($"{sessionRef.Name}: {error}");
                }

                deleted |= succeeded;
            }
        }
        catch (Exception ex)
        {
            await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!_isClosed)
            {
                MessageBoxes.ShowError(this, ex.Message);
            }
        }

        if (deleted)
        {
            Validates.NotNull(_gitUiCommands);
            _gitUiCommands.RepoChangedNotifier.Notify();
        }

        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
        HasDeletedBranch |= deleted;
        if (_isClosed)
        {
            return;
        }

        SetWorkingState(isWorking: false);
        await RefreshObsoleteBranchesAsync();

        if (!_isClosed && failedSessionRefs.Count > 0)
        {
            MessageBoxes.ShowError(this, string.Join(Environment.NewLine, failedSessionRefs), _deleteCaption.Text);
        }

        // The portable worker drains stderr before publishing a failed ref. The shared launcher can read it before the copy completes.
        static async Task<(bool Succeeded, string Error)> DeleteSessionRefAsync(IExecutable executable, ArgumentString arguments)
        {
            EnvironmentConfiguration.SetEnvironmentVariables();
            string args = (arguments.Arguments ?? string.Empty).Replace("$QUOTE$", "\\\"");
            using Process process = new()
            {
                StartInfo = new()
                {
                    FileName = executable.Command,
                    Arguments = executable.PrefixArguments + args,
                    WorkingDirectory = executable.WorkingDir,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardErrorEncoding = GitModule.SystemEncoding,
                },
            };
            ProcessOperation log = CommandLog.LogProcessStart(
                $"{process.StartInfo.FileName} {executable.PrefixArguments}".Trim(), args, executable.WorkingDir);
            try
            {
                process.Start();
                log.SetProcessId(process.Id);
                Task output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                Task<string> error = process.StandardError.ReadToEndAsync();
                await Task.WhenAll(process.WaitForExitAsync(), output, error);
                string message = (await error).Trim();
                log.LogProcessEnd(process.ExitCode, message);
                return (process.ExitCode == 0, message);
            }
            catch (Exception ex)
            {
                log.LogProcessEnd(ex);
                throw;
            }
        }
    }

    private bool ConfirmDeletion(string message)
    {
        // Closing can run inside the native modal pump and must release the confirmation before joining it.
        _isConfirmingDeletion = true;
        try
        {
            return MessageBoxes.Show(
                this,
                message,
                _deleteCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Warning) == WinFormsShims.DialogResult.Yes
                && !_isClosed;
        }
        finally
        {
            _isConfirmingDeletion = false;
        }
    }

    private void SetWorkingState(bool isWorking)
    {
        imgLoading.IsVisible = isWorking;
        tableLayoutPanel2.IsEnabled = tableLayoutPanel3.IsEnabled = !isWorking;
    }

    private void buttonSettings_Click(object? sender, EventArgs e)
    {
        Hide();
        Close();
        Validates.NotNull(_gitUiCommands);
        Validates.NotNull(_gitPlugin);
        _gitUiCommands.StartSettingsDialog(_gitPlugin);
    }

    private void Cancel_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
    }

    private void includeUnmergedBranches_CheckedChanged(object? sender, EventArgs e)
    {
        ClearResults(sender, e);

        if (includeUnmergedBranches.IsChecked == true)
        {
            MessageBoxes.Show(
                this,
                _deletingUnmergedBranches.Text,
                _deleteCaption.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Warning);
        }
    }

    private void ClearResults(object? sender, EventArgs e)
    {
        // Avalonia posts TextChanged after assignment, so observe Text before a scan captures it.
        if (e is AvaloniaPropertyChangedEventArgs change && change.Property != TextBox.TextProperty)
        {
            return;
        }

        // An asynchronous scan can still be running with the previous filter settings.
        if (_refreshCancellation is { } cancellation)
        {
            cancellation.Cancel();
            IsRefreshing = false;
        }

        instructionLabel.Text = string.Format(_chooseBranchesToDelete.Text, mergedIntoBranch.Text);
        _branches.Clear();
        _branchTips = [];
        RefreshRows();
        lblStatus.Text = string.Format(_pressToSearch.Text, RefreshBtn.Content);
    }

    private void Refresh_Click(object? sender, EventArgs e)
    {
        _operations.FileAndForget(RefreshObsoleteBranchesAsync);
    }

    private void CheckBoxHeader_OnCheckBoxClicked(object? sender, EventArgs e)
    {
        if (_updatingHeader)
        {
            return;
        }

        bool isChecked = checkBoxHeaderCell.IsChecked == true;
        foreach (Branch branch in _branches)
        {
            branch.Delete = isChecked;
        }

        RefreshRows();
    }

    private void BranchesGrid_CellContentClick(object? sender, RoutedEventArgs e)
    {
        // track only “Deleted” column, ignoring the checkbox header
        if (sender is not Avalonia.Controls.CheckBox { DataContext: Branch branch } delete)
        {
            return;
        }

        branch.Delete = delete.IsChecked == true;
        SetHeaderChecked(_branches.All(item => item.Delete));
        lblStatus.Text = GetDefaultStatusText();
    }

    private void Header_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        string column = ReferenceEquals(sender, nameDataGridViewTextBoxColumn)
            ? nameof(Branch.Name)
            : ReferenceEquals(sender, dateDataGridViewTextBoxColumn)
                ? nameof(Branch.Date)
                : nameof(Branch.Author);
        SortBy(column);
        e.Handled = true;
    }

    private void SortBy(string column)
    {
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;
        RefreshRows();
    }

    private async Task RefreshObsoleteBranchesAsync()
    {
        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (_isClosed)
        {
            return;
        }

        if (_refreshCancellation is { } pending)
        {
            await pending.CancelAsync();
            if (ReferenceEquals(_refreshCancellation, pending))
            {
                IsRefreshing = false;
            }

            return;
        }

        Validates.NotNull(_gitUiCommands);
        Validates.NotNull(_gitCommands);
        IGitModule gitCommands = _gitCommands;
        IGitModule currentBranchModule = _gitUiCommands.Module;

        // IsRefreshing will set _refreshCancellation
        IsRefreshing = true;
        Validates.NotNull(_refreshCancellation);

        RefreshContext context = new(
            gitCommands,
            IncludeRemoteBranches.IsChecked == true,
            includeUnmergedBranches.IsChecked == true,
            mergedIntoBranch.Text ?? string.Empty,
            _NO_TRANSLATE_Remote.Text ?? string.Empty,
            useRegexFilter.IsChecked == true ? regexFilter.Text : null,
            useRegexCaseInsensitive.IsChecked == true,
            regexDoesNotMatch.IsChecked == true,
            TimeSpan.FromDays((int)(olderThanDays.Value ?? 0)),
            includeSessionRefs.IsChecked == true ? AppSettings.SessionRefsFilters.Value : null,
            _refreshCancellation.Token);

        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
        Branch[] branches;
        try
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            string curBranch = currentBranchModule.GetSelectedBranch();
            branches = [.. GetObsoleteBranches(context, curBranch)];
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (context.CancellationToken.IsCancellationRequested)
            {
                return;
            }

            MessageBoxes.ShowError(this, ex.Message);
            branches = [];
        }

        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (context.CancellationToken.IsCancellationRequested)
        {
            return;
        }

        _branches.Clear();
        _branches.AddRange(branches);
        _branchTips = context.BranchTips;
        _sortColumn = null;
        _sortAscending = true;
        SetHeaderChecked(_branches.All(branch => branch.Delete));
        RefreshRows();
        IsRefreshing = false;
    }

    private bool IsRefreshing
    {
        get => _refreshCancellation is not null;
        set
        {
            if (value == IsRefreshing)
            {
                return;
            }

            CancellationTokenSource? previous = _refreshCancellation;
            _refreshCancellation = value ? new CancellationTokenSource() : null;
            previous?.Dispose();
            RefreshBtn.Content = value ? _cancel.Text : _searchBranches.Text;
            imgLoading.IsVisible = value;
            lblStatus.Text = value ? _loading.Text : GetDefaultStatusText();
        }
    }

    private void RefreshRows()
    {
        BranchesGrid.ItemsSource = _branches.GetSorted(_sortColumn, _sortAscending);
        lblStatus.Text = GetDefaultStatusText();
    }

    private void SetHeaderChecked(bool value)
    {
        _updatingHeader = true;
        checkBoxHeaderCell.IsChecked = value;
        _updatingHeader = false;
    }

    private string GetDefaultStatusText()
    {
        return string.Format(_branchesSelected.Text, _branches.Count(branch => branch.Delete), _branches.Count);
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddHeaderTranslationItem(translation, nameof(nameDataGridViewTextBoxColumn), "Name");
        AddHeaderTranslationItem(translation, nameof(dateDataGridViewTextBoxColumn), "Last activity");
        AddHeaderTranslationItem(translation, nameof(Author), "Last author");
        AddHeaderTranslationItem(translation, nameof(Message), "Last message");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, nameDataGridViewTextBoxColumn, nameof(nameDataGridViewTextBoxColumn), "Name");
        TranslateHeader(translation, dateDataGridViewTextBoxColumn, nameof(dateDataGridViewTextBoxColumn), "Last activity");
        TranslateHeader(translation, Author, nameof(Author), "Last author");
        TranslateHeader(translation, Message, nameof(Message), "Last message");
    }

    private static void AddHeaderTranslationItem(ITranslation translation, string fieldName, string text)
        => translation.AddTranslationItem(nameof(DeleteUnusedBranchesForm), fieldName, "HeaderText", text);

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(
            nameof(DeleteUnusedBranchesForm),
            fieldName,
            "HeaderText",
            () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    private readonly struct RefreshContext
    {
        public RefreshContext(
            IGitModule commands,
            bool includeRemotes,
            bool includeUnmerged,
            string referenceBranch,
            string remoteRepositoryName,
            string? regexFilter,
            bool regexIgnoreCase,
            bool regexDoesNotMatch,
            TimeSpan obsolescenceDuration,
            string? sessionRefsFilters,
            CancellationToken cancellationToken)
        {
            SessionRefsFilters = sessionRefsFilters;
            Commands = commands;
            RemoteBranches = includeRemotes;
            IncludeUnmerged = includeUnmerged;
            ReferenceBranch = referenceBranch;
            RemoteRepositoryName = remoteRepositoryName;
            RegexFilter = regexFilter;
            RegexIgnoreCase = regexIgnoreCase;
            RegexDoesNotMatch = regexDoesNotMatch;
            ObsolescenceDuration = obsolescenceDuration;
            CancellationToken = cancellationToken;
        }

        public IGitModule Commands { get; }
        public Dictionary<string, string> BranchTips { get; } = [];
        public bool RemoteBranches { get; }
        public bool IncludeUnmerged { get; }
        public string ReferenceBranch { get; }
        public string RemoteRepositoryName { get; }
        public string? RegexFilter { get; }
        public bool RegexIgnoreCase { get; }
        public bool RegexDoesNotMatch { get; }
        public TimeSpan ObsolescenceDuration { get; }

        /// <summary>
        ///  Gets <see cref="AppSettings.SessionRefsFilters"/> if the agentic session refs shall be listed, otherwise <see langword="null"/>.
        /// </summary>
        public string? SessionRefsFilters { get; }
        public CancellationToken CancellationToken { get; }
    }
}
