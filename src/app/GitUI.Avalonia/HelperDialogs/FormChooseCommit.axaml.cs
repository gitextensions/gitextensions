using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.HelperDialogs;

public partial class FormChooseCommit : GitModuleForm
{
    private readonly string? _preselectCommit;
    private readonly bool _showCurrentBranchOnly;
    private readonly string? _lastRevisionToDisplayHash;

    // Native closing can dispatch a last grid selection before returning the approved revision.
    private bool _acceptingRevision;

    public FormChooseCommit()
    {
        InitializeComponent();
        InitializeStaticContent();
        InitializeComplete();
    }

    private FormChooseCommit(IGitUICommands commands)
        : base(commands)
    {
        InitializeComponent();
        InitializeStaticContent();

        revisionGrid.UICommandsSource = this;
        revisionGrid.SelectionChanged += revisionGrid_SelectionChanged;
        revisionGrid.DoubleClickRevision += revisionGrid_DoubleClickRevision;
        btnOK.Click += btnOK_Click;
        buttonGotoCommit.Click += buttonGotoCommit_Click;
        linkLabelParent.Click += linkLabelParent_LinkClicked;
        linkLabelParent2.Click += linkLabelParent_LinkClicked;

        AcceptButton = btnOK;
        InitializeComplete();
    }

    public FormChooseCommit(
        IGitUICommands commands,
        string? preselectCommit,
        bool showArtificial = false,
        bool showCurrentBranchOnly = false,
        string? lastRevisionToDisplayHash = null)
        : this(commands)
    {
        revisionGrid.MultiSelect = false;
        revisionGrid.ShowUncommittedChangesIfPossible = showArtificial;
        _preselectCommit = preselectCommit;
        _showCurrentBranchOnly = showCurrentBranchOnly;
        _lastRevisionToDisplayHash = lastRevisionToDisplayHash;
    }

    public GitRevision? SelectedRevision { get; private set; }

    protected override void OnLoad(EventArgs e)
    {
        if (TryGetUICommands(out _))
        {
            ObjectId selectedObjectId = string.IsNullOrWhiteSpace(_preselectCommit)
                ? default
                : Module.RevParse(_preselectCommit);
            string revisionFilter = _showCurrentBranchOnly ? "HEAD" : "--all";
            if (!string.IsNullOrWhiteSpace(_lastRevisionToDisplayHash))
            {
                revisionFilter += $" ...{_lastRevisionToDisplayHash}";
            }

            revisionGrid.ReloadRevisions(Module, revisionFilter, selectedObjectId);
        }

        base.OnLoad(e);
    }

    private void InitializeStaticContent()
    {
        revisionGrid.DoubleClickDoesNotOpenCommitInfo = true;
        Closed += (_, _) =>
        {
            // Native disposal can release the selection while the picker is returning.
            revisionGrid.SelectionChanged -= revisionGrid_SelectionChanged;
            ((IDisposable)revisionGrid).Dispose();
        };
        flowLayoutPanelParents.IsVisible = false;
        linkLabelParent.IsVisible = false;
        linkLabelParent2.IsVisible = false;
    }

    private void btnOK_Click(object? sender, EventArgs e)
    {
        if (revisionGrid.SelectedRevision is not GitRevision revision)
        {
            return;
        }

        AcceptRevision(revision);
    }

    private void revisionGrid_DoubleClickRevision(object? sender, DoubleClickRevisionEventArgs e)
    {
        if (e.Revision is null)
        {
            return;
        }

        AcceptRevision(e.Revision);
    }

    // The native Close route dispatches activation and selection before the result leaves this window.
    private void AcceptRevision(GitRevision revision)
    {
        if (!IsVisible || _acceptingRevision)
        {
            return;
        }

        _acceptingRevision = true;
        try
        {
            SelectedRevision = revision;
            SetDialogResultOnClose(WinFormsShims.DialogResult.OK);
            Close();
        }
        finally
        {
            _acceptingRevision = false;
            if (IsVisible)
            {
                DialogResult = WinFormsShims.DialogResult.None;
                revisionGrid_SelectionChanged(this, EventArgs.Empty);
            }
        }
    }

    private void buttonGotoCommit_Click(object? sender, EventArgs e)
    {
        revisionGrid.MenuCommands.GotoCommitExecute();
    }

    private void linkLabelParent_LinkClicked(object? sender, EventArgs e)
    {
        if (sender is not HyperlinkButton { Tag: ObjectId parentId }
            || revisionGrid.SetSelectedRevision(parentId))
        {
            return;
        }

        MessageBoxes.RevisionFilteredInGrid(this, parentId);
    }

    private void revisionGrid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_acceptingRevision)
        {
            return;
        }

        SelectedRevision = revisionGrid.SelectedRevision;
        IReadOnlyList<ObjectId>? parents = SelectedRevision?.ParentIds;
        bool hasParents = parents?.Count is > 0;
        flowLayoutPanelParents.IsVisible = hasParents;
        linkLabelParent.IsVisible = hasParents;
        linkLabelParent2.IsVisible = parents?.Count is > 1;

        if (!hasParents)
        {
            return;
        }

        linkLabelParent.Tag = parents![0];
        linkLabelParent.Content = parents[0].ToShortString();
        if (parents.Count > 1)
        {
            linkLabelParent2.Tag = parents[1];
            linkLabelParent2.Content = parents[1].ToShortString();
        }
    }
}
