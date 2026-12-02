using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using GitUI.UserControls;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public partial class FormLog : GitModuleForm
{
    private readonly CancellationTokenSequence _viewChangesSequence = new();

    // Avalonia closes the comparison before its asynchronous file view or routed events necessarily finish.
    private readonly TaskManager _viewOperations = DesignTimeTaskManager.Create();
    private bool _closed;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormLog()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    public FormLog(IGitUICommands commands)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    // The original form's Designer sets Name = "FormDiff", so its only translated string
    // ($this.Text) lives under the "FormDiff" catalog category rather than the class name.
    public override void AddTranslationItems(ITranslation translation)
        => translation.AddTranslationItem("FormDiff", "$this", "Text", Title ?? string.Empty);

    public override void TranslateItems(ITranslation translation)
    {
        string? translatedTitle = translation.TranslateItem("FormDiff", "$this", "Text", () => Title);
        if (!string.IsNullOrEmpty(translatedTitle))
        {
            Title = translatedTitle;
        }
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        diffViewer.ExtraDiffArgumentsChanged -= DiffViewerExtraDiffArgumentsChanged;
        diffViewer.TopScrollReached -= FileViewer_TopScrollReached;
        diffViewer.BottomScrollReached -= FileViewer_BottomScrollReached;
        RevisionGrid.SelectionChanged -= RevisionGridSelectionChanged;
        DiffFiles.SelectedIndexChanged -= DiffFilesSelectedIndexChanged;
        _viewChangesSequence.CancelCurrent();
        ((IDisposable)RevisionGrid).Dispose();
        DispatcherPump.Wait(async () =>
        {
            await _viewOperations.JoinPendingOperationsAsync(CancellationToken.None);
            return true;
        });
        _viewChangesSequence.Dispose();
        base.OnClosed(e);
    }

    // WinForms wired the grid load, revision selection, and file selection through the
    // Designer/Load events; Avalonia wires them once in the constructor.
    private void WireEvents()
    {
        diffViewer.ExtraDiffArgumentsChanged += DiffViewerExtraDiffArgumentsChanged;
        diffViewer.TopScrollReached += FileViewer_TopScrollReached;
        diffViewer.BottomScrollReached += FileViewer_BottomScrollReached;
        RevisionGrid.SelectionChanged += RevisionGridSelectionChanged;
        DiffFiles.SelectedIndexChanged += DiffFilesSelectedIndexChanged;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormDiffLoad(this, e);
    }

    private void FormDiffLoad(object sender, EventArgs e)
    {
        // WinForms RevisionGrid.Load() refreshes the grid with its current filter.
        RevisionGrid.ReloadRevisions(Module, selectedObjectId: RevisionGrid.SelectedId);
    }

    private void DiffFilesSelectedIndexChanged(object? sender, EventArgs e)
    {
        ViewSelectedFileDiff();
    }

    private void ViewSelectedFileDiff()
    {
        if (_closed)
        {
            return;
        }

        using (WaitCursorScope.Enter())
        {
            // FileStatusList exposes the WinForms-shaped SelectedItem (a FileStatusItem)
            // as SelectedFileStatusItem; SelectedItem returns the GitItemStatus instead.
            FileStatusItem? item = DiffFiles.SelectedFileStatusItem;
            CancellationToken token = _viewChangesSequence.Next();
            Task view = diffViewer.ViewChangesAsync(item, cancellationToken: token);
            _viewOperations.FileAndForget(view);
        }
    }

    private void RevisionGridSelectionChanged(object? sender, EventArgs e)
    {
        using (WaitCursorScope.Enter())
        {
            TaskManager.HandleExceptions(() => DiffFiles.SetDiffs(RevisionGrid.GetSelectedRevisions()), WinFormsShims.Application.OnThreadException);
        }
    }

    private void DiffViewerExtraDiffArgumentsChanged(object? sender, EventArgs e)
    {
        ViewSelectedFileDiff();
    }

    private void FileViewer_TopScrollReached(object? sender, EventArgs e)
    {
        DiffFiles.SelectPreviousVisibleItem();
        diffViewer.ScrollToBottom();
    }

    private void FileViewer_BottomScrollReached(object? sender, EventArgs e)
    {
        DiffFiles.SelectNextVisibleItem();
        diffViewer.ScrollToTop();
    }
}
