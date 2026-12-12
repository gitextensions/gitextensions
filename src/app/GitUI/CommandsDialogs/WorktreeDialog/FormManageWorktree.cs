using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitExtUtils.GitUI;
using ResourceManager;
using ResourceManager.Hotkey;

namespace GitUI.CommandsDialogs.WorktreeDialog;

public partial class FormManageWorktree : GitExtensionsDialog
{
    private readonly QuickSearchProvider _quickSearchProvider;
    private readonly Keys _nextQuickSearchKeys;
    private readonly Keys _previousQuickSearchKeys;
    private IReadOnlyList<GitWorktree>? _worktrees;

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
        Worktrees.Select();

        // Quick search as in the revision grid, with its keys for the next and previous match
        _quickSearchProvider = new QuickSearchProvider(Worktrees, WorktreeMatches, currentCellColumnIndex: 0);
        Worktrees.KeyPress += (_, e) => _quickSearchProvider.OnKeyPress(e);
        HotkeysEnabled = true;
        IReadOnlyList<HotkeyCommand> revisionGridHotkeys = GetHotkeys(RevisionGridControl.HotkeySettingsName);
        _nextQuickSearchKeys = revisionGridHotkeys.GetShortcutKey(RevisionGridControl.Command.NextQuickSearch);
        _previousQuickSearchKeys = revisionGridHotkeys.GetShortcutKey(RevisionGridControl.Command.PrevQuickSearch);

        InitializeComplete();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Worktrees.Focused)
        {
            if (keyData == Keys.Escape && _quickSearchProvider.Cancel())
            {
                return true;
            }

            if (keyData == _nextQuickSearchKeys || keyData == _previousQuickSearchKeys)
            {
                _quickSearchProvider.NextResult(down: keyData == _nextQuickSearchKeys);
                return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool WorktreeMatches(int index, string searchString)
    {
        if (_worktrees is null || string.IsNullOrWhiteSpace(searchString))
        {
            return false;
        }

        GitWorktree worktree = _worktrees[index];
        return worktree.Path.Contains(searchString, StringComparison.OrdinalIgnoreCase)
            || worktree.Branch?.Contains(searchString, StringComparison.OrdinalIgnoreCase) is true;
    }

    /// <summary>
    /// If this is not null before showing the dialog the given
    /// remote name will be preselected in the listbox.
    /// </summary>
    public string? PreselectRemoteOnLoad { get; set; }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        Initialize();
    }

    private void Initialize()
    {
        _worktrees = Module.GetWorktrees();

        Worktrees.DataSource = _worktrees;

        Font? font = Worktrees.DefaultCellStyle.Font;
        Font deletedFont = new(font?.FontFamily ?? FontFamily.GenericSansSerif, font?.Size ?? 8.25f, (font?.Style ?? FontStyle.Regular) | FontStyle.Strikeout);

        for (int i = 0; i < Worktrees.Rows.Count; i++)
        {
            if (_worktrees[i].IsDeleted)
            {
                Worktrees.Rows[i].DefaultCellStyle.Font = deletedFont;
            }
        }

        buttonPruneWorktrees.Enabled = _worktrees.Skip(1).Any(w => w.IsDeleted || w.IsPrunable);

        SelectCurrentlyOpenedWorktree();
    }

    private void SelectCurrentlyOpenedWorktree()
    {
        for (int i = 0; i < Worktrees.Rows.Count; i++)
        {
            if (IsCurrentlyOpenedWorktree(_worktrees![i]))
            {
                Worktrees.CurrentCell = Worktrees.Rows[i].Cells[0];
                return;
            }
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
        => CanActOnSelectedWorkspace(out _) && Worktrees.SelectedRows[0].Index != 0;

    private bool CanActOnSelectedWorkspace([NotNullWhen(true)] out GitWorktree? workTree)
    {
        workTree = null;

        if (_worktrees is null or { Count: <= 1 } || Worktrees.SelectedRows.Count == 0)
        {
            return false;
        }

        workTree = _worktrees[Worktrees.SelectedRows[0].Index];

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

        public void TypeInWorktreeList(string text)
        {
            foreach (char keyChar in text)
            {
                _form._quickSearchProvider.OnKeyPress(new KeyPressEventArgs(keyChar));
            }
        }
    }
}
