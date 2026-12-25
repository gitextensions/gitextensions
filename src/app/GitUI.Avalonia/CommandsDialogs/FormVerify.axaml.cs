using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Tag;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// Avalonia's header-plus-ListBox grid provides sortable columns and selection checkboxes.
public partial class FormVerify : GitModuleForm
{
    private const string _commitColumns = "20,56,58,*,150,60,60";
    private const string _objectColumns = "20,56,*,0,0,60,0";
    private const string _restoredObjectsTagPrefix = "LOST_FOUND_";

    private readonly TranslationString _removeDanglingObjectsCaption = new("Remove");
    private readonly TranslationString _removeDanglingObjectsQuestion = new("Are you sure you want to delete all dangling objects?");
    private readonly TranslationString _xTagsCreated = new("{0} Tags created." + Environment.NewLine + Environment.NewLine + "Do not forget to delete these tags when finished.");
    private readonly TranslationString _selectLostObjectsToRestoreMessage = new("Select objects to restore.");
    private readonly TranslationString _selectLostObjectsToRestoreCaption = new("Restore lost objects");
    private readonly TranslationString _seemingly = new("seemingly");
    private readonly TranslationString _lostObjectUnreadable = new("Object could not be read. It may be corrupted or no longer available.");

    private readonly List<LostObject> _lostObjects = [];
    private readonly HashSet<ObjectId> _selectedObjectIds = [];
    private readonly CancellationTokenSequence _typeDetectionSequence = new();

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _loadOperations = GitUI.Compat.DesignTimeTaskManager.Create();
    private readonly SortableLostObjectsList _filteredLostObjects = [];
    private double _dateColumnWidth;
    private double _typeColumnWidth;
    private readonly SelectAllCheckBox _selectedItemsHeader;
    private readonly IGitTagController? _gitTagController;

    private LostObject? _previewedItem;
    private string? _sortColumn;
    private bool _sortAscending;
    private string? _defaultFilename;
    private bool _updatingSelectionHeader;
    private bool _refreshingRows;
    private bool _typeDetected;

    // https://en.wikipedia.org/wiki/List_of_file_signatures
    private static readonly Dictionary<string, string> _languagesStartOfFile = new()
    {
        { @"{\rtf", "rtf" },
        { "{", "json" },
        { "#include", "cpp" },
        { "import {", "js" },
        { "import * as", "js" },
        { "import \"", "js" },
        { "export ", "js" },
        { "import ", "java" },
        { "from", "py" },
        { "package", "go" },
        { "namespace ", "fs" },
        { "#!", "sh" },
        { "[", "ini" },
        { "using ", "cs" },
        { "# ", "md" },
        { "##", "md" },
        { "<!doctype html", "html" },
        { "<html", "html" },
        { "<?xml", "xml" },
        { "use ", "rs" },
        { "%PDF", "pdf" },
        { "PK", "zip" },
        { "MZ", "exe" },
        { @"\document", "tex" },
        { "\u0089PNG", "png" },
        { "ÿØÿQ", "jp2" },
        { "ÿØÿ", "jpg" },
        { "ÿ\x0A", "jxl" },
        { "RIFF", "webp" },
        { "<svg", "svg" },
        { "BM", "bmp" },
        { "7z", "7z" },
        { "GIF", "gif" },
        { "ÐÏ\x11à¡±\x1Aá", "doc" },
        { "qoif", "qoi" },
        { "Rar!", "rar" },
        { "%!PS", "ps" },
        { "OggS", "ogg" },
        { "8BPS", "psf" },
        { "ID3", "mp3" },
        { "CD001", "iso" },
        { "fLaC", "flac" },
        { "FLIF", "flif" },
        { "␚Eß£", "mkv" },
        { "<", "xml" },
    };

    public FormVerify()
    {
        InitializeComponent();
        _selectedItemsHeader = columnIsLostObjectSelected;
        WireControls();
        InitializeComplete();
    }

    private static readonly Dictionary<string, string[]> _fileTypesEquivalences = new()
    {
        { "js", ["ts", "jsx", "tsx"] },
        { "html", ["php", "cshtml"] },
        { "cpp", ["c"] },
        { "xml", ["config", "settings", "csproj", "xlf", "props"] },
        { "zip", ["docx", "xlsx", "pptx", "odt", "ods", "odp", "epub", "jar", "msix"] },
        { "exe", ["dll"] },
        { "doc", ["xls", "ppt", "msi"] },
        { "md", ["sh", "yml"] },
        { "txt", ["csv", "css", "md", "yml"] },
    };

    public FormVerify(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();

        // Avalonia uses one control for the checkbox column header and its select-all action.
        _selectedItemsHeader = columnIsLostObjectSelected;
        WireControls();
        fileViewer.UICommandsSource = this;
        _gitTagController = new GitTagController(commands);
        InitializeComplete();
    }

    private void WireControls()
    {
        // Avalonia attaches a popup to each control. Share the original component's timing across both.
        ToolTip timing = new(initialDelay: 0, autoPopDelay: 5000, reshowDelay: 100);
        timing.ConfigureTiming(ShowOtherObjects);
        timing.ConfigureTiming(ShowCommitsAndTags);

        Warnings.ItemTemplate = new FuncDataTemplate<LostObject>(CreateLostObjectRow, supportsRecycling: false);
        UpdateColumnLayout();
        Warnings.SelectionChanged += Warnings_SelectionChanged;
        Compat.WinFormsControls.DataGridView.TrackCurrentColumn(Warnings, (Border)columnIsLostObjectSelected.Parent!);
        fileViewer.ExtraDiffArgumentsChanged += Warnings_SelectionChanged;

        Warnings.DoubleTapped += Warnings_CellMouseDoubleClick;
        Warnings.KeyDown += Warnings_KeyDown;
        Warnings.AddHandler(PointerPressedEvent, Warnings_CellMouseDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) => e.Handled = ProcessKeyPreview(e), RoutingStrategies.Tunnel);
        mnuLostObjects.Opening += mnuLostObjects_Opening;
        mnuLostObjectView.Click += mnuLostObjectView_Click;
        mnuLostObjectsCreateTag.Click += mnuLostObjectsCreateTag_Click;
        mnuLostObjectsCreateBranch.Click += mnuLostObjectsCreateBranch_Click;
        copyHashToolStripMenuItem.Click += copyHashToolStripMenuItem_Click;
        copyParentHashToolStripMenuItem.Click += copyParentHashToolStripMenuItem_Click;
        saveAsToolStripMenuItem.Click += saveAsToolStripMenuItem_Click;
        ShowCommitsAndTags.IsCheckedChanged += ShowCommitsCheckedChanged;
        ShowOtherObjects.IsCheckedChanged += ShowOtherObjects_CheckedChanged;
        NoReflogs.IsCheckedChanged += NoReflogsCheckedChanged;
        FullCheck.IsCheckedChanged += FullCheckCheckedChanged;
        Unreachable.IsCheckedChanged += UnreachableCheckedChanged;
        _selectedItemsHeader.IsCheckedChanged += SelectionHeader_CheckedChanged;
        columnDate.PointerReleased += (_, e) => SortBy(nameof(LostObject.Date), e);
        columnType.PointerReleased += (_, e) => SortBy(nameof(LostObject.RawType), e);
        columnSubject.PointerReleased += (_, e) => SortBy(nameof(LostObject.Subject), e);
        columnAuthor.PointerReleased += (_, e) => SortBy(nameof(LostObject.Author), e);
        columnHash.PointerReleased += (_, e) => SortBy(nameof(LostObject.ObjectId), e);
        columnParent.PointerReleased += (_, e) => SortBy(nameof(LostObject.Parent), e);
        SaveObjects.Click += SaveObjectsClick;
        Remove.Click += RemoveClick;
        DeleteAllLostAndFoundTags.Click += DeleteAllLostAndFoundTagsClick;
        btnRestoreSelectedObjects.Click += btnRestoreSelectedObjects_Click;
        btnCloseDialog.Click += (_, _) => DialogResult = WinFormsShims.DialogResult.Cancel;
        UpdateContextMenuItems();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        if (TryGetUICommands(out _))
        {
            FormVerifyShown(this, e);
        }
    }

    private Control CreateLostObjectRow(LostObject? lostObject, INameScope? nameScope)
    {
        Grid row = new() { ColumnDefinitions = GetColumnLayout() };
        if (lostObject is null)
        {
            return row;
        }

        CheckBox selected = new()
        {
            // TODO this property is not on the bound type
            IsChecked = _selectedObjectIds.Contains(lostObject.ObjectId),
            Classes = { "gitextensions-grid-check" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        selected.IsCheckedChanged += (_, _) => SetObjectSelected(lostObject, selected.IsChecked == true);
        row.Children.Add(selected);
        row.Children.Add(CreateCell(lostObject.Date?.ToString("g") ?? string.Empty, 1));
        row.Children.Add(CreateCell(lostObject.RawType, 2));
        row.Children.Add(CreateCell(lostObject.Subject ?? string.Empty, 3, wrap: true));
        row.Children.Add(CreateCell(lostObject.Author ?? string.Empty, 4));
        row.Children.Add(CreateCell(lostObject.ObjectId.ToString(), 5, monospace: true));
        row.Children.Add(CreateCell(lostObject.Parent.IsZero ? string.Empty : lostObject.Parent.ToString(), 6, monospace: true));
        ListGridLines.AddColumnDividers(row);
        return row;

        static TextBlock CreateCell(string text, int column, bool monospace = false, bool wrap = false)
        {
            TextBlock cell = new()
            {
                Text = text,
                Classes = { "gitextensions-data-grid-cell" },
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (monospace)
            {
                cell.FontFamily = AvaloniaFontSettings.MonoFamily;
            }

            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private void SetObjectSelected(LostObject lostObject, bool selected)
    {
        if (selected)
        {
            _selectedObjectIds.Add(lostObject.ObjectId);
        }
        else
        {
            _selectedObjectIds.Remove(lostObject.ObjectId);
        }

        UpdateSelectionHeader();
    }

    private void SelectionHeader_CheckedChanged(object? sender, EventArgs e)
    {
        if (_updatingSelectionHeader || _selectedItemsHeader.IsChecked is not bool selected)
        {
            return;
        }

        if (selected)
        {
            _selectedObjectIds.UnionWith(_filteredLostObjects.Select(item => item.ObjectId));
        }
        else
        {
            _selectedObjectIds.ExceptWith(_filteredLostObjects.Select(item => item.ObjectId));
        }

        RefreshRows(CurrentItem);
    }

    private void UpdateSelectionHeader()
    {
        _updatingSelectionHeader = true;
        int selectedCount = _filteredLostObjects.Count(item => _selectedObjectIds.Contains(item.ObjectId));
        _selectedItemsHeader.IsChecked = selectedCount == 0
            ? false
            : selectedCount == _filteredLostObjects.Count
                ? true
                : null;
        _updatingSelectionHeader = false;
    }

    private LostObject? CurrentItem => Warnings.SelectedItem as LostObject;

    private void FormVerifyShown(object sender, EventArgs e)
    {
        UpdateLostObjects();
    }

    private void SaveObjectsClick(object? sender, EventArgs e)
    {
        FormProcess.ShowDialog(this, UICommands, $"fsck-objects --lost-found{GetOptions()}", Module.WorkingDir, input: null, useDialogSettings: true);
        UpdateLostObjects();
    }

    private void RemoveClick(object? sender, EventArgs e)
    {
        if (MessageBoxes.Show(
                this,
                _removeDanglingObjectsQuestion.Text,
                _removeDanglingObjectsCaption.Text,
                WinFormsShims.MessageBoxButtons.YesNo,
                WinFormsShims.MessageBoxIcon.Question) != WinFormsShims.DialogResult.Yes)
        {
            return;
        }

        FormProcess.ShowDialog(this, UICommands, arguments: "prune", Module.WorkingDir, input: null, useDialogSettings: true);
        UpdateLostObjects();
    }

    private void mnuLostObjectView_Click(object? sender, EventArgs e)
    {
        ViewCurrentItem();
    }

    private void mnuLostObjectsCreateTag_Click(object? sender, EventArgs e)
    {
        if (CurrentItem is not { ObjectType: LostObjectType.Commit })
        {
            return;
        }

        using FormCreateTag form = new(UICommands, GetCurrentGitRevision());
        if (form.ShowDialog(this) == WinFormsShims.DialogResult.OK)
        {
            UpdateLostObjects();
        }
    }

    private void mnuLostObjectsCreateBranch_Click(object? sender, EventArgs e)
    {
        if (CurrentItem is not { ObjectType: LostObjectType.Commit })
        {
            return;
        }

        using FormCreateBranch form = new(UICommands, GetCurrentGitRevision());
        if (form.ShowDialog(this) == WinFormsShims.DialogResult.OK)
        {
            UpdateLostObjects();
        }
    }

    private void DeleteAllLostAndFoundTagsClick(object? sender, EventArgs e)
    {
        DeleteLostFoundTags();
        UpdateLostObjects();
    }

    private void ReloadForOptionChange()
    {
        if (TryGetUICommands(out _))
        {
            UpdateLostObjects();
        }
    }

    private void btnRestoreSelectedObjects_Click(object? sender, EventArgs e)
    {
        DeleteLostFoundTags();
        int restoredObjectsCount = CreateLostFoundTags();
        if (restoredObjectsCount == 0)
        {
            return;
        }

        MessageBoxes.Show(
            this,
            string.Format(_xTagsCreated.Text, restoredObjectsCount),
            "Tags created",
            WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Information);

        if (restoredObjectsCount == _filteredLostObjects.Count)
        {
            // if user restored all items, nothing else to do in this form.
            // User wants to see restored commits, so close this dialog and return to the main window.
            DialogResult = WinFormsShims.DialogResult.OK;
            return;
        }

        UpdateLostObjects();
    }

    private void UnreachableCheckedChanged(object? sender, EventArgs e)
    {
        ReloadForOptionChange();
    }

    private void FullCheckCheckedChanged(object? sender, EventArgs e)
    {
        ReloadForOptionChange();
    }

    private void NoReflogsCheckedChanged(object? sender, EventArgs e)
    {
        ReloadForOptionChange();
    }

    private void ShowCommitsCheckedChanged(object? sender, EventArgs e)
    {
        if (ShowCommitsAndTags.IsChecked != true && ShowOtherObjects.IsChecked != true)
        {
            ShowOtherObjects.IsChecked = true;
        }
        else
        {
            UpdateFilteredLostObjects();
        }
    }

    private void ShowOtherObjects_CheckedChanged(object? sender, EventArgs e)
    {
        if (ShowCommitsAndTags.IsChecked != true && ShowOtherObjects.IsChecked != true)
        {
            ShowCommitsAndTags.IsChecked = true;
        }
        else
        {
            UpdateFilteredLostObjects();
        }
    }

    // NOTE: hack to select row under cursor on right click and context menu open
    private void Warnings_CellMouseDown(object? sender, PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Warnings);
        if (!point.Properties.IsRightButtonPressed)
        {
            return;
        }

        ListBoxItem? item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is LostObject lostObject)
        {
            Warnings.SelectedItem = lostObject;
        }
    }

    private void Warnings_CellMouseDoubleClick(object? sender, TappedEventArgs e)
    {
        // ignore double click by header, user just wants to change sorting order
        ListBoxItem? item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.Content is not LostObject)
        {
            return;
        }

        // ignore double click by checkbox, user probably wanted to change checked state
        // Avalonia's list row uses a Grid, so locate the selection column by its arranged width.
        if (item.GetVisualDescendants().OfType<Grid>().FirstOrDefault(row => row.ColumnDefinitions.Count == 7) is Grid row
            && e.GetPosition(row).X < row.ColumnDefinitions[0].ActualWidth)
        {
            return;
        }

        ViewCurrentItem();
    }

    private void Warnings_SelectionChanged(object? sender, EventArgs e)
    {
        // Replacing a native ItemsSource clears and restores selection before the new rows are ready.
        if (_refreshingRows)
        {
            return;
        }

        LostObject? currentItem = CurrentItem;
        if (ReferenceEquals(_previewedItem, currentItem) || !TryGetUICommands(out _))
        {
            UpdateContextMenuItems();
            return;
        }

        _previewedItem = currentItem;
        if (currentItem is null)
        {
            _defaultFilename = null;
            fileViewer.Clear();
        }
        else
        {
            string content = GetLostObjectContent(Module, currentItem);
            if (currentItem.ObjectType is LostObjectType.Commit or LostObjectType.Tag)
            {
                _defaultFilename = "commit.patch";
                fileViewer.ViewFixedPatch(_defaultFilename, content);
            }
            else if (currentItem.ObjectType == LostObjectType.Blob)
            {
                _defaultFilename = GuessFileNameWithContent(content, currentItem.ObjectId.ToString());
                fileViewer.ViewText(_defaultFilename, content);
            }
            else
            {
                _defaultFilename = "file.txt";
                fileViewer.ViewText(_defaultFilename, content);
            }
        }

        UpdateContextMenuItems();
    }

    private static string GuessFileTypeWithContent(string content)
    {
        foreach (KeyValuePair<string, string> pair in _languagesStartOfFile)
        {
            if (content.StartsWith(pair.Key, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return "txt";
    }

    private static string GuessFileNameWithContent(string content, string hash)
        => $"LOST_FOUND_{hash}.{GuessFileTypeWithContent(content)}";

    private void UpdateLostObjects()
    {
        _typeDetectionSequence.CancelCurrent();
        using (WaitCursorScope.Enter())
        {
            // The embedded terminal merges Git's progress with the object records this view parses.
            string cmdOutput = FormProcess.ReadDialog(this, UICommands, $"fsck-objects --no-progress{GetOptions()}", Module.WorkingDir, input: null, useDialogSettings: true);
            if (FormProcess.IsOperationAborted(cmdOutput))
            {
                DialogResult = WinFormsShims.DialogResult.Abort;
                return;
            }

            _lostObjects.Clear();
            _lostObjects.AddRange(ParseLostObjects(Module, cmdOutput));
            _selectedObjectIds.IntersectWith(_lostObjects.Select(item => item.ObjectId));
            _typeDetected = false;
            _sortColumn = nameof(LostObject.Date);
            _sortAscending = false;
            UpdateFilteredLostObjects();
        }
    }

    private static IReadOnlyList<LostObject> ParseLostObjects(IGitModule module, string cmdOutput)
    {
        List<LostObject> lostObjects =
        [
            .. cmdOutput
                .Split(Delimiters.LineFeedAndCarriageReturn)
                .Where(line => !string.IsNullOrEmpty(line))
                .Select(line => LostObject.TryParse(module, line))
                .WhereNotNull(),
        ];

        LostObject[] commits = [.. lostObjects.Where(item => item.ObjectType == LostObjectType.Commit)];
        List<string> metadata = new(commits.Length);

        // Based on process max command line length and hash length (with a margin)
        int batchSize = 30_000 / (ObjectId.Sha1CharCount + 1);
        for (int currentBatch = 0; currentBatch * batchSize < commits.Length; currentBatch++)
        {
            LostObject[] nextBatch = [.. commits.Skip(currentBatch * batchSize).Take(batchSize)];
            metadata.AddRange(LostObject.GetCommitsMetadata(module, nextBatch.Select(item => item.ObjectId.ToString())));
        }

        int commitCount = Math.Min(commits.Length, metadata.Count);
        for (int i = 0; i < commitCount; i++)
        {
            commits[i].FillCommitData(module, metadata[i]);
        }

        return [.. lostObjects.OrderByDescending(item => item.Date)];
    }

    private void UpdateFilteredLostObjects()
    {
        LostObject? selectedItem = CurrentItem;
        _filteredLostObjects.Clear();
        _filteredLostObjects.AddRange(_lostObjects.Where(IsMatchToFilter));
        ////Warnings.DataSource = filteredLostObjects;
        ApplySort();
        UpdateColumnLayout();
        RefreshRows(selectedItem);
        DetectBlobTypes();
    }

    private void DetectBlobTypes()
    {
        if (_typeDetected || ShowOtherObjects.IsChecked != true || !TryGetUICommands(out _))
        {
            return;
        }

        _typeDetected = true;
        IGitModule module = Module;
        string seemingly = _seemingly.Text;
        CancellationToken cancellationToken = _typeDetectionSequence.Next();
        LostObject[] blobs = [.. _lostObjects.Where(item => item.ObjectType == LostObjectType.Blob)];
        _loadOperations.FileAndForget(async () =>
        {
            List<(LostObject Item, string FileType)> detectedTypes = new(blobs.Length);
            foreach (LostObject item in blobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string content = GetLostObjectContent(module, item);
                detectedTypes.Add((item, GuessFileTypeWithContent(content)));
            }

            await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            // Native row templates and sorting read the same objects on the UI thread.
            foreach ((LostObject item, string fileType) in detectedTypes)
            {
                item.RawType += $" ({seemingly}: {fileType})";
            }

            if (ShowOtherObjects.IsChecked == true)
            {
                ApplySort();
                UpdateColumnLayout();
                RefreshRows(CurrentItem);
            }
        });
    }

    // TODO: add textbox for simple fulltext search/filtering (useful for large repos)
    private bool IsMatchToFilter(LostObject lostObject)
        => (ShowCommitsAndTags.IsChecked == true && lostObject.ObjectType is LostObjectType.Commit or LostObjectType.Tag)
            || (ShowOtherObjects.IsChecked == true && lostObject.ObjectType is not LostObjectType.Commit and not LostObjectType.Tag);

    private string GetLostObjectContent(IGitModule module, LostObject item)
    {
        try
        {
            return module.ShowObject(item.ObjectId, returnRaw: item.ObjectType == LostObjectType.Blob) ?? string.Empty;
        }
        catch (ExternalOperationException ex)
        {
            // The object could not be read (e.g. corrupted or pruned from the repository).
            return $"{_lostObjectUnreadable.Text}\n\n{ex.Message}";
        }
    }

    private string GetOptions()
    {
        string options = string.Empty;
        if (Unreachable.IsChecked == true)
        {
            options += " --unreachable";
        }

        if (FullCheck.IsChecked == true)
        {
            options += " --full";
        }

        if (NoReflogs.IsChecked == true)
        {
            options += " --no-reflogs";
        }

        return options;
    }

    private void ViewCurrentItem()
    {
        using FormEdit? form = CreateCurrentItemView();
        if (form is null)
        {
            return;
        }

        form.ShowDialog(this);
    }

    private FormEdit? CreateCurrentItemView()
    {
        if (CurrentItem is not LostObject currentItem || !TryGetUICommands(out _))
        {
            return null;
        }

        string content = GetLostObjectContent(Module, currentItem);
        if (string.IsNullOrEmpty(content))
        {
            return null;
        }

        return new FormEdit(UICommands, content, _defaultFilename!) { IsReadOnly = true };
    }

    private int CreateLostFoundTags()
    {
        List<LostObject> selectedLostObjects =
        [
            .. _filteredLostObjects.Where(item => _selectedObjectIds.Contains(item.ObjectId)),
        ];
        if (selectedLostObjects.Count == 0)
        {
            MessageBoxes.Show(
                this,
                _selectLostObjectsToRestoreMessage.Text,
                _selectLostObjectsToRestoreCaption.Text,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Warning);
            return 0;
        }

        int currentTag = 0;
        foreach (LostObject lostObject in selectedLostObjects)
        {
            currentTag++;
            string tagName = lostObject.ObjectType == LostObjectType.Tag ? lostObject.TagName! : currentTag.ToString();
            _gitTagController!.CreateTag(new GitCreateTagArgs($"{_restoredObjectsTagPrefix}{tagName}", lostObject.ObjectId), this);
        }

        return currentTag;
    }

    private void DeleteLostFoundTags()
    {
        foreach (IGitRef head in Module.GetRefs(RefsFilter.Tags))
        {
            if (head.Name.StartsWith(_restoredObjectsTagPrefix, StringComparison.Ordinal))
            {
                Module.DeleteTag(head.Name);
            }
        }
    }

    private ObjectId GetCurrentGitRevision()
    {
        return CurrentItem?.ObjectId ?? throw new InvalidOperationException("There are no current selected item.");
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _typeDetectionSequence.CancelCurrent();
        _loadOperations.JoinPendingOperations();
        _typeDetectionSequence.Dispose();
        base.OnClosed(e);
    }

    private void UpdateContextMenuItems()
    {
        LostObject? lostObject = CurrentItem;
        bool hasSelection = lostObject is not null;
        bool isCommit = lostObject?.ObjectType == LostObjectType.Commit;
        bool isBlob = lostObject?.ObjectType == LostObjectType.Blob;
        mnuLostObjectView.IsEnabled = hasSelection;
        mnuLostObjectsCreateTag.IsEnabled = isCommit;
        mnuLostObjectsCreateBranch.IsEnabled = isCommit;
        copyHashToolStripMenuItem.IsEnabled = hasSelection;
        copyParentHashToolStripMenuItem.IsEnabled = isCommit && lostObject is not null && !lostObject.Parent.IsZero;
        saveAsToolStripMenuItem.IsEnabled = isBlob;
    }

    private void mnuLostObjects_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UpdateContextMenuItems();
    }

    private void Warnings_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewCurrentItem();
            e.Handled = true;
        }
    }

    private void copyHashToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (CurrentItem is LostObject lostObject)
        {
            ClipboardUtil.TrySetText(lostObject.ObjectId.ToString());
        }
    }

    private void SortBy(string column, PointerReleasedEventArgs e)
    {
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;
        LostObject? selectedItem = CurrentItem;
        ApplySort();
        RefreshRows(selectedItem);
        e.Handled = true;
    }

    private void ApplySort()
    {
        if (_sortColumn is null)
        {
            return;
        }

        _filteredLostObjects.SortBy(_sortColumn, _sortAscending);

        // ListBox headers have no DataGridView sort glyph.
        ListGridLines.ShowSortGlyph((Grid)columnDate.Parent!, _sortColumn switch
        {
            nameof(LostObject.Date) => columnDate,
            nameof(LostObject.RawType) => columnType,
            nameof(LostObject.Subject) => columnSubject,
            nameof(LostObject.Author) => columnAuthor,
            nameof(LostObject.ObjectId) => columnHash,
            nameof(LostObject.Parent) => columnParent,
            _ => null,
        }, _sortAscending);
    }

    private void RefreshRows(LostObject? selectedItem)
    {
        _refreshingRows = true;
        try
        {
            Warnings.ItemsSource = null;
            Warnings.ItemsSource = _filteredLostObjects.ToArray();
            Warnings.SelectedItem = selectedItem is not null && _filteredLostObjects.Contains(selectedItem)
                ? selectedItem
                : _filteredLostObjects.FirstOrDefault();
        }
        finally
        {
            _refreshingRows = false;
        }

        Warnings_SelectionChanged(Warnings, EventArgs.Empty);
        UpdateSelectionHeader();
    }

    private void UpdateColumnLayout()
    {
        bool showCommitColumns = ShowCommitsAndTags.IsChecked == true;

        // WinForms sizes these columns to the header and the currently visible rows.
        _dateColumnWidth = Math.Max(56, WinFormsListViewColumnSizer.MeasureAutoSizedColumn(
            Warnings,
            _filteredLostObjects.Select(item => item.Date?.ToString("g")).Prepend(((TextBlock)columnDate.Child!).Text),
            sizeToHeader: false,
            firstColumn: false));
        _typeColumnWidth = Math.Max(58, WinFormsListViewColumnSizer.MeasureAutoSizedColumn(
            Warnings,
            _filteredLostObjects.Select(item => item.RawType).Prepend(((TextBlock)columnType.Child!).Text),
            sizeToHeader: false,
            firstColumn: false));
        ((Grid)columnDate.Parent!).ColumnDefinitions = GetColumnLayout();
        columnSubject.IsVisible = showCommitColumns;
        columnAuthor.IsVisible = showCommitColumns;
        columnParent.IsVisible = showCommitColumns;
    }

    private ColumnDefinitions GetColumnLayout()
    {
        bool showCommitColumns = ShowCommitsAndTags.IsChecked == true;
        ColumnDefinitions columns = new(showCommitColumns ? _commitColumns : _objectColumns);
        columns[1].Width = new GridLength(_dateColumnWidth);
        if (showCommitColumns)
        {
            columns[2].Width = new GridLength(_typeColumnWidth);
        }

        return columns;
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddHeaderTranslationItem(translation, nameof(columnDate), "Date");
        AddHeaderTranslationItem(translation, nameof(columnType), "Type");
        AddHeaderTranslationItem(translation, nameof(columnSubject), "Subject");
        AddHeaderTranslationItem(translation, nameof(columnAuthor), "Author");
        AddHeaderTranslationItem(translation, nameof(columnHash), "Hash");
        AddHeaderTranslationItem(translation, nameof(columnParent), "Parent(s) hashs");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, columnDate, nameof(columnDate), "Date");
        TranslateHeader(translation, columnType, nameof(columnType), "Type");
        TranslateHeader(translation, columnSubject, nameof(columnSubject), "Subject");
        TranslateHeader(translation, columnAuthor, nameof(columnAuthor), "Author");
        TranslateHeader(translation, columnHash, nameof(columnHash), "Hash");
        TranslateHeader(translation, columnParent, nameof(columnParent), "Parent(s) hashs");
    }

    private static void AddHeaderTranslationItem(ITranslation translation, string fieldName, string text)
        => translation.AddTranslationItem(nameof(FormVerify), fieldName, "HeaderText", text);

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormVerify), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    private void copyParentHashToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (CurrentItem is LostObject { Parent.IsZero: false } lostObject)
        {
            ClipboardUtil.TrySetText(lostObject.Parent.ToString());
        }
    }

    private void saveAsToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (CurrentItem is not { ObjectType: LostObjectType.Blob } lostObject)
        {
            return;
        }

        IGitModule module = Module;
        string fileName = _defaultFilename ?? lostObject.ObjectId + "_LOST_FOUND.txt";
        string extension = Path.GetExtension(fileName).TrimStart('.');
        List<FilePickerFileType> fileTypes = [CreateFileType(extension)];
        if (_fileTypesEquivalences.TryGetValue(extension, out string[]? equivalentTypes))
        {
            fileTypes.AddRange(equivalentTypes.Select(CreateFileType));
        }

        fileTypes.Add(FilePickerFileTypes.All);
        string? initialDirectory = Directory.Exists(module.WorkingDir) ? module.WorkingDir : null;
        string? targetPath = NativePicker.PickPath(this, new FilePickerSaveOptions
        {
            SuggestedFileName = fileName,
            DefaultExtension = extension,
            FileTypeChoices = fileTypes,
        }, initialDirectory);

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            // The object may have been pruned while the native picker was open.
            ExecutionResult available = module.GitExecutable.Execute(
                new GitArgumentBuilder("cat-file") { "-e", $"{lostObject.ObjectId}^{{blob}}" }, throwOnErrorExit: false);
            if (!available.ExitedSuccessfully)
            {
                MessageBoxes.Show(this, _lostObjectUnreadable.Text, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
                return;
            }

            ThreadHelper.JoinableTaskFactory.Run(
                () => module.SaveBlobAsAsync(targetPath, lostObject.ObjectId.ToString(), CancellationToken.None));
        }

        return;

        static FilePickerFileType CreateFileType(string type)
            => new($"{type} Files") { Patterns = [$"*.{type}"] };
    }

    protected bool ProcessKeyPreview(KeyEventArgs e)
    {
        // Check if keyboard shortcut is one provided by the contextual menu
        // Avalonia registers menu hotkeys when the context menu joins the visual tree.
        if (mnuLostObjects.IsOpen)
        {
            return false;
        }

        MenuItem? command = mnuLostObjects.Items.OfType<MenuItem>()
            .FirstOrDefault(item => item.IsEffectivelyEnabled && item.HotKey?.Matches(e) == true);
        if (command is null)
        {
            return false;
        }

        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, command));
        return true;
    }
}
