using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI;
using GitUI.Compat;
using GitUIPluginInterfaces;

namespace GitUI.UserControls;

public partial class CommitDiff : GitModuleControl
{
    private readonly CancellationTokenSequence _viewChangesSequence = new();
    private string _text = string.Empty;

    // Native disposal must release the selected file read before its view is torn down.
    private readonly TaskManager _viewOperations = DesignTimeTaskManager.Create();
    private bool _closing;

    /// <summary>
    /// Raised when the Escape key is pressed (and only when no selection exists, as the default behaviour of escape is to clear the selection).
    /// </summary>
    public event Action? EscapePressed
    {
        // Direct subscription lets the editor route unclaimed plain Escape to the Avalonia owner.
        add => DiffText.EscapePressed += value;
        remove => DiffText.EscapePressed -= value;
    }

    /// <summary>
    /// Raised when the descriptive dialog text changes.
    /// </summary>
    public event EventHandler? TextChanged;

    public CommitDiff()
    {
        InitializeComponent();
        InitializeComplete();

        DiffText.ExtraDiffArgumentsChanged += DiffText_ExtraDiffArgumentsChanged;
        DiffText.TopScrollReached += FileViewer_TopScrollReached;
        DiffText.BottomScrollReached += FileViewer_BottomScrollReached;
        DiffFiles.SelectedIndexChanged += DiffFiles_SelectedIndexChanged;
        DiffFiles.Focus();
        DiffFiles.ClearDiffs();
        DetachedFromLogicalTree += (_, _) =>
        {
            if (!_closing)
            {
                _viewChangesSequence.CancelCurrent();
            }
        };
    }

    /// <summary>
    /// Gets the descriptive dialog text (named like the WinForms property).
    /// </summary>
    public string Text
    {
        get => _text;
        private set
        {
            if (_text == value)
            {
                return;
            }

            _text = value;
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal FileStatusList FileStatusList => DiffFiles;

    internal Editor.FileViewer FileViewer => DiffText;

    internal CommitInfo.CommitInfo CommitInformation => commitInfo;

    private void FileViewer_TopScrollReached(object? sender, EventArgs e)
    {
        DiffFiles.SelectPreviousVisibleItem();
        DiffText.ScrollToBottom();
    }

    private void FileViewer_BottomScrollReached(object? sender, EventArgs e)
    {
        DiffFiles.SelectNextVisibleItem();
        DiffText.ScrollToTop();
    }

    public void SetRevision(ObjectId objectId, string? fileToSelect)
    {
        if (_closing)
        {
            return;
        }

        // We cannot use the GitRevision from revision grid. When a filtered commit list
        // is shown (file history/normal filter) the parent guids are not the 'real' parents,
        // but the parents in the filtered list.
        GitRevision? revision = Module.GetRevision(objectId);

        if (revision is not null)
        {
            DiffFiles.SetDiffs([revision]);
            if (fileToSelect is not null)
            {
                FileStatusItem? itemToSelect = DiffFiles.AllItems.FirstOrDefault(i => i.Item.Name == fileToSelect);
                if (itemToSelect is not null)
                {
                    DiffFiles.SelectedGitItem = itemToSelect.Item;
                }
            }

            commitInfo.Revision = revision;

            Text = "Diff - " + revision.ObjectId.ToShortString() + " - " + revision.AuthorDate + " - " + revision.Author + " - " + Module.WorkingDir;
        }
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closing)
        {
            _closing = true;
            DiffFiles.SelectedIndexChanged -= DiffFiles_SelectedIndexChanged;
            DiffText.ExtraDiffArgumentsChanged -= DiffText_ExtraDiffArgumentsChanged;
            DiffText.TopScrollReached -= FileViewer_TopScrollReached;
            DiffText.BottomScrollReached -= FileViewer_BottomScrollReached;
            _viewChangesSequence.CancelCurrent();
            DispatcherPump.Wait(async () =>
            {
                await _viewOperations.JoinPendingOperationsAsync(CancellationToken.None);
                return true;
            });
            _viewChangesSequence.Dispose();
        }

        base.Dispose(disposing);
    }

    private void DiffFiles_SelectedIndexChanged(object? sender, EventArgs e)
    {
        ViewSelectedDiff();
    }

    private void DiffText_ExtraDiffArgumentsChanged(object? sender, EventArgs e)
    {
        ViewSelectedDiff();
    }

    private void ViewSelectedDiff()
    {
        if (_closing)
        {
            return;
        }

        // Snapshot and start the owned view while its current selection is on the dispatcher.
        Task view = DiffText.ViewChangesAsync(DiffFiles.SelectedFileStatusItem, cancellationToken: _viewChangesSequence.Next());
        _viewOperations.FileAndForget(view);
    }
}
