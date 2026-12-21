using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Terminal;
using GitExtUtils;
using GitUI;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using AvaloniaCheckBox = Avalonia.Controls.CheckBox;
using MessageBoxes = GitUI.MessageBoxes;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensions.Plugins.FindLargeFiles;

public sealed partial class FindLargeFilesForm : GitExtensionsFormBase
{
    private readonly TranslationString _areYouSureToDelete = new("Are you sure to delete the selected files?");
    private readonly TranslationString _deleteCaption = new("Delete");

    private readonly float _threshold;
    private readonly IGitUICommands? _commands;
    private readonly IGitModule? _gitModule;
    private string[] _revList = [];
    private readonly Dictionary<string, GitObject> _list = [];

    // Avalonia ListBox updates rows through collection notifications.
    private readonly ObservableCollection<GitObject> _gitObjects = [];

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _operations = GitUI.Compat.DesignTimeTaskManager.Create();
    private readonly CancellationTokenSource _scanCancellation = new();
    private string? _sortColumn;
    private bool _sortAscending = true;

    public FindLargeFilesForm()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FindLargeFilesForm(float threshold, IGitUICommands? commands)
    {
        _threshold = threshold;
        _commands = commands;

        // To accommodate the translation app
        _gitModule = commands?.Module;

        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        // WinForms selects a cell rather than the full row in this grid.
        Action<Grid> prepareRow = GitUI.Compat.ListGridLines.TrackCellSelection(BranchesGrid);
        BranchesGrid.ItemTemplate = new FuncDataTemplate<GitObject>(
            (item, scope) =>
            {
                Grid row = CreateGitObjectRow(item, scope);
                prepareRow(row);
                return row;
            },
            supportsRecycling: false);
        sHADataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        pathDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        sizeDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        CompressedSize.PointerReleased += Header_PointerReleased;
        commitCountDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        lastCommitDateDataGridViewTextBoxColumn.PointerReleased += Header_PointerReleased;
        Delete.Click += Delete_Click;
        Cancel.Click += Cancel_Click;
        CancelButton = Cancel;
    }

    protected override void OnClosed(EventArgs e)
    {
        _scanCancellation.Cancel();
        _operations.JoinPendingOperations();
        _scanCancellation.Dispose();
        base.OnClosed(e);
    }

    private Grid CreateGitObjectRow(GitObject? gitObject, INameScope? nameScope)
    {
        // Shared auto columns mirror the WinForms grid's DisplayedCells sizing.
        Grid row = new()
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "LargeFileSha" },
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "LargeFileSize" },
                new ColumnDefinition(new GridLength(100)),
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "LargeFileCommitCount" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "LargeFileLastCommit" },
                new ColumnDefinition(new GridLength(100)),
            },
        };
        if (gitObject is null)
        {
            return row;
        }

        row.Children.Add(CreateCell(gitObject.SHA, column: 0));
        row.Children.Add(CreateCell(gitObject.Path, column: 1));
        row.Children.Add(CreateCell(gitObject.Size, column: 2));
        row.Children.Add(CreateCell(gitObject.CompressedSize, column: 3));
        row.Children.Add(CreateCell(gitObject.CommitCount.ToString(), column: 4));
        row.Children.Add(CreateCell(gitObject.LastCommitDate.ToString("g"), column: 5));

        AvaloniaCheckBox delete = new()
        {
            Classes = { "gitextensions-grid-check" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = gitObject.Delete,
        };
        delete.IsCheckedChanged += (_, _) => gitObject.Delete = delete.IsChecked == true;
        Grid.SetColumn(delete, 6);
        row.Children.Add(delete);
        GitUI.Compat.ListGridLines.AddColumnDividers(row);
        return row;

        static TextBlock CreateCell(string text, int column)
        {
            TextBlock cell = new()
            {
                Text = text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            cell.Classes.Add("gitextensions-data-grid-cell");
            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    [SuppressMessage("Usage", "VSTHRD200:Use Async suffix", Justification = "Preserve the original name while the portable owner joins asynchronous work.")]
    private async Task FindLargeFilesFunction(CancellationToken cancellationToken)
    {
        string? scanError = null;
        try
        {
            ArgumentNullException.ThrowIfNull(_gitModule);
            await TaskScheduler.Default.SwitchTo(alwaysYield: true);
            GitArgumentBuilder args = new("rev-list") { "HEAD" };
            _revList = (await GetOutputAsync(_gitModule, args, cancellationToken))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            await SetProgressAsync(value: 0, maximum: Math.Max(1, (int)(_revList.Length * 1.1f)), cancellationToken);

            Dictionary<string, DateTime> revData = [];
            await foreach (GitObject gitObject in GetLargeFiles(_threshold, cancellationToken))
            {
                string commit = gitObject.Commit.First();
                DateTime date = await GetRevisionDateAsync(_gitModule, commit, revData, cancellationToken);
                if (!_list.TryGetValue(gitObject.SHA, out GitObject? currentGitObject))
                {
                    gitObject.LastCommitDate = date;
                    _list.Add(gitObject.SHA, gitObject);
                    await RunOnGridAsync(() =>
                    {
                        _gitObjects.Add(gitObject);
                        if (_sortColumn is not null)
                        {
                            RefreshRows();
                        }
                    });
                }
                else if (!currentGitObject.Commit.Contains(commit))
                {
                    await RunOnGridAsync(() =>
                    {
                        if (currentGitObject.LastCommitDate < date)
                        {
                            currentGitObject.LastCommitDate = date;
                        }

                        currentGitObject.Commit.Add(commit);
                        ResetItem(currentGitObject);
                    });
                }
            }

            string objectsPackDirectory = _gitModule.ResolveGitInternalPath("objects/pack/");
            if (Directory.Exists(objectsPackDirectory))
            {
                string[] packFiles = Directory.GetFiles(objectsPackDirectory, "pack-*.idx");
                foreach (string pack in packFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    GitArgumentBuilder verifyPackArguments = new("verify-pack")
                    {
                        "-v",
                        pack.Quote(),
                    };
                    string[] objects = (await GetOutputAsync(_gitModule, verifyPackArguments, cancellationToken)).Split('\n');
                    await AdvancePackProgressAsync(_revList.Length, packFiles.Length, cancellationToken);
                    foreach (string objectData in objects.Where(item => item.Contains(" blob ", StringComparison.Ordinal)))
                    {
                        string[] dataFields = objectData.Split([' '], StringSplitOptions.RemoveEmptyEntries);
                        if (dataFields.Length > 3
                            && _list.TryGetValue(dataFields[0], out GitObject? currentGitObject)
                            && int.TryParse(dataFields[3], out int compressedSize))
                        {
                            await RunOnGridAsync(() =>
                            {
                                currentGitObject.CompressedSizeInBytes = compressedSize;
                                ResetItem(currentGitObject);
                            });
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The owning dialog is closing.
        }
        catch (Exception ex)
        {
            scanError = ex.Message;
        }
        finally
        {
            await _operations.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (IsVisible && !cancellationToken.IsCancellationRequested)
            {
                pbRevisions.IsVisible = false;

                // The original grid makes its Delete cells editable when the scan finishes.
                BranchesGrid.Classes.Remove("gitextensions-read-only-rows");
                Delete.IsEnabled = true;

                if (scanError is string error)
                {
                    // Let the tracked scan finish before the native error dialog pumps a close.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (IsVisible && !cancellationToken.IsCancellationRequested)
                        {
                            MessageBoxes.ShowError(this, error);
                        }
                    });
                }
            }
        }

        // Avalonia's ListBox collection and realized row state belong to the dispatcher.
        async Task RunOnGridAsync(Action update)
        {
            await _operations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            update();
        }

        void ResetItem(GitObject gitObject)
        {
            if (_sortColumn is null)
            {
                int index = _gitObjects.IndexOf(gitObject);
                _gitObjects[index] = gitObject;
            }
            else
            {
                RefreshRows();
            }
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        if (_gitModule is not null)
        {
            BranchesGrid.ItemsSource = _gitObjects;
            Delete.IsEnabled = false;
            _operations.FileAndForget(() => FindLargeFilesFunction(_scanCancellation.Token));
        }
    }

    [SuppressMessage("Usage", "VSTHRD200:Use Async suffix", Justification = "Preserve the original name while Git output is awaited per revision.")]
    private async IAsyncEnumerable<GitObject> GetLargeFiles(float threshold, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(_gitModule);
        int thresholdSize = (int)(threshold * 1024 * 1024);
        for (int i = 0; i < _revList.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SetProgressAsync(i, maximum: null, cancellationToken);

            string rev = _revList[i];
            GitArgumentBuilder lsTreeArguments = new("ls-tree")
            {
                "-zrl",
                rev.Quote(),
            };
            string[] objects = (await GetOutputAsync(_gitModule, lsTreeArguments, cancellationToken))
                .Split(['\0'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string objectData in objects)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // "100644 blob b17a497cdc6140aa3b9a681344522f44768165ac 2120195\tBin/Dictionaries/de-DE.dic"
                int pathSeparator = objectData.IndexOf('\t');
                if (pathSeparator < 0)
                {
                    continue;
                }

                string[] data = objectData[..pathSeparator].Split([' '], count: 4, StringSplitOptions.RemoveEmptyEntries);
                if (data.Length != 4
                    || data[1] != "blob"
                    || !int.TryParse(data[3], out int size)
                    || size < thresholdSize)
                {
                    continue;
                }

                string path = objectData[(pathSeparator + 1)..];
                yield return new GitObject(data[2], path, size, rev);
            }
        }
    }

    private static async Task<string> GetOutputAsync(
        IGitModule gitModule,
        ArgumentString arguments,
        CancellationToken cancellationToken)
    {
        ExecutionResult result = await gitModule.GitExecutable.ExecuteAsync(
            arguments,
            cancellationToken: cancellationToken);
        return result.StandardOutput;
    }

    private static async Task<DateTime> GetRevisionDateAsync(
        IGitModule gitModule,
        string revision,
        Dictionary<string, DateTime> revData,
        CancellationToken cancellationToken)
    {
        if (revData.TryGetValue(revision, out DateTime date))
        {
            return date;
        }

        GitArgumentBuilder arguments = new("show")
        {
            "-s",
            revision,
            "--format=\"%ci\"",
        };
        string revDate = await GetOutputAsync(gitModule, arguments, cancellationToken);
        if (!DateTime.TryParse(revDate, out date))
        {
            Trace.WriteLine($"Could not parse date '{revDate}' for commit '{revision}'");
            date = DateTime.MinValue;
        }

        revData.Add(revision, date);
        return date;
    }

    private async Task SetProgressAsync(int value, int? maximum, CancellationToken cancellationToken)
    {
        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (maximum.HasValue)
        {
            pbRevisions.Maximum = maximum.Value;
        }

        pbRevisions.Value = Math.Min(value, pbRevisions.Maximum);
    }

    private async Task AdvancePackProgressAsync(
        int revisionCount,
        int packFileCount,
        CancellationToken cancellationToken)
    {
        await _operations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        pbRevisions.Value = Math.Min(
            pbRevisions.Maximum,
            pbRevisions.Value + ((revisionCount * 0.1f) / packFileCount));
    }

    private void Header_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        string column = ReferenceEquals(sender, sHADataGridViewTextBoxColumn)
            ? nameof(GitObject.SHA)
            : ReferenceEquals(sender, pathDataGridViewTextBoxColumn)
                ? nameof(GitObject.Path)
                : ReferenceEquals(sender, sizeDataGridViewTextBoxColumn)
                    ? nameof(GitObject.Size)
                    : ReferenceEquals(sender, CompressedSize)
                        ? nameof(GitObject.CompressedSize)
                        : ReferenceEquals(sender, commitCountDataGridViewTextBoxColumn)
                            ? nameof(GitObject.CommitCount)
                            : nameof(GitObject.LastCommitDate);
        SortBy(column);
        e.Handled = true;
    }

    private void SortBy(string column)
    {
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;
        RefreshRows();
    }

    private void RefreshRows()
    {
        IEnumerable<GitObject> rows = _sortColumn switch
        {
            nameof(GitObject.SHA) => _gitObjects.OrderBy(item => item.SHA, StringComparer.Ordinal),
            nameof(GitObject.Path) => _gitObjects.OrderBy(item => item.Path, StringComparer.CurrentCulture),
            nameof(GitObject.Size) => _gitObjects.OrderBy(item => item.SizeInBytes),
            nameof(GitObject.CompressedSize) => _gitObjects.OrderBy(item => item.CompressedSizeInBytes),
            nameof(GitObject.CommitCount) => _gitObjects.OrderBy(item => item.CommitCount),
            nameof(GitObject.LastCommitDate) => _gitObjects.OrderBy(item => item.LastCommitDate),
            _ => _gitObjects,
        };
        if (!_sortAscending && _sortColumn is not null)
        {
            rows = rows.Reverse();
        }

        object? selected = BranchesGrid.SelectedItem;
        BranchesGrid.ItemsSource = rows.ToList();
        BranchesGrid.SelectedItem = selected ?? BranchesGrid.Items.Cast<GitObject>().FirstOrDefault();
    }

    private static string GenerateCommand(IEnumerable<GitObject> gitObjects, bool useWindowsBatch)
        => useWindowsBatch ? GenerateWindowsCommand(gitObjects) : GeneratePosixCommand(gitObjects);

    private static string GenerateWindowsCommand(IEnumerable<GitObject> gitObjects)
    {
        StringBuilder sb = new();
        sb.AppendLine($"SET gitexe=\"{AppSettings.GitCommand}\"");

        foreach (GitObject gitObject in gitObjects.Where(item => item.Delete))
        {
            string path = gitObject.Path.Replace("%", "%%", StringComparison.Ordinal);
            string quotedPath = $"'{path.Replace("'", "'\\''", StringComparison.Ordinal)}'";
            sb.AppendLine($"%gitexe% filter-branch --index-filter \"git rm -r -f --cached --ignore-unmatch {quotedPath}\" --prune-empty -- --all");
        }

        sb.AppendLine("for /f \"usebackq\" %%a IN (`\"%gitexe% for-each-ref --format=\"%%^(refname^)\" refs/original/\"`) DO %gitexe% update-ref -d %%a");
        sb.AppendLine("%gitexe% reflog expire --expire=now --all");
        sb.AppendLine("%gitexe% gc --aggressive --prune=now");
        return sb.ToString();
    }

    private static string GeneratePosixCommand(IEnumerable<GitObject> gitObjects)
    {
        StringBuilder sb = new();
        sb.Append("#!/bin/sh\nset -e\n");
        sb.Append("gitexe=").Append(QuoteForPosixShell(BatchScript.GitCommand)).Append('\n');

        foreach (GitObject gitObject in gitObjects.Where(item => item.Delete))
        {
            sb.Append("\"$gitexe\" filter-branch --index-filter ")
                .Append(QuoteForPosixShell(
                    $"git rm -r -f --cached --ignore-unmatch -- {QuoteForPosixShell(gitObject.Path)}"))
                .Append(" --prune-empty -- --all\n");
        }

        sb.Append("\"$gitexe\" for-each-ref --format='%(refname)' refs/original/ | while IFS= read -r ref; do\n");
        sb.Append("  \"$gitexe\" update-ref -d \"$ref\"\n");
        sb.Append("done\n");
        sb.Append("\"$gitexe\" reflog expire --expire=now --all\n");
        sb.Append("\"$gitexe\" gc --aggressive --prune=now\n");
        return sb.ToString();
    }

    private static string QuoteForPosixShell(string value)
        => $"'{value.Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";

    private void Delete_Click(object? sender, EventArgs e)
    {
        if (!IsVisible || !Delete.IsEnabled)
        {
            return;
        }

        string command = GenerateCommand(_gitObjects, BatchScript.UsesWindowsSyntax);
        if (MessageBoxes.Show(
                this,
                _areYouSureToDelete.Text,
                _deleteCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Warning) == WinFormsShims.DialogResult.Yes)
        {
            IGitUICommands commands = _commands ?? throw new InvalidOperationException($"{nameof(FindLargeFilesForm)} was constructed incorrectly.");
            commands.StartBatchFileProcessDialog(command);
        }

        Close();
    }

    private void Cancel_Click(object? sender, EventArgs e)
    {
        DialogResult = WinFormsShims.DialogResult.Cancel;
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddHeaderTranslationItem(translation, nameof(sHADataGridViewTextBoxColumn), "SHA");
        AddHeaderTranslationItem(translation, nameof(pathDataGridViewTextBoxColumn), "Path");
        AddHeaderTranslationItem(translation, nameof(sizeDataGridViewTextBoxColumn), "Size");
        AddHeaderTranslationItem(translation, nameof(CompressedSize), "Compressed size");
        AddHeaderTranslationItem(translation, nameof(commitCountDataGridViewTextBoxColumn), "Commit count");
        AddHeaderTranslationItem(translation, nameof(lastCommitDateDataGridViewTextBoxColumn), "Last commit date");
        AddHeaderTranslationItem(translation, nameof(dataGridViewCheckBoxColumn1), "Delete");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, sHADataGridViewTextBoxColumn, nameof(sHADataGridViewTextBoxColumn), "SHA");
        TranslateHeader(translation, pathDataGridViewTextBoxColumn, nameof(pathDataGridViewTextBoxColumn), "Path");
        TranslateHeader(translation, sizeDataGridViewTextBoxColumn, nameof(sizeDataGridViewTextBoxColumn), "Size");
        TranslateHeader(translation, CompressedSize, nameof(CompressedSize), "Compressed size");
        TranslateHeader(translation, commitCountDataGridViewTextBoxColumn, nameof(commitCountDataGridViewTextBoxColumn), "Commit count");
        TranslateHeader(translation, lastCommitDateDataGridViewTextBoxColumn, nameof(lastCommitDateDataGridViewTextBoxColumn), "Last commit date");
        TranslateHeader(translation, dataGridViewCheckBoxColumn1, nameof(dataGridViewCheckBoxColumn1), "Delete");
    }

    private static void AddHeaderTranslationItem(ITranslation translation, string fieldName, string text)
        => translation.AddTranslationItem(nameof(FindLargeFilesForm), fieldName, "HeaderText", text);

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(
            nameof(FindLargeFilesForm),
            fieldName,
            "HeaderText",
            () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    internal static TestAccessor GetTestAccessor() => new();

    internal readonly struct TestAccessor
    {
        public string GenerateCommand(IEnumerable<GitObject> gitObjects)
            => FindLargeFilesForm.GenerateCommand(gitObjects, useWindowsBatch: true);
    }
}
