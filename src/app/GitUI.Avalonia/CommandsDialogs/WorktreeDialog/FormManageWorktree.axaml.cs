using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using GitCommands;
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
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireControls();

        // Worktrees.Select() takes effect when the native list is attached.
        ActiveControl = Worktrees;
        AcceptButton = buttonOpenSelectedWorktree;
        InitializeComplete();
    }

    /// <summary>
    /// If this is not null before showing the dialog the given
    /// remote name will be preselected in the listbox.
    /// </summary>
    public string? PreselectRemoteOnLoad { get; set; }

    private void WireControls()
    {
        // The Avalonia row list and its column headers are separate controls.
        Compat.WinFormsControls.DataGridView.TrackCurrentColumn(Worktrees, Path);
        WinFormsShims.Font font = AppSettings.MonospaceFont;
        Worktrees.ItemTemplate = new FuncDataTemplate<GitWorktree>(
            (worktree, _) => CreateWorktreeRow(worktree, font),
            supportsRecycling: false);
        Worktrees.SelectionChanged += Worktrees_SelectionChanged;
        Worktrees.DoubleTapped += WorktreesOnCellDoubleClick;
        Worktrees.KeyDown += Worktrees_KeyDown;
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

        TextDecorationCollection? decorations = worktree.IsDeleted ? TextDecorations.Strikethrough : null;
        row.Children.Add(CreateCell(worktree.Path, column: 0, decorations));
        row.Children.Add(CreateCell(worktree.HeadType.ToString(), column: 1, decorations));
        row.Children.Add(CreateCell(worktree.Branch ?? string.Empty, column: 2, decorations));

        // Native list rows apply the original SHA-1 column style to the text control.
        TextBlock sha1 = CreateCell(worktree.Sha1 ?? string.Empty, column: 3, decorations);
        sha1.FontFamily = AvaloniaFontSettings.GetMonospaceFontFamily(font.Name);
        sha1.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size);
        sha1.FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal;
        sha1.FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal;
        sha1.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(sha1);
        ListGridLines.AddColumnDividers(row);
        return row;

        static TextBlock CreateCell(string text, int column, TextDecorationCollection? textDecorations)
        {
            TextBlock cell = new()
            {
                Text = text,
                Classes = { "gitextensions-data-grid-cell" },
                TextDecorations = textDecorations,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            Grid.SetColumn(cell, column);
            return cell;
        }
    }

    private void Initialize()
    {
        string? selectedPath = (Worktrees.SelectedItem as GitWorktree)?.Path;
        ApplyWorktrees(Module.GetWorktrees(), selectedPath);
    }

    private void ApplyWorktrees(IReadOnlyList<GitWorktree> worktrees, string? selectedPath = null)
    {
        _worktrees = worktrees;
        Worktrees.ItemsSource = worktrees;
        Worktrees.SelectedItem = worktrees.FirstOrDefault(worktree => WorktreePath.AreEqual(worktree.Path, selectedPath))
            ?? worktrees.FirstOrDefault();
        buttonPruneWorktrees.IsEnabled = worktrees.Skip(1).Any(worktree => worktree.IsDeleted || worktree.IsPrunable);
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
        if (!CanActOnSelectedWorkspace(out GitWorktree? workTree) || Worktrees.SelectedIndex == 0)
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
        // Avalonia's list-wide double-tap includes the empty area beyond the native row containers.
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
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
        => CanActOnSelectedWorkspace(out _) && Worktrees.SelectedIndex != 0;

    private bool CanActOnSelectedWorkspace([NotNullWhen(true)] out GitWorktree? workTree)
    {
        workTree = null;

        if (_worktrees is null or { Count: <= 1 } || Worktrees.SelectedItem is not GitWorktree selectedWorktree)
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
}
