using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI.Compat;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.WorktreeDialog;

// The read-only DataGridView becomes a typed ListBox with the original column translations.
public partial class FormManageWorktree : GitExtensionsDialog
{
    private IReadOnlyList<GitWorktree>? _worktrees;

    public bool ShouldRefreshRevisionGrid { get; private set; }

    public FormManageWorktree()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormManageWorktree(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        WireControls();

        AcceptButton = buttonOpenSelectedWorktree;
        InitializeComplete();

        // Styled and filtered as the branch grid of the push dialog
        // Avalonia queues TextChanged. TextChanging updates the selected action synchronously.
        txtWorktreeFilter.TextChanging += (_, _) => ShowWorktrees();
        ActiveControl = txtWorktreeFilter;
    }

    /// <summary>
    /// If this is not null before showing the dialog the given
    /// remote name will be preselected in the listbox.
    /// </summary>
    public string? PreselectRemoteOnLoad { get; set; }

    private GitWorktree? SelectedWorktree => Worktrees.SelectedItem as GitWorktree;

    private void WireControls()
    {
        // The Avalonia row list and its column headers are separate controls.
        ListGridLines.TrackFillColumn(Sha1, Worktrees);
        WinFormsShims.Font font = AvaloniaFontSettings.MonospaceFont;
        Worktrees.ItemTemplate = new FuncDataTemplate<GitWorktree>(
            (worktree, _) => CreateWorktreeRow(worktree, font),
            supportsRecycling: false);
        Worktrees.SelectionChanged += Worktrees_SelectionChanged;
        Worktrees.DoubleTapped += WorktreesOnCellDoubleClick;

        // The list's current-cell adapter delivers KeyDown before it moves the row on Enter.
        ListGridLines.TrackFullRowInput<GitWorktree>(Worktrees, Sha1, Worktrees_KeyDown, WorktreesOnCellDoubleClick,
            static worktree => [worktree.Path, worktree.HeadType.ToString(), worktree.Branch, worktree.Sha1]);
        buttonPruneWorktrees.Click += buttonPruneWorktrees_Click;
        buttonDeleteSelectedWorktree.Click += buttonDeleteSelectedWorktree_Click;
        buttonOpenSelectedWorktree.Click += buttonOpenSelectedWorktree_Click;
        buttonCreateNewWorktree.Click += buttonCreateNewWorktree_Click;
        UpdateActionState();
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);

        if (TryGetUICommands(out _))
        {
            Initialize();
        }
    }

    private Control CreateWorktreeRow(GitWorktree? worktree, WinFormsShims.Font font)
    {
        Grid row = new()
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "WorktreePath" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "WorktreeType" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "WorktreeBranch" },
                new ColumnDefinition(GridLength.Star) { MinWidth = 90 },
            },
        };
        if (worktree is null)
        {
            return row;
        }

        // Reserve the native text overhang and single cell border when measuring AllCells columns.
        Thickness overhang = WinFormsTextMeasurer.GetTextRendererPadding(Worktrees);
        TextDecorationCollection? decorations = worktree.IsDeleted ? TextDecorations.Strikethrough : null;
        row.Children.Add(CreateCell(worktree.Path, column: 0, decorations));
        row.Children.Add(CreateCell(worktree.HeadType.ToString(), column: 1, decorations));
        row.Children.Add(CreateCell(worktree.Branch ?? string.Empty, column: 2, decorations));

        // Native list rows apply the original SHA-1 column style to the text control.
        TextBlock sha1 = CreateCell(worktree.Sha1 ?? string.Empty, column: 3, decorations);
        sha1.FontFamily = AvaloniaFontSettings.ResolveMonospace(font.Name);
        sha1.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size);
        sha1.FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        sha1.FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal;
        sha1.TextWrapping = TextWrapping.Wrap;

        // WinForms word wrapping keeps an unbroken object ID on one line. Avalonia splits it between digits.
        sha1.MaxLines = 1;
        sha1.TextTrimming = TextTrimming.None;
        row.Children.Add(sha1);
        ListGridLines.AddColumnDividers(row, "GitExtensionsKnownColorControlDarkBrush");
        return row;

        TextBlock CreateCell(string text, int column, TextDecorationCollection? textDecorations)
        {
            TextBlock cell = new()
            {
                Text = text,
                Classes = { "gitextensions-data-grid-cell" },
                Padding = new Thickness(overhang.Left + 1, 0, overhang.Right + 1, 0),
                TextDecorations = textDecorations,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private void Initialize()
    {
        _worktrees = Module.GetWorktrees();

        ShowWorktrees();

        buttonPruneWorktrees.IsEnabled = _worktrees.Skip(1).Any(w => w.IsDeleted || w.IsPrunable);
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
        string filter = txtWorktreeFilter.Text ?? string.Empty;
        IReadOnlyList<GitWorktree> rows = filter.Length == 0
            ? _worktrees
            : _worktrees.Where(worktree => MatchesFilter(worktree, filter)).ToList();

        // Avalonia selects a model directly and applies strikeout in its row template.
        Worktrees.ItemsSource = rows;
        Worktrees.SelectedItem = rows.FirstOrDefault(worktree => worktree == selected)
            ?? rows.FirstOrDefault(IsCurrentlyOpenedWorktree)
            ?? rows.FirstOrDefault();
        UpdateActionState();
    }

    private void buttonPruneWorktrees_Click(object? sender, EventArgs e) => PruneWorktrees();

    private void PruneWorktrees()
    {
        UICommands.StartCommandLineProcessDialog(this, command: null, "worktree prune");
        Initialize();
    }

    private void buttonDeleteSelectedWorktree_Click(object? sender, EventArgs e)
    {
        if (!CanActOnSelectedWorkspace(out GitWorktree? workTree) || workTree == _worktrees![0])
        {
            return;
        }

        if (UICommands.WorktreeDelete(this, workTree.Path))
        {
            Initialize();
        }
    }

    private void buttonOpenSelectedWorktree_Click(object? sender, EventArgs e)
    {
        OpenSelectedWorktree();
    }

    private void WorktreesOnCellDoubleClick(object? sender, TappedEventArgs e)
    {
        // The separate header also raises CellDoubleClick. The empty list viewport does not.
        if (sender is Grid || (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
        {
            OpenSelectedWorktree();
        }
    }

    private void Worktrees_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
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

    private void Worktrees_SelectionChanged(object? sender, EventArgs e)
    {
        UpdateActionState();
    }

    private void UpdateActionState()
    {
        buttonDeleteSelectedWorktree.IsEnabled = CanDeleteSelectedWorkspace();
        buttonOpenSelectedWorktree.IsEnabled = CanActOnSelectedWorkspace(out _);
    }

    private bool CanDeleteSelectedWorkspace()
        => CanActOnSelectedWorkspace(out GitWorktree? workTree) && workTree != _worktrees![0];

    private bool CanActOnSelectedWorkspace([NotNullWhen(true)] out GitWorktree? workTree)
    {
        workTree = null;

        if (_worktrees is null or { Count: <= 1 } || SelectedWorktree is not GitWorktree selectedWorktree)
        {
            return false;
        }

        workTree = selectedWorktree;
        return !workTree.IsDeleted && !IsCurrentlyOpenedWorktree(workTree);
    }

    private bool IsCurrentlyOpenedWorktree(GitWorktree workTree)
        => TryGetUICommands(out IGitUICommands? commands)
            && WorktreePath.IsCurrent(commands.Module, workTree.Path);

    private void buttonCreateNewWorktree_Click(object? sender, EventArgs e)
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

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        translation.AddTranslationItem(nameof(FormManageWorktree), nameof(Path), "HeaderText", "Path");
        translation.AddTranslationItem(nameof(FormManageWorktree), nameof(Type), "HeaderText", "Type");
        translation.AddTranslationItem(nameof(FormManageWorktree), nameof(Branch), "HeaderText", "Branch");
        translation.AddTranslationItem(nameof(FormManageWorktree), nameof(Sha1), "HeaderText", "SHA-1");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, Path, nameof(Path), "Path");
        TranslateHeader(translation, Type, nameof(Type), "Type");
        TranslateHeader(translation, Branch, nameof(Branch), "Branch");
        TranslateHeader(translation, Sha1, nameof(Sha1), "SHA-1");
    }

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormManageWorktree), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }

    // parity-scaffolding: Expose the native worktree rows and filter to dialog and capture tests.
    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(FormManageWorktree form)
    {
        public TextBox txtWorktreeFilter => form.txtWorktreeFilter;
        public Label lblWorktreeFilter => form.lblWorktreeFilter;
        public ListBox Worktrees => form.Worktrees;
        public Button Create => form.buttonCreateNewWorktree;
        public Button Delete => form.buttonDeleteSelectedWorktree;
        public Button Open => form.buttonOpenSelectedWorktree;
        public Button Prune => form.buttonPruneWorktrees;

        public void SetWorktrees(IReadOnlyList<GitWorktree> worktrees, string? selectedPath = null)
        {
            form._worktrees = worktrees;
            form.ShowWorktrees();
            if (selectedPath is not null)
            {
                form.Worktrees.SelectedItem = worktrees.First(worktree => WorktreePath.AreEqual(worktree.Path, selectedPath));
            }

            form.buttonPruneWorktrees.IsEnabled = worktrees.Skip(1).Any(w => w.IsDeleted || w.IsPrunable);
        }
    }
}
