using Avalonia.Controls;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft;
using ResourceManager;
using AvaloniaCheckBox = Avalonia.Controls.CheckBox;
using ToolTip = GitUI.Compat.Components.ToolTip;

namespace GitUI.CommandsDialogs;

public partial class FormDiff : GitModuleForm
{
    private string? _firstCommitDisplayStr;
    private string? _secondCommitDisplayStr;
    private GitRevision? _firstRevision;
    private GitRevision? _secondRevision;
    private GitRevision? _mergeBase;
    private Lazy<ObjectId> _currentHead = null!;

    private readonly IGitRevisionTester _revisionTester = null!;
    private readonly IFileStatusListContextMenuController _revisionDiffContextMenuController = null!;
    private readonly IFullPathResolver _fullPathResolver = null!;
    private readonly IFindFilePredicateProvider _findFilePredicateProvider = null!;
    private readonly CancellationTokenSequence _populateDiffFilesSequence = new();
    private readonly CancellationTokenSequence _viewChangesSequence = new();
    private long _comparisonPickerRequestVersion;

    // The native lists and file viewer can still have Git work when their window is closed.
    private readonly TaskManager _comparisonOperations = DesignTimeTaskManager.Create();
    private bool _closed;

    private readonly ToolTip _toolTipControl = new();

    private readonly TranslationString _anotherBranchTooltip = new("Select another branch");
    private readonly TranslationString _anotherCommitTooltip = new("Select another commit");
    private readonly TranslationString _btnSwapTooltip = new("Swap BASE and Compare commits");
    private readonly TranslationString _ckCompareToMergeBase = new("Compare to merge &base");

    public FormDiff(
        IGitUICommands commands,
        ObjectId firstId,
        ObjectId secondId,
        string firstCommitDisplayStr, string secondCommitDisplayStr)
        : base(commands, enablePositionRestore: true)
    {
        _firstCommitDisplayStr = firstCommitDisplayStr;
        _secondCommitDisplayStr = secondCommitDisplayStr;

        InitializeComponent();

        InitializeComplete();

        _toolTipControl.SetToolTip(btnAnotherFirstBranch, _anotherBranchTooltip.Text);
        _toolTipControl.SetToolTip(btnAnotherSecondBranch, _anotherBranchTooltip.Text);
        _toolTipControl.SetToolTip(btnAnotherFirstCommit, _anotherCommitTooltip.Text);
        _toolTipControl.SetToolTip(btnAnotherSecondCommit, _anotherCommitTooltip.Text);
        _toolTipControl.SetToolTip(btnSwap, _btnSwapTooltip.Text);

        _firstRevision = new GitRevision(firstId);
        _secondRevision = new GitRevision(secondId);

        // _mergeBase is updated if first/second is changed
        // _currentHead is not updated if changed in Browse
        _currentHead = new(() => Module.GetCurrentCheckout());
        UpdateMergeBase(firstId, secondId);

        _fullPathResolver = new FullPathResolver(() => Module.WorkingDir);
        _findFilePredicateProvider = new FindFilePredicateProvider();
        _revisionTester = new GitRevisionTester(_fullPathResolver);
        _revisionDiffContextMenuController = new FileStatusListContextMenuController();

        WireEvents();
    }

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

    private void PopulateDiffFiles()
    {
        if (_closed)
        {
            return;
        }

        // Avalonia Label exposes its text through Content instead of WinForms Label.Text.
        lblFirstCommit.Content = _firstCommitDisplayStr;
        lblSecondCommit.Content = _secondCommitDisplayStr;

        // Bug in git-for-windows: Comparing working directory to any branch, fails, due to -R
        // I.e., git difftool --gui --no-prompt --dir-diff -R HEAD fails, but
        // git difftool --gui --no-prompt --dir-diff HEAD succeeds
        // Thus, we disable comparing "from" working directory.
        bool enableDifftoolDirDiff = _firstRevision?.ObjectId != ObjectId.WorkTreeId;
        btnCompareDirectoriesWithDiffTool.IsEnabled = enableDifftoolDirDiff;

        Validates.NotNull(_secondRevision);
        GitRevision[] revisions;
        if (ckCompareToMergeBase.IsChecked == true)
        {
            Validates.NotNull(_mergeBase);
            revisions = [_secondRevision, _mergeBase];
        }
        else
        {
            Validates.NotNull(_firstRevision);
            revisions = [_secondRevision, _firstRevision];
        }

        _viewChangesSequence.CancelCurrent();

        // Start on the owner dispatcher before tracking the asynchronous Git work.
        Task populate = DiffFiles.SetDiffsAsync(revisions, _currentHead.Value, _populateDiffFilesSequence.Next());
        _comparisonOperations.FileAndForget(populate);
    }

    private void ShowSelectedFileDiff()
    {
        if (_closed)
        {
            return;
        }

        Task view = DiffText.ViewChangesAsync(DiffFiles.SelectedFileStatusItem,
            cancellationToken: _viewChangesSequence.Next());
        _comparisonOperations.FileAndForget(view);
    }

    private void btnSwap_Click(object sender, EventArgs e)
    {
        _comparisonPickerRequestVersion++;
        (_secondRevision, _firstRevision) = (_firstRevision, _secondRevision);
        (_secondCommitDisplayStr, _firstCommitDisplayStr) = (_firstCommitDisplayStr, _secondCommitDisplayStr);
        PopulateDiffFiles();
    }

    private void ckCompareToMergeBase_CheckedChanged(object sender, EventArgs e)
    {
        if (TryGetUICommands(out _))
        {
            PopulateDiffFiles();
        }
    }

    private void btnCompareDirectoriesWithDiffTool_Clicked(object sender, EventArgs e)
    {
        GitRevision? firstRevision = ckCompareToMergeBase.IsChecked == true ? _mergeBase : _firstRevision;
        Validates.NotNull(firstRevision);
        Validates.NotNull(_secondRevision);
        Module.OpenWithDifftoolDirDiff(firstRevision.Guid, _secondRevision.Guid, customTool: null);
    }

    private void btnPickAnotherFirstBranch_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_firstRevision);
        PickAnotherBranch(_firstRevision, ref _firstCommitDisplayStr, ref _firstRevision);
    }

    private void btnAnotherFirstCommit_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_firstRevision);
        PickAnotherCommit(_firstRevision, ref _firstCommitDisplayStr, ref _firstRevision);
    }

    private void btnAnotherSecondBranch_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_secondRevision);
        PickAnotherBranch(_secondRevision, ref _secondCommitDisplayStr, ref _secondRevision);
    }

    private void btnAnotherSecondCommit_Click(object sender, EventArgs e)
    {
        Validates.NotNull(_secondRevision);
        PickAnotherCommit(_secondRevision, ref _secondCommitDisplayStr, ref _secondRevision);
    }

    private ContextMenuDiffToolInfo GetContextMenuDiffToolInfo()
    {
        List<ObjectId> parentIds = [.. DiffFiles.SelectedItems.FirstIds()];
        bool firstIsParent = _revisionTester.AllFirstAreParentsToSelected(parentIds, _secondRevision);
        bool localExists = _revisionTester.AnyLocalFileExists(DiffFiles.SelectedItems.Select(i => i.Item));

        bool allAreNew = DiffFiles.SelectedItems.All(i => i.Item.IsNew);
        bool allAreDeleted = DiffFiles.SelectedItems.All(i => i.Item.IsDeleted);

        return new ContextMenuDiffToolInfo(
            _secondRevision,
            parentIds,
            allAreNew: allAreNew,
            allAreDeleted: allAreDeleted,
            firstIsParent: firstIsParent,
            localExists: localExists);
    }

    private void PickAnotherBranch(GitRevision preSelectCommit, ref string? displayStr, ref GitRevision? revision)
    {
        // The native chooser can return after the comparison sides are swapped or disposed.
        long request = ++_comparisonPickerRequestVersion;
        IGitUICommands commands = UICommands;
        using FormCompareToBranch form = new(commands, preSelectCommit.ObjectId);
        if (form.ShowDialog(this) == DialogResult.OK && request == _comparisonPickerRequestVersion
            && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current))
        {
            ObjectId objectId = form.BranchCommit;
            if (objectId.IsZero)
            {
                MessageBoxes.CannotFindGitRevision(this);
                return;
            }

            displayStr = form.BranchName;
            revision = new GitRevision(objectId);
            RefreshComparison();
        }
    }

    private void PickAnotherCommit(GitRevision preSelect, ref string? displayStr, ref GitRevision? revision)
    {
        // The native chooser can return after the comparison sides are swapped or disposed.
        long request = ++_comparisonPickerRequestVersion;
        IGitUICommands commands = UICommands;
        using FormChooseCommit form = new(commands, preselectCommit: preSelect.Guid, showArtificial: true);
        if (form.ShowDialog(this) == DialogResult.OK && request == _comparisonPickerRequestVersion
            && form.SelectedRevision is GitRevision selected
            && TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(commands, current))
        {
            revision = selected;
            displayStr = selected.Subject;
            RefreshComparison();
        }
    }

    private void RefreshComparison()
    {
        UpdateMergeBase(_firstRevision?.ObjectId ?? default, _secondRevision?.ObjectId ?? default);
        if (_mergeBase is null && ckCompareToMergeBase.IsChecked == true)
        {
            // The native checked-change handler now refreshes the ordinary comparison.
            ckCompareToMergeBase.IsChecked = false;
            return;
        }

        PopulateDiffFiles();
    }

    private void UpdateMergeBase(ObjectId firstId, ObjectId secondId)
    {
        ObjectId firstMergeId = firstId.IsArtificial ? _currentHead.Value : firstId;
        ObjectId secondMergeId = secondId.IsArtificial ? _currentHead.Value : secondId;
        if (firstMergeId.IsZero || secondMergeId.IsZero || firstMergeId == secondMergeId)
        {
            _mergeBase = null;
        }
        else
        {
            ObjectId mergeBase = Module.GetMergeBase(firstMergeId, secondMergeId);
            _mergeBase = mergeBase.IsZero ? null : new GitRevision(mergeBase);
        }

        ckCompareToMergeBase.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(
            $"{_ckCompareToMergeBase} ({_mergeBase?.ObjectId.ToShortString()})");
        ckCompareToMergeBase.IsEnabled = _mergeBase is not null;
    }

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormDiff()
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _comparisonPickerRequestVersion++;
        _populateDiffFilesSequence.CancelCurrent();
        _viewChangesSequence.CancelCurrent();
        DispatcherPump.Wait(async () =>
        {
            await _comparisonOperations.JoinPendingOperationsAsync(CancellationToken.None);
            return true;
        });
        _populateDiffFilesSequence.Dispose();
        _viewChangesSequence.Dispose();
        base.OnClosed(e);
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        if (TryGetUICommands(out _))
        {
            PopulateDiffFiles();
        }
    }

    private void WireEvents()
    {
        firstCommitPanel.SizeChanged += (_, _) => UpdateCommitLabelAlignment(firstCommitPanel, lblFirstCommit);
        lblFirstCommit.SizeChanged += (_, _) => UpdateCommitLabelAlignment(firstCommitPanel, lblFirstCommit);
        secondCommitPanel.SizeChanged += (_, _) => UpdateCommitLabelAlignment(secondCommitPanel, lblSecondCommit);
        lblSecondCommit.SizeChanged += (_, _) => UpdateCommitLabelAlignment(secondCommitPanel, lblSecondCommit);
        DiffFiles.SelectedIndexChanged += delegate { ShowSelectedFileDiff(); };
        DiffText.ExtraDiffArgumentsChanged += delegate { ShowSelectedFileDiff(); };
        DiffText.TopScrollReached += FileViewer_TopScrollReached;
        DiffText.BottomScrollReached += FileViewer_BottomScrollReached;
        btnSwap.Click += btnSwap_Click;
        ckCompareToMergeBase.IsCheckedChanged += ckCompareToMergeBase_CheckedChanged;
        btnCompareDirectoriesWithDiffTool.Click += btnCompareDirectoriesWithDiffTool_Clicked;
        btnAnotherFirstBranch.Click += btnPickAnotherFirstBranch_Click;
        btnAnotherFirstCommit.Click += btnAnotherFirstCommit_Click;
        btnAnotherSecondBranch.Click += btnAnotherSecondBranch_Click;
        btnAnotherSecondCommit.Click += btnAnotherSecondCommit_Click;

        return;

        static void UpdateCommitLabelAlignment(StackPanel panel, Label label)
        {
            if (panel.Bounds.Height <= 0 || label.Bounds.Height <= 0)
            {
                return;
            }

            // WinForms FlowLayoutPanel centers Anchor.Left with integer rectangle division, not half-DIP alignment.
            double top = Math.Truncate((panel.Bounds.Height - label.Bounds.Height) / 2);
            if (label.Margin.Top != top)
            {
                // Only size changes enter this adapter; changing the top inset cannot retrigger a size-change loop.
                label.Margin = new Avalonia.Thickness(label.Margin.Left, top, label.Margin.Right, label.Margin.Bottom);
            }
        }
    }

    // parity-scaffolding: Exposes the original named fields to focused tests and paired capture seeding.
    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(FormDiff form)
    {
        public ObjectId? FirstId => form._firstRevision?.ObjectId;
        public ObjectId? SecondId => form._secondRevision?.ObjectId;
    }
}
