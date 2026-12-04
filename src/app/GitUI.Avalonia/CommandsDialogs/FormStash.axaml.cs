using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Selection;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI;
using GitUI.Compat;
using GitUI.Compat.WinFormsControls;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using ResourceManager;
using ToolTip = GitUI.Compat.Components.ToolTip;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormStash : GitModuleForm
{
#pragma warning disable SX1309 // Preserve the source Designer component name.
    private readonly ToolTip toolTip = new();
#pragma warning restore SX1309

    private readonly TranslationString _currentWorkingDirChanges = new("Current working directory changes");
    private readonly TranslationString _noStashes = new("There are no stashes.");

    private readonly CancellationTokenSequence _viewChangesSequence = new();
    private readonly AsyncLoader _asyncLoader = new();
    private Dictionary<GitStash, ObjectId> _stashObjectIds = [];
    private int _lastSelectedStashIndex = -1;
    private ObjectId _initialStashId;

    // Keep an explicitly requested ordinal separate from the selection left by a drop.
    private int? _initialStashIndex;

    public bool ManageStashes { get; set; }
    private GitStash? _currentWorkingDirStashItem;

    public FormStash()
    {
        InitializeComponent();
        CompleteTheInitialization();
    }

    public FormStash(IGitUICommands commands, string? initialStash = null)
        : base(commands, true)
    {
        InitializeComponent();

        Stashed.UICommandsSource = this;
        View.UICommandsSource = this;
        Stashed.SelectionMode = SelectionMode.Multiple;
        Stashes.ItemTemplate = new FuncDataTemplate<GitStash>(
            (stash, _) => new TextBlock { Text = stash?.Summary ?? string.Empty },
            supportsRecycling: false);
        Stashed.Bind(refreshArtificial: () => RefreshAll());
        Stashed.BindContextMenu(View.CherryPickAllChanges, () => View.SupportLinePatching);
        Stashed.SelectedIndexChanged += StashedSelectedIndexChanged;
        View.ExtraDiffArgumentsChanged += delegate { StashedSelectedIndexChanged(this, EventArgs.Empty); };
        View.TopScrollReached += FileViewer_TopScrollReached;
        View.BottomScrollReached += FileViewer_BottomScrollReached;

        View.EscapePressed += () => DialogResult = WinFormsShims.DialogResult.Cancel;
        View.AddHandler(KeyUpEvent, View_KeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
        Stashes.SelectionChanged += StashesSelectedIndexChanged;
        Stashes.DropDownOpened += Stashes_DropDown;
        Stash.Click += StashClick;
        StashSelectedFiles.Click += StashSelectedFiles_Click;
        Clear.Click += ClearClick;
        Apply.Click += ApplyClick;

        if (initialStash is not null && !ObjectId.TryParse(initialStash, out _initialStashId))
        {
            string initialIndex = initialStash.SubstringAfter('{').SubstringUntil('}');
            if (int.TryParse(initialIndex, out int result) && result >= 0)
            {
                _initialStashIndex = result;
            }
        }

        CompleteTheInitialization();
    }

    private void CompleteTheInitialization()
    {
        HotkeysEnabled = true;
        toolTip.SetToolTip(StashSelectedFiles, "Stash changes for the selected files, then revert them to the original state");
        toolTip.SetToolTip(Stash, "Save local changes to a new stash, then revert local changes");
        toolTip.SetToolTip(chkIncludeUntrackedFiles, "All untracked files are also stashed and then cleaned");
        toolTip.SetToolTip(StashKeepIndex, "All changes already added to the index are left intact");
        toolTip.SetToolTip(Apply, "Apply the selected stash on top of the current working directory state");
        toolTip.SetToolTip(Clear, "Remove the selected stash from the list");
        toolStrip1.SizeChanged += FormStash_Resize;
        splitContainer1.Children.OfType<GridSplitter>().Single().DragCompleted += splitContainer1_SplitterMoved;
        InitializeComplete();
        SetMinimumStashPanelWidth();
    }

    private void SetMinimumStashPanelWidth()
    {
        // The buttons and the check boxes above them have to fit even when the Windows accessibility
        // text size enlarges the system font without changing the DPI, which DpiUtil cannot see.
        // Keep the source width as a lower bound, so that the layout tuned for high DPI is preserved.
        // Avalonia's equal star columns need each child's intrinsic width, not the old arranged client width.
        double preferredWidth = 0;
        foreach (Control child in tableLayoutPanel1.Children.Where(child => child.IsVisible))
        {
            child.Measure(Avalonia.Size.Infinity);
            int columnSpan = Math.Min(Grid.GetColumnSpan(child), tableLayoutPanel1.ColumnDefinitions.Count);
            preferredWidth = Math.Max(preferredWidth, child.DesiredSize.Width * tableLayoutPanel1.ColumnDefinitions.Count / columnSpan);
        }

        splitContainer1.ColumnDefinitions[0].Width = new GridLength(Math.Max(280, Math.Ceiling(preferredWidth)));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            if (Stashes.IsDropDownOpen)
            {
                Stashes.IsDropDownOpen = false;
            }
            else if (this.FindFocusedControl() is TextBox { SelectionStart: var start, SelectionEnd: var end } textBox
                     && start != end)
            {
                textBox.SelectionEnd = textBox.SelectionStart;
            }
            else
            {
                DialogResult = WinFormsShims.DialogResult.Cancel;
            }

            // do not let the modal form react itself on this preview of the Escape key press
            e.Handled = true;
        }

        if (!e.Handled)
        {
            base.OnKeyDown(e);
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // do not let the modal form react itself on this preview of the Escape key press
            e.Handled = true;
        }

        if (!e.Handled)
        {
            base.OnKeyUp(e);
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        FormStashFormClosing(this, e);
        base.OnClosing(e);
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        // Detaching the native selector can raise a selection change during close.
        Stashes.SelectionChanged -= StashesSelectedIndexChanged;
        _asyncLoader.Dispose();
        _viewChangesSequence.Dispose();

        base.OnClosed(e);
    }

    private void FormStashFormClosing(object sender, WindowClosingEventArgs e)
    {
        AppSettings.StashKeepIndex.Value = StashKeepIndex.IsChecked == true;
        AppSettings.IncludeUntrackedFilesInManualStash.Value = chkIncludeUntrackedFiles.IsChecked == true;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        SetMinimumStashPanelWidth();
        FormStashLoad(this, e);
    }

    private void FormStashLoad(object sender, EventArgs e)
    {
        StashKeepIndex.IsChecked = AppSettings.StashKeepIndex;
        chkIncludeUntrackedFiles.IsChecked = AppSettings.IncludeUntrackedFilesInManualStash;
        LoadHotkeys(HotkeySettingsName);
        ResizeStashesWidth();
    }

    private void Initialize()
    {
        // Capture the displayed stash objects before their reflog selectors can move.
        List<(GitStash Stash, ObjectId Id)> stashes = StashSelection.Read(Module);
        _stashObjectIds = stashes.ToDictionary(stash => stash.Stash, stash => stash.Id);
        List<GitStash> stashedItems = [.. stashes.Select(stash => stash.Stash)];

        _currentWorkingDirStashItem = new GitStash(-1, _currentWorkingDirChanges.Text);
        stashedItems.Insert(0, _currentWorkingDirStashItem);

        StashMessage.Text = string.Empty;
        Stashes.SelectedItem = null;
        Stashes.ItemsSource = stashedItems;

        if (!_initialStashId.IsZero)
        {
            // The tree supplies the Git object because its displayed reflog ordinal can move.
            int index = stashes.FindIndex(item => item.Id == _initialStashId) + 1;
            _initialStashId = default;
            ManageStashes = false;
            Stashes.SelectedIndex = index;
        }
        else if (_initialStashIndex is int initialIndex)
        {
            // An ordinal that no longer exists leaves the worktree selected.
            _initialStashIndex = null;
            ManageStashes = false;
            Stashes.SelectedIndex = stashes.FindIndex(item => item.Stash.Index == initialIndex) + 1;
        }
        else if (_lastSelectedStashIndex > 0)
        {
            // Last operation was a drop, select next index
            Stashes.SelectedIndex = Math.Min(_lastSelectedStashIndex, stashedItems.Count - 1);
            _lastSelectedStashIndex = -1;
        }
        else if (ManageStashes && stashedItems.Count > 1)
        {
            // more than just the default ("Current working directory changes")
            // -> auto-select first non-default
            Stashes.SelectedIndex = 1;

            // First load done, show worktree on next refresh
            ManageStashes = false;
        }
        else if (stashedItems.Count > 0)
        {
            // (no stashes) -> select default ("Current working directory changes")
            Stashes.SelectedIndex = 0;
        }
    }

    private void InitializeSoft()
    {
        GitStash? gitStash = Stashes.SelectedItem as GitStash;

        Stashed.ClearDiffs();
        View.ViewPatch(null);
        Loading.IsVisible = true;
        Stashes.IsEnabled = false;
        StashMessage.IsReadOnly = true;
        if (gitStash is not null && gitStash == _currentWorkingDirStashItem)
        {
            StashMessage.IsReadOnly = false;
            _ = _asyncLoader.LoadAsync(() => Module.GetAllChangedFiles(), LoadGitItemStatuses);

            // disallow Drop  (of current working directory)
            Clear.IsEnabled = false;

            // disallow Apply (of current working directory)
            Apply.IsEnabled = false;
        }
        else if (gitStash is not null && _stashObjectIds.TryGetValue(gitStash, out ObjectId stashId))
        {
            _ = _asyncLoader.LoadAsync(() => Module.GetStashDiffFiles(stashId.ToString()), LoadGitItemStatuses);

            // allow Drop
            Clear.IsEnabled = true;

            // allow Apply
            Apply.IsEnabled = true;
        }
        else
        {
            // Native collection replacement can leave the selector empty while a load is in flight.
            _asyncLoader.Cancel();
            Loading.IsVisible = false;
            Stashes.IsEnabled = true;
            Clear.IsEnabled = false;
            Apply.IsEnabled = false;
        }
    }

    private void FileViewer_TopScrollReached(object? sender, EventArgs e)
    {
        Stashed.SelectPreviousVisibleItem();
        View.ScrollToBottom();
    }

    private void FileViewer_BottomScrollReached(object? sender, EventArgs e)
    {
        Stashed.SelectNextVisibleItem();
        View.ScrollToTop();
    }

    public static readonly string HotkeySettingsName = "Stash";

    internal enum Command
    {
        NextStash = 0,
        PreviousStash = 1,
        Refresh = 2
    }

    private bool ChangeSelectedStash(bool next = true)
    {
        // Move in list similar to RevGrid, so newest is first in list
        int index = Stashes.SelectedIndex + (next ? -1 : 1);

        if (index >= Stashes.ItemCount || index < 0)
        {
            return false;
        }

        Stashes.SelectedIndex = index;
        return true;
    }

    protected override bool ExecuteCommand(int cmd)
    {
        switch ((Command)cmd)
        {
            case Command.NextStash: return ChangeSelectedStash(next: true);
            case Command.PreviousStash: return ChangeSelectedStash(next: false);
            case Command.Refresh: RefreshAll(); return true;
            default: return base.ExecuteCommand(cmd);
        }
    }

    private void LoadGitItemStatuses(IReadOnlyList<GitItemStatus> gitItemStatuses)
    {
        GitStash gitStash = (GitStash)Stashes.SelectedItem!;
        if (gitStash == _currentWorkingDirStashItem)
        {
            // FileStatusList has no interface for both worktree<-index, index<-HEAD at the same time
            // Must be handled when displaying
            ObjectId headId = Module.RevParse("HEAD");
            GitRevision workTreeRev = new(ObjectId.WorkTreeId)
            {
                ParentIds = [ObjectId.IndexId]
            };
            if (headId.IsZero)
            {
                // Likely a detached head
                Stashed.SetDiffs(null, workTreeRev, gitItemStatuses);
            }
            else
            {
                GitRevision headRev = new(headId);
                GitRevision indexRev = new(ObjectId.IndexId)
                {
                    ParentIds = [headId]
                };
                List<GitItemStatus> indexItems = [.. gitItemStatuses.Where(item => item.Staged == StagedStatus.Index)];
                List<GitItemStatus> workTreeItems = [.. gitItemStatuses.Where(item => item.Staged != StagedStatus.Index)];
                Stashed.SetStashDiffs(
                    headRev,
                    indexRev,
                    ResourceManager.TranslatedStrings.Index,
                    indexItems,
                    workTreeRev,
                    ResourceManager.TranslatedStrings.Workspace,
                    workTreeItems);
            }
        }
        else
        {
            ObjectId selectedId = _stashObjectIds.GetValueOrDefault(gitStash);
            ObjectId firstId = Module.RevParse($"{selectedId}^");
            GitRevision? firstRev = firstId.IsZero ? null : new GitRevision(firstId);

            if (selectedId.IsZero)
            {
                throw new InvalidOperationException("selectedId must not be zero");
            }

            GitRevision secondRev = new(selectedId);
            if (!firstId.IsZero)
            {
                secondRev.ParentIds = [firstId];
            }

            Stashed.SetDiffs(firstRev, secondRev, gitItemStatuses);
        }

        Loading.IsVisible = false;
        Stashes.IsEnabled = true;
    }

    private void ResizeStashesWidth()
    {
        const int spacingBetweenLabelAndComboBox = 5;
        if (toolStrip1.Bounds.Width > 0)
        {
            Stashes.Width = Math.Max(0, toolStrip1.Bounds.Width - spacingBetweenLabelAndComboBox - showToolStripLabel.Bounds.Width);
        }
    }

    private void StashedSelectedIndexChanged(object? sender, EventArgs e)
    {
        CancellationToken cancellationToken = _viewChangesSequence.Next();
        this.InvokeAndForget(
            () => View.ViewChangesAsync(Stashed.SelectedFileStatusItem, cancellationToken),
            cancellationToken: cancellationToken);
        EnablePartialStash();
    }

    private void StashClick(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            string message = !string.IsNullOrWhiteSpace(StashMessage.Text)
                ? " " + StashMessage.Text.Trim()
                : string.Empty;
            UICommands.StashSave(
                this,
                chkIncludeUntrackedFiles.IsChecked == true,
                StashKeepIndex.IsChecked == true,
                message);
            Initialize();
        }
    }

    private void StashSelectedFiles_Click(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            string message = !string.IsNullOrWhiteSpace(StashMessage.Text)
                ? " " + StashMessage.Text.Trim()
                : string.Empty;
            UICommands.StashSave(
                this,
                chkIncludeUntrackedFiles.IsChecked == true,
                StashKeepIndex.IsChecked == true,
                message,
                Stashed.SelectedItems.Select(item => item.Item.Name).ToList());
            Initialize();
        }
    }

    private void ClearClick(object? sender, EventArgs e)
    {
        if (Stashes.SelectedItem is not GitStash stash || !_stashObjectIds.TryGetValue(stash, out ObjectId stashId))
        {
            return;
        }

        string stashName = GetStashName();
        int selectedIndex = Stashes.SelectedIndex;
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        using (WaitCursorScope.Enter())
        {
            if (MessageBoxes.ConfirmSuppressible(this, TranslatedStrings.AreYouSure, TranslatedStrings.StashDropConfirmTitle, AppSettings.DontConfirmStashDrop, heading: TranslatedStrings.CannotBeUndone, icon: TaskDialogIcon.Information))
            {
                if (!IsVisible || !HasRepositoryContext(commands, module))
                {
                    return;
                }

                if (StashSelection.IsCurrent(module, stashName, stashId))
                {
                    _lastSelectedStashIndex = selectedIndex;
                    commands.StashDrop(this, stashName);
                }

                if (IsVisible && HasRepositoryContext(commands, module))
                {
                    Initialize();
                }
            }
        }
    }

    private string GetStashName() => ((GitStash)Stashes.SelectedItem!).Name;

    private void ApplyClick(object? sender, EventArgs e)
    {
        if (Stashes.SelectedItem is GitStash stash && _stashObjectIds.TryGetValue(stash, out ObjectId stashId))
        {
            UICommands.StashApply(this, stashId.ToString());
            Initialize();
        }
    }

    private void StashesSelectedIndexChanged(object? sender, EventArgs e)
    {
        EnablePartialStash();

        using (WaitCursorScope.Enter())
        {
            InitializeSoft();

            if (Stashes.SelectedItem is GitStash gitStash)
            {
                StashMessage.Text = gitStash != _currentWorkingDirStashItem
                    ? gitStash.Message
                    : string.Empty;
            }

            if (Stashes.ItemCount == 1)
            {
                StashMessage.Text = _noStashes.Text;
            }
        }
    }

    private void EnablePartialStash()
    {
        StashSelectedFiles.IsEnabled = Stashes.SelectedIndex == 0 && Stashed.SelectedItems.Any();
    }

    private void Stashes_DropDown(object sender, EventArgs e)
    {
        int preferredWidth = Stashes.Items.Cast<GitStash>()
            .Select(stash => (int)WinFormsGraphicsTextMeasurer.MeasureSize(Stashes, stash.Summary).Width)
            .DefaultIfEmpty(0).Max();
        int minWidth = (int)Stashes.Bounds.Width;
        int maxWidth = (int)(splitContainer1.Bounds.Width - (2 * showToolStripLabel.Bounds.Width));
        Stashes.DropDownWidth = Math.Min(Math.Max(preferredWidth, minWidth), maxWidth);

        // Avalonia realizes the popup scrollbar after opening the native template.
        Dispatcher.UIThread.Post(() =>
        {
            if (Stashes.IsDropDownOpen)
            {
                Popup? popup = Stashes.GetTemplateDescendants().OfType<Popup>().FirstOrDefault();
                int scrollBarWidth = (int)(popup?.Child?.GetVisualDescendants().OfType<ScrollBar>()
                    .Where(scrollBar => scrollBar.Orientation == Orientation.Vertical && scrollBar.IsVisible)
                    .Select(scrollBar => scrollBar.Bounds.Width).DefaultIfEmpty(0).Max() ?? 0);
                Stashes.DropDownWidth = Math.Min(Math.Max(preferredWidth + scrollBarWidth, minWidth), maxWidth);
            }
        }, DispatcherPriority.Loaded);
    }

    private void RefreshAll(bool force = false)
    {
        if (!force && Stashes.SelectedIndex != 0)
        {
            // Worktree not select, not relevant
            return;
        }

        using (WaitCursorScope.Enter())
        {
            Initialize();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FormStashShown(this, e);
    }

    private void FormStashShown(object sender, EventArgs e)
    {
        // shown when form is first displayed
        RefreshAll(force: true);
    }

    private void splitContainer1_SplitterMoved(object sender, VectorEventArgs e)
    {
        ResizeStashesWidth();
    }

    private void FormStash_Resize(object sender, EventArgs e)
    {
        ResizeStashesWidth();
    }

    private void View_KeyUp(object sender, KeyEventArgs e)
    {
        // Close Stash form with escape button while pointer focus is in FileViewer(diff view)
        if (e.Key == Key.Escape)
        {
            if (Modal && DialogResult == WinFormsShims.DialogResult.None)
            {
                // Avalonia Close does not supply the default WinForms modal result.
                SetDialogResultOnClose(WinFormsShims.DialogResult.Cancel);
            }

            Close();
            e.Handled = true;
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(FormStash form)
    {
        public TableLayoutPanel ButtonsAndOptions => form.tableLayoutPanel1;
        public Button StashAll => form.Stash;
        public Button StashSelected => form.StashSelectedFiles;
        public Button Drop => form.Clear;
        public Button ApplySelected => form.Apply;
    }
}
