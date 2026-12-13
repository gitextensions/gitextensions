using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI;

namespace GitUI.CommandsDialogs.WorktreeDialog;

public partial class FormManageWorktree : GitExtensionsDialog
{
    private IReadOnlyList<GitWorktree>? _worktrees;
    private Font? _deletedFont;

    public bool ShouldRefreshRevisionGrid { get; private set; }

    public FormManageWorktree(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();

        Sha1.Width = DpiUtil.Scale(53);
        Worktrees.AutoGenerateColumns = false;

        Path.DataPropertyName = nameof(GitWorktree.Path);
        Type.DataPropertyName = nameof(GitWorktree.HeadType);
        Branch.DataPropertyName = nameof(GitWorktree.Branch);
        Sha1.DataPropertyName = nameof(GitWorktree.Sha1);

        Worktrees.Columns[3].DefaultCellStyle.Font = AppSettings.MonospaceFont;
        Worktrees.Columns[3].DefaultCellStyle.WrapMode = DataGridViewTriState.True;

        InitializeComplete();

        // Styled and filtered as the branch grid of the push dialog
        Worktrees.BackgroundColor = Worktrees.DefaultCellStyle.BackColor;
        DataGridViewCellStyle headerStyle = Worktrees.ColumnHeadersDefaultCellStyle;
        headerStyle.SelectionBackColor = headerStyle.BackColor;
        headerStyle.SelectionForeColor = headerStyle.ForeColor;
        txtWorktreeFilter.TextChanged += (_, _) => ShowWorktrees();
        txtWorktreeFilter.Select();

        Disposed += (_, _) => _deletedFont?.Dispose();
    }

    /// <summary>
    /// If this is not null before showing the dialog the given
    /// remote name will be preselected in the listbox.
    /// </summary>
    public string? PreselectRemoteOnLoad { get; set; }

    private GitWorktree? SelectedWorktree
        => Worktrees.SelectedRows.Count > 0 ? (GitWorktree?)Worktrees.SelectedRows[0].DataBoundItem : null;

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        Initialize();
    }

    private void Initialize()
    {
        _worktrees = Module.GetWorktrees();

        ShowWorktrees();

        buttonPruneWorktrees.Enabled = _worktrees.Skip(1).Any(w => w.IsDeleted || w.IsPrunable);
    }

    /// <summary>
    ///  Matches a literal substring of the path or the branch, ignoring case.
    /// </summary>
    private static bool MatchesFilter(GitWorktree worktree, string filter)
        => worktree.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || worktree.Branch?.Contains(filter, StringComparison.OrdinalIgnoreCase) is true;

    /// <summary>
    ///  Shows the worktrees that match the filter. Keeps the selected worktree selected while it is shown;
    ///  otherwise selects the open worktree, or else the first one shown.
    /// </summary>
    private void ShowWorktrees()
    {
        if (_worktrees is null)
        {
            return;
        }

        GitWorktree? selected = SelectedWorktree;
        string filter = txtWorktreeFilter.Text;
        Worktrees.DataSource = filter.Length == 0
            ? _worktrees
            : _worktrees.Where(worktree => MatchesFilter(worktree, filter)).ToList();

        List<DataGridViewRow> rows = [.. Worktrees.Rows.Cast<DataGridViewRow>()];
        foreach (DataGridViewRow row in rows.Where(row => WorktreeOf(row).IsDeleted))
        {
            row.DefaultCellStyle.Font = DeletedFont;
        }

        DataGridViewRow? rowToSelect = rows.FirstOrDefault(row => WorktreeOf(row) == selected)
            ?? rows.FirstOrDefault(row => IsCurrentlyOpenedWorktree(WorktreeOf(row)))
            ?? rows.FirstOrDefault();
        if (rowToSelect is not null)
        {
            Worktrees.CurrentCell = rowToSelect.Cells[0];
        }

        static GitWorktree WorktreeOf(DataGridViewRow row) => (GitWorktree)row.DataBoundItem!;
    }

    private Font DeletedFont
    {
        get
        {
            Font? font = Worktrees.DefaultCellStyle.Font;
            return _deletedFont ??= new(font?.FontFamily ?? FontFamily.GenericSansSerif, font?.Size ?? 8.25f, (font?.Style ?? FontStyle.Regular) | FontStyle.Strikeout);
        }
    }

    private void buttonPruneWorktrees_Click(object sender, EventArgs e) => PruneWorktrees();

    private void PruneWorktrees()
    {
        UICommands.StartCommandLineProcessDialog(this, command: null, "worktree prune");
        Initialize();
    }

    private void buttonDeleteSelectedWorktree_Click(object sender, EventArgs e)
    {
        if (!CanActOnSelectedWorkspace(out GitWorktree? workTree))
        {
            return;
        }

        if (UICommands.WorktreeDelete(this, workTree.Path))
        {
            Initialize();
        }
    }

    private void buttonOpenSelectedWorktree_Click(object sender, EventArgs e)
    {
        OpenSelectedWorktree();
    }

    private void WorktreesOnCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        OpenSelectedWorktree();
    }

    private void Worktrees_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            OpenSelectedWorktree();
        }
    }

    private void OpenSelectedWorktree()
    {
        if (!CanActOnSelectedWorkspace(out GitWorktree? workTree))
        {
            return;
        }

        if (UICommands.WorktreeSwitch(this, workTree.Path))
        {
            Close();
        }
    }

    private void Worktrees_SelectionChanged(object sender, EventArgs e)
    {
        buttonDeleteSelectedWorktree.Enabled = CanDeleteSelectedWorkspace();
        buttonOpenSelectedWorktree.Enabled = CanActOnSelectedWorkspace(out _);
    }

    private bool CanDeleteSelectedWorkspace()
        => CanActOnSelectedWorkspace(out GitWorktree? workTree) && workTree != _worktrees![0];

    private bool CanActOnSelectedWorkspace([NotNullWhen(true)] out GitWorktree? workTree)
    {
        workTree = null;

        if (_worktrees is null or { Count: <= 1 } || SelectedWorktree is not GitWorktree selected)
        {
            return false;
        }

        workTree = selected;

        if (workTree.IsDeleted)
        {
            return false;
        }

        return !IsCurrentlyOpenedWorktree(workTree);
    }

    private bool IsCurrentlyOpenedWorktree(GitWorktree workTree)
        => new DirectoryInfo(UICommands.Module.WorkingDir).FullName.TrimEnd('\\') == new DirectoryInfo(workTree.Path).FullName.TrimEnd('\\');

    private void buttonCreateNewWorktree_Click(object sender, EventArgs e)
    {
        string basePath = _worktrees is { Count: > 0 }
            ? _worktrees[0].Path
            : UICommands.Module.WorkingDir;

        if (UICommands.WorktreeCreate(this, basePath))
        {
            ShouldRefreshRevisionGrid = true;
            Initialize();
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormManageWorktree _form;

        public TestAccessor(FormManageWorktree form)
        {
            _form = form;
        }

        public TextBox WorktreeFilter => _form.txtWorktreeFilter;

        public Label WorktreeFilterLabel => _form.lblWorktreeFilter;

        public DataGridView Worktrees => _form.Worktrees;
    }
}
