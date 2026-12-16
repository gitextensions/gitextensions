using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The read-only sortable DataGridView is represented by a header and typed ListBox.
public sealed partial class FormReflog : GitModuleForm
{
    private sealed class SortableRefLineList : List<RefLine>
    {
        private static readonly Dictionary<string, Comparer<RefLine>> _comparers;

        static SortableRefLineList()
        {
            _comparers = new(StringComparer.Ordinal)
            {
                [nameof(RefLine.Sha)] = Comparer<RefLine>.Create((x, y) => x.Sha.CompareTo(y.Sha)),
                [nameof(RefLine.Ref)] = Comparer<RefLine>.Create((x, y) => string.Compare(x.Ref, y.Ref, StringComparison.Ordinal)),
                [nameof(RefLine.Action)] = Comparer<RefLine>.Create((x, y) => string.Compare(x.Action, y.Action, StringComparison.CurrentCulture)),
            };
        }

        public static IReadOnlyList<RefLine> Sort(IEnumerable<RefLine> refLines, string column, bool ascending)
            => ascending
                ? refLines.OrderBy(refLine => refLine, _comparers[column]).ToArray()
                : refLines.OrderByDescending(refLine => refLine, _comparers[column]).ToArray();
    }

    private readonly TranslationString _continueResetCurrentBranchEvenWithChangesText = new("You have changes in your working directory that could be lost.\n\nDo you want to continue?");
    private readonly TranslationString _continueResetCurrentBranchCaptionText = new("Changes not committed...");
    private readonly CancellationTokenSequence _loadSequence = new();

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _loadOperations = GitUI.Compat.DesignTimeTaskManager.Create();

    private IReadOnlyList<RefLine> _refLines = [];
    private List<string> _branchRefs = [];

    [GeneratedRegex(@"^(?<sha>[^ ]+) (?<ref>[^:]+): (?<action>.+)$", RegexOptions.ExplicitCapture)]
    private static partial Regex ReflogRegex { get; }
    private string? _currentBranch;
    private bool _isBranchCheckedOut;
    private string? _sortColumn;
    private bool _sortAscending = true;
    private bool _isDirtyDir;

    private int _lastHitRowIndex = -1;

    public FormReflog()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormReflog(IGitUICommands uiCommands)
        : base(uiCommands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        // The Avalonia row list and its column headers are separate controls.
        Compat.WinFormsControls.DataGridView.TrackCurrentColumn(gridReflog, Sha);
        gridReflog.ItemTemplate = new FuncDataTemplate<RefLine>(CreateRefLineRow, supportsRecycling: false);
        gridReflog.SelectionChanged += (_, _) => UpdateActionState();
        gridReflog.AddHandler(PointerReleasedEvent, gridReflog_MouseClick, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        gridReflog.PointerMoved += gridReflog_MouseMove;
        Branches.SelectionChanged += Branches_SelectedIndexChanged;
        linkCurrentBranch.Click += linkCurrentBranch_LinkClicked;
        linkHead.Click += linkHead_Click;
        copySha1ToolStripMenuItem.Click += copySha1ToolStripMenuItem_Click;
        createABranchOnThisCommitToolStripMenuItem.Click += createABranchOnThisCommitToolStripMenuItem_Click;
        resetCurrentBranchOnThisCommitToolStripMenuItem.Click += resetCurrentBranchOnThisCommitToolStripMenuItem_Click;
        Sha.PointerReleased += Header_PointerReleased;
        Ref.PointerReleased += Header_PointerReleased;
        Action.PointerReleased += Header_PointerReleased;
        UpdateActionState();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (!TryGetUICommands(out _))
        {
            return;
        }

        FormReflog_Load(this, EventArgs.Empty);
    }

    private void FormReflog_Load(object? sender, EventArgs e)
    {
        SetRepositoryState(Module.IsDirtyDir(), Module.GetSelectedBranch());
        _lastHitRowIndex = 0;

        List<IGitRef> refs =
        [
            .. Module.GetRefs(RefsFilter.Heads).OrderBy(gitRef => gitRef.Name),
            .. Module.GetRemoteBranches().OrderBy(gitRef => gitRef.Name),
        ];
        HashSet<string> ambiguousNames = refs.GroupBy(gitRef => gitRef.Name, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        List<string> branches =
        [
            "HEAD",
            .. refs.Select(gitRef => ambiguousNames.Contains(gitRef.Name) ? gitRef.CompleteName : gitRef.Name),
        ];
        _branchRefs = ["HEAD", .. refs.Select(gitRef => gitRef.CompleteName)];
        Branches.ItemsSource = branches;
        Branches.SelectedIndex = 0;
    }

    private void SetRepositoryState(bool isDirtyDir, string currentBranch)
    {
        _isDirtyDir = isDirtyDir;
        _currentBranch = currentBranch;
        _isBranchCheckedOut = _currentBranch != DetachedHeadParser.DetachedBranch;
        linkCurrentBranch.Content = "current branch (" + _currentBranch + ")";
        linkCurrentBranch.IsVisible = _isBranchCheckedOut;
        lblDirtyWorkingDirectory.IsVisible = _isDirtyDir;
        UpdateActionState();
    }

    protected override void OnClosed(EventArgs e)
    {
        _loadSequence.CancelCurrent();
        _loadOperations.JoinPendingOperations();
        _loadSequence.Dispose();
        base.OnClosed(e);
    }

    private Control CreateRefLineRow(RefLine? refLine, INameScope? nameScope)
    {
        Grid row = new()
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(41)),
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "ReflogSha" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "ReflogRef" },
                new ColumnDefinition(GridLength.Star),
            },
        };
        if (refLine is null)
        {
            return row;
        }

        // The ListBox row has no native DataGridView row header or column rules.
        ListGridLines.AddRowHeader(row);
        row.Children.Add(CreateCell(refLine.Sha.ToString(), column: 1));
        row.Children.Add(CreateCell(refLine.Ref, column: 2));
        row.Children.Add(CreateCell(refLine.Action, column: 3));
        ListGridLines.AddColumnDividers(row);
        return row;

        static TextBlock CreateCell(string text, int column)
        {
            TextBlock cell = new()
            {
                Text = text,
                Margin = new Avalonia.Thickness(6, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };

            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private void Branches_SelectedIndexChanged(object? sender, EventArgs e)
    {
        int index = Branches.SelectedIndex;
        if (index < 0 || index >= _branchRefs.Count || !TryGetUICommands(out _))
        {
            return;
        }

        DisplayRefLog(_branchRefs[index]);
    }

    private void DisplayRefLog(string item)
    {
        CancellationToken cancellationToken = _loadSequence.Next();
        Cursor = new Cursor(StandardCursorType.Wait);
        Branches.IsEnabled = false;

        _loadOperations.FileAndForget(async () =>
        {
            try
            {
                (IReadOnlyList<RefLine> refLines, string? error) = await Task.Run(() =>
                {
                    // Git reads the complete ref and supplies the short name for the visible rows.
                    GitArgumentBuilder arguments = new("reflog")
                    {
                        "--no-abbrev",
                        "--format=%H %gd: %gs".Quote(),
                        item,
                        "--",
                    };
                    ExecutionResult result = Module.GitExecutable.Execute(arguments, throwOnErrorExit: false, cancellationToken: cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    IReadOnlyList<RefLine> rows = result.ExitedSuccessfully ? ParseReflogOutput(result.StandardOutput) : [];
                    return (rows, result.ExitedSuccessfully ? null : result.AllOutput.Trim());
                }, cancellationToken);

                await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                Cursor = null;
                Branches.IsEnabled = true;
                _sortColumn = null;
                _sortAscending = true;
                SortableRefLineList refLinesList = new();
                refLinesList.AddRange(refLines);
                SetRefLines(refLinesList, selectedRefLine: null);
                if (error is not null)
                {
                    MessageBoxes.Show(this, $"{item}{Environment.NewLine}{error}".TrimEnd(), TranslatedStrings.Error,
                        WinFormsShims.MessageBoxButtons.OK,
                        WinFormsShims.MessageBoxIcon.Error);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        });
    }

    private static IReadOnlyList<RefLine> ParseReflogOutput(string output)
        =>
        [
            .. from line in output.LazySplit('\n')
               where line.Length != 0
               select ReflogRegex.Match(line)
               into match
               where match.Success
               select new RefLine(
                   ObjectId.Parse(match.Groups["sha"].ValueSpan),
                   match.Groups["ref"].Value,
                   match.Groups["action"].Value),
        ];

    private void Header_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        string column = ReferenceEquals(sender, Sha)
            ? nameof(RefLine.Sha)
            : ReferenceEquals(sender, Ref)
                ? nameof(RefLine.Ref)
                : nameof(RefLine.Action);
        SortBy(column);
        e.Handled = true;
    }

    private void SortBy(string column)
    {
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;

        RefLine? selectedRefLine = gridReflog.SelectedItem as RefLine;
        SetRefLines(SortableRefLineList.Sort(_refLines, column, _sortAscending), selectedRefLine);
    }

    private void SetRefLines(IReadOnlyList<RefLine> refLines, RefLine? selectedRefLine)
    {
        ListGridLines.ShowSortGlyph((Grid)Sha.Parent!, _sortColumn switch
        {
            nameof(RefLine.Sha) => Sha,
            nameof(RefLine.Ref) => Ref,
            nameof(RefLine.Action) => Action,
            _ => null,
        }, _sortAscending);
        _refLines = refLines;
        gridReflog.ItemsSource = refLines;
        gridReflog.SelectedItem = selectedRefLine is not null && refLines.Contains(selectedRefLine)
            ? selectedRefLine
            : refLines.FirstOrDefault();
        UpdateActionState();
    }

    private void createABranchOnThisCommitToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        ObjectId objectId = GetShaOfRefLine();
        if (objectId.IsZero)
        {
            return;
        }

        UICommands.DoActionOnRepo(() =>
        {
            using FormCreateBranch form = new(UICommands, objectId);
            form.CheckoutAfterCreation = false;
            form.UserAbleToChangeRevision = false;
            form.CouldBeOrphan = false;
            return form.ShowDialog(this) == WinFormsShims.DialogResult.OK;
        });
    }

    private ObjectId GetShaOfRefLine()
        => GetSelectedRefLine()?.Sha ?? default;

    private FormResetCurrentBranch.ResetType GetResetType()
        => _isDirtyDir ? FormResetCurrentBranch.ResetType.Soft : FormResetCurrentBranch.ResetType.Hard;

    private void resetCurrentBranchOnThisCommitToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (GetSelectedRefLine() is not RefLine refLine)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        string branch = module.GetSelectedBranch();

        // Another Git process can change the working directory or checkout while this dialog is open.
        SetRepositoryState(module.IsDirtyDir(), branch);
        if (!_isBranchCheckedOut)
        {
            return;
        }

        FormResetCurrentBranch.ResetType resetType = GetResetType();
        if (_isDirtyDir
            && MessageBoxes.Show(
                this,
                _continueResetCurrentBranchEvenWithChangesText.Text,
                _continueResetCurrentBranchCaptionText.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Warning,
                WinFormsShims.MessageBoxDefaultButton.Button2) != WinFormsShims.DialogResult.Yes)
        {
            return;
        }

        string currentBranch = module.GetSelectedBranch();
        if (currentBranch != branch)
        {
            SetRepositoryState(module.IsDirtyDir(), currentBranch);
            return;
        }

        GitRevision gitRevision = module.GetRevision(refLine.Sha);
        commands.DoActionOnRepo(() =>
        {
            using FormResetCurrentBranch form = FormResetCurrentBranch.Create(commands, gitRevision, resetType);
            return form.ShowDialog(this) == WinFormsShims.DialogResult.OK;
        });
    }

    private void copySha1ToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        ObjectId objectId = GetShaOfRefLine();
        if (!objectId.IsZero)
        {
            ClipboardUtil.TrySetText(objectId.ToString());
        }
    }

    private void linkCurrentBranch_LinkClicked(object? sender, EventArgs e)
    {
        Branches.SelectedIndex = _branchRefs.IndexOf(GitRefName.RefsHeadsPrefix + _currentBranch);
    }

    private void linkHead_Click(object? sender, EventArgs e)
    {
        Branches.SelectedIndex = 0;
    }

    private void gridReflog_MouseMove(object? sender, PointerEventArgs e)
    {
        ListBoxItem? item = (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not RefLine refLine)
        {
            return;
        }

        int rowIndex = -1;
        for (int index = 0; index < _refLines.Count; index++)
        {
            if (ReferenceEquals(_refLines[index], refLine))
            {
                rowIndex = index;
                break;
            }
        }

        if (rowIndex >= 0 && rowIndex != _lastHitRowIndex)
        {
            _lastHitRowIndex = rowIndex;
            gridReflog.SelectedItem = refLine;
        }
    }

    private RefLine? GetSelectedRefLine() => gridReflog.SelectedItem as RefLine;

    private void gridReflog_MouseClick(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse
            || e.Source is not Avalonia.Visual source
            || !new Avalonia.Rect(gridReflog.Bounds.Size).Contains(e.GetPosition(gridReflog))
            || source.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) is not null)
        {
            return;
        }

        // Select the row before Avalonia raises the native right-click ContextRequested event.
        ListBoxItem? item = source.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is RefLine refLine)
        {
            gridReflog.SelectedItem = refLine;
        }

        // WinForms opens the same menu for the rest of the grid's mouse clicks.
        if (e.InitialPressMouseButton != MouseButton.Right)
        {
            contextMenuStripReflog.Open(gridReflog);
        }
    }

    private void UpdateActionState()
    {
        bool hasSelection = GetSelectedRefLine() is not null;
        copySha1ToolStripMenuItem.IsEnabled = hasSelection;
        createABranchOnThisCommitToolStripMenuItem.IsEnabled = hasSelection;
        resetCurrentBranchOnThisCommitToolStripMenuItem.IsEnabled = hasSelection && _isBranchCheckedOut;
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddHeaderTranslationItem(translation, nameof(Sha), "SHA-1");
        AddHeaderTranslationItem(translation, nameof(Ref), "Ref");
        AddHeaderTranslationItem(translation, nameof(Action), "Action");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, Sha, nameof(Sha), "SHA-1");
        TranslateHeader(translation, Ref, nameof(Ref), "Ref");
        TranslateHeader(translation, Action, nameof(Action), "Action");
    }

    private static void AddHeaderTranslationItem(ITranslation translation, string fieldName, string text)
    {
        translation.AddTranslationItem(nameof(FormReflog), fieldName, "HeaderText", text);
    }

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormReflog), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }
}

internal sealed class RefLine
{
    public ObjectId Sha { get; set; }
    public string Ref { get; set; }
    public string Action { get; set; }

    public RefLine(ObjectId sha, string @ref, string action)
    {
        Sha = sha;
        Ref = @ref;
        Action = action;
    }
}
