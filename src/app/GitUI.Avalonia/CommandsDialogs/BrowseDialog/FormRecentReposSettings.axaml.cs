using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Platform.Host;
using GitUI.Compat;
using Microsoft;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.BrowseDialog;

public partial class FormRecentReposSettings : GitExtensionsForm
{
    private const int MinComboWidthAllowed = 30;
    private IList<Repository>? _repositoryHistory;
    private decimal _previousValue;
    private readonly Dictionary<string, Repository.RepositoryAnchor> _anchorChanges = new(LocalRepositoryHistory.PathComparer);

    public FormRecentReposSettings()
        : base(enablePositionRestore: true)
    {
        // The previewer owns the dispatcher before the application creates its joinable context.
        Dispatcher.UIThread.VerifyAccess();

        InitializeComponent();

        // The non-AutoSize note contributes its scaled specified width to the two AutoSize columns.
        double noteWidth = comboMinWidthNote.Width;
        WinFormsTextMeasurer.ObserveRenderScaling(comboMinWidthNote, () => comboMinWidthNote.Width = noteWidth * RenderScaling);

        contextMenuStrip1.Opening += contextMenuStrip1_Opening;
        RecentLB.ContextMenu = contextMenuStrip1;
        TopLB.ItemTemplate = CreateRepositoryTemplate(Repository.RepositoryAnchor.AnchoredInTop);
        RecentLB.ItemTemplate = CreateRepositoryTemplate(Repository.RepositoryAnchor.AnchoredInRecent);
        TopLB.AddHandler(ContextRequestedEvent, ListBox_ContextRequested, RoutingStrategies.Tunnel);
        RecentLB.AddHandler(ContextRequestedEvent, ListBox_ContextRequested, RoutingStrategies.Tunnel);
        TopLB.AddHandler(PointerPressedEvent, ListBox_PointerPressed, RoutingStrategies.Tunnel);
        RecentLB.AddHandler(PointerPressedEvent, ListBox_PointerPressed, RoutingStrategies.Tunnel);
        TopLB.DoubleTapped += TopLB_DoubleClick;
        RecentLB.DoubleTapped += AllRecentLB_DoubleClick;
        Ok.Click += Ok_Click;
        Abort.Click += Abort_Click;
        anchorToTopReposToolStripMenuItem.Click += anchorToMostToolStripMenuItem_Click;
        anchorToRecentReposToolStripMenuItem.Click += anchorToLessToolStripMenuItem_Click;
        removeAnchorToolStripMenuItem.Click += removeAnchorToolStripMenuItem_Click;
        removeRecentToolStripMenuItem.Click += removeRecentToolStripMenuItem_Click;
        InitializeComplete();

        // Avalonia's designer must not read or mutate repository history.
        _repositoryHistory = Design.IsDesignMode
            ? []
            : ThreadHelper.JoinableTaskFactory.Run(LocalRepositoryHistory.Manager.LoadRecentHistoryAsync);
        LoadSettings();
        RefreshRepos();
        _NO_TRANSLATE_maxRecentRepositories.ValueChanged += sortTopRepos_CheckedChanged;
        hideTopRepositoriesFromRecentList.IsCheckedChanged += sortTopRepos_CheckedChanged;
        sortTopRepos.IsCheckedChanged += sortTopRepos_CheckedChanged;
        sortRecentRepos.IsCheckedChanged += sortTopRepos_CheckedChanged;
        dontShortenRB.IsCheckedChanged += sortTopRepos_CheckedChanged;
        middleDotRB.IsCheckedChanged += sortTopRepos_CheckedChanged;
        mostSigDirRB.IsCheckedChanged += sortTopRepos_CheckedChanged;
        comboMinWidthEdit.ValueChanged += comboMinWidthEdit_ValueChanged;
        return;

        FuncDataTemplate<RecentRepoInfo> CreateRepositoryTemplate(Repository.RepositoryAnchor anchor)
            => new(
                (repo, _) =>
                {
                    if (repo is null)
                    {
                        return new Border();
                    }

                    return GetRepositoryListViewItem(repo, repo.Repo.Anchor == anchor);
                });
    }

    private void LoadSettings()
    {
        SetShorteningStrategy(AppSettings.ShorteningRecentRepoPathStrategy);
        hideTopRepositoriesFromRecentList.IsChecked = AppSettings.HideTopRepositoriesFromRecentList;
        sortTopRepos.IsChecked = AppSettings.SortTopRepos;
        sortRecentRepos.IsChecked = AppSettings.SortRecentRepos;
        comboMinWidthEdit.Value = AppSettings.RecentReposComboMinWidth;
        SetNumericUpDownValue(_NO_TRANSLATE_maxRecentRepositories, AppSettings.MaxTopRepositories);
        SetNumericUpDownValue(_NO_TRANSLATE_RecentRepositoriesHistorySize, AppSettings.RecentRepositoriesHistorySize);
        _previousValue = comboMinWidthEdit.Value ?? 0;

        return;

        static void SetNumericUpDownValue(NumericUpDown control, int value)
            => control.Value = Math.Min(Math.Max(control.Minimum, value), control.Maximum);

        void SetShorteningStrategy(ShorteningRecentRepoPathStrategy strategy)
        {
            switch (strategy)
            {
                case ShorteningRecentRepoPathStrategy.None:
                    dontShortenRB.IsChecked = true;
                    break;
                case ShorteningRecentRepoPathStrategy.MostSignDir:
                    mostSigDirRB.IsChecked = true;
                    break;
                case ShorteningRecentRepoPathStrategy.MiddleDots:
                    middleDotRB.IsChecked = true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(strategy), strategy, "Unhandled shortening strategy.");
            }
        }
    }

    private void SaveSettings()
    {
        Validates.NotNull(_repositoryHistory);
        AppSettings.ShorteningRecentRepoPathStrategy.Value = GetShorteningStrategy();
        AppSettings.HideTopRepositoriesFromRecentList.Value = hideTopRepositoriesFromRecentList.IsChecked == true;
        AppSettings.SortTopRepos.Value = sortTopRepos.IsChecked == true;
        AppSettings.SortRecentRepos.Value = sortRecentRepos.IsChecked == true;
        AppSettings.MaxTopRepositories.Value = Convert.ToInt32(_NO_TRANSLATE_maxRecentRepositories.Value);
        AppSettings.RecentReposComboMinWidth.Value = Convert.ToInt32(comboMinWidthEdit.Value);
        AppSettings.RecentRepositoriesHistorySize.Value = Convert.ToInt32(_NO_TRANSLATE_RecentRepositoriesHistorySize.Value);
        if (!Design.IsDesignMode)
        {
            Dictionary<string, Repository.RepositoryAnchor> anchors = new(_anchorChanges, _anchorChanges.Comparer);
            ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.SaveRecentAnchorsAsync(anchors));
        }
    }

    private ShorteningRecentRepoPathStrategy GetShorteningStrategy()
    {
        if (dontShortenRB.IsChecked == true)
        {
            return ShorteningRecentRepoPathStrategy.None;
        }
        else if (mostSigDirRB.IsChecked == true)
        {
            return ShorteningRecentRepoPathStrategy.MostSignDir;
        }
        else if (middleDotRB.IsChecked == true)
        {
            return ShorteningRecentRepoPathStrategy.MiddleDots;
        }
        else
        {
            throw new Exception("Can not figure shortening strategy");
        }
    }

    private void RefreshRepos()
    {
        Validates.NotNull(_repositoryHistory);
        List<RecentRepoInfo> topRepos = [];
        List<RecentRepoInfo> recentRepos = [];
        RecentRepoSplitter splitter = new()
        {
            MaxTopRepositories = Convert.ToInt32(_NO_TRANSLATE_maxRecentRepositories.Value),
            HideTopRepositoriesFromRecentList = hideTopRepositoriesFromRecentList.IsChecked == true,
            ShorteningStrategy = GetShorteningStrategy(),
            SortRecentRepos = sortRecentRepos.IsChecked == true,
            SortTopRepos = sortTopRepos.IsChecked == true,
            RecentReposComboMinWidth = Convert.ToInt32(comboMinWidthEdit.Value),
            MeasureFont = new WinFormsShims.Font(TopLB.FontFamily.Name, AvaloniaFontSettings.ToPoints(TopLB.FontSize),
                (TopLB.FontWeight >= FontWeight.Bold ? WinFormsShims.FontStyle.Bold : WinFormsShims.FontStyle.Regular)
                | (TopLB.FontStyle == FontStyle.Italic ? WinFormsShims.FontStyle.Italic : WinFormsShims.FontStyle.Regular)),
        };

        splitter.SplitRecentRepos(_repositoryHistory, topRepos, recentRepos);

        // Avalonia can realize the new rows as soon as ItemsSource is assigned.
        SetComboWidth();
        TopLB.ItemsSource = topRepos;
        RecentLB.ItemsSource = recentRepos;
        ShowGridLines(TopLB, topRepos);
        ShowGridLines(RecentLB, recentRepos);

        void ShowGridLines(ListBox list, List<RecentRepoInfo> repos)
        {
            double width = chdrRepository.SourceWidth;
            if (double.IsNaN(width))
            {
                width = Math.Max(MinComboWidthAllowed, WinFormsListViewColumnSizer.MeasureAutoSizedColumn(
                    list, repos.Select(repo => repo.Caption), sizeToHeader: false, firstColumn: true));
            }

            ListGridLines.SetColumns(list, [width], gridLines: true);
        }
    }

    private Control GetRepositoryListViewItem(RecentRepoInfo repo, bool anchored)
    {
        TextBlock item = listView_DrawItem(repo);
        item.FontWeight = anchored ? FontWeight.Bold : FontWeight.Normal;

        if (!Directory.Exists(repo.Repo.Path))
        {
            item[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsWindowErrorForegroundBrush");
        }

        ToolTip.SetTip(item, repo.Repo.Path);
        return item;
    }

    private void SetComboWidth()
    {
        double width = Convert.ToDouble(comboMinWidthEdit.Value);
        double columnWidth = width == 0 ? double.NaN : Math.Max(MinComboWidthAllowed, width);
        chdrRepository.SourceWidth = columnWidth;
        chdrRepository1.SourceWidth = columnWidth;
    }

    private void sortTopRepos_CheckedChanged(object? sender, EventArgs e)
    {
        if (dontShortenRB.IsChecked == true || mostSigDirRB.IsChecked == true || middleDotRB.IsChecked == true)
        {
            RefreshRepos();
        }
    }

    private void comboMinWidthEdit_ValueChanged(object? sender, EventArgs e)
    {
        decimal value = comboMinWidthEdit.Value ?? 0;
        if (value == _previousValue)
        {
            return;
        }

        if (value < _previousValue && value < MinComboWidthAllowed)
        {
            comboMinWidthEdit.Value = 0;
        }
        else if (value > _previousValue && value < MinComboWidthAllowed)
        {
            comboMinWidthEdit.Value = MinComboWidthAllowed;
        }

        _previousValue = comboMinWidthEdit.Value ?? 0;

        // The native captions depend on the width. Rebuild the previews and reselect the same repositories.
        Repository[] topSelection = [.. TopLB.SelectedItems!.OfType<RecentRepoInfo>().Select(item => item.Repo)];
        Repository[] recentSelection = [.. RecentLB.SelectedItems!.OfType<RecentRepoInfo>().Select(item => item.Repo)];
        RefreshRepos();
        RestoreSelection(TopLB, topSelection);
        RestoreSelection(RecentLB, recentSelection);
        return;

        static void RestoreSelection(ListBox list, Repository[] selection)
        {
            foreach (RecentRepoInfo item in list.Items.OfType<RecentRepoInfo>())
            {
                if (selection.Contains(item.Repo, ReferenceEqualityComparer.Instance))
                {
                    list.SelectedItems!.Add(item);
                }
            }
        }
    }

    private void Ok_Click(object? sender, EventArgs e)
    {
        SaveSettings();
        DialogResult = WinFormsShims.DialogResult.OK;
    }

    private void Abort_Click(object? sender, EventArgs e)
        => DialogResult = WinFormsShims.DialogResult.Cancel;

    private void contextMenuStrip1_Opening(object? sender, CancelEventArgs e)
    {
        if (GetSelectedRepos(sender, out List<RecentRepoInfo>? repos))
        {
            e.Cancel = false;

            foreach (RecentRepoInfo repo in repos)
            {
                anchorToTopReposToolStripMenuItem.IsEnabled = repo.Repo.Anchor != Repository.RepositoryAnchor.AnchoredInTop;
                anchorToRecentReposToolStripMenuItem.IsEnabled = repo.Repo.Anchor != Repository.RepositoryAnchor.AnchoredInRecent;
                removeAnchorToolStripMenuItem.IsEnabled = repo.Repo.Anchor != Repository.RepositoryAnchor.None;
            }
        }
        else
        {
            e.Cancel = true;
        }
    }

    private bool GetSelectedRepos(object? sender, [NotNullWhen(returnValue: true)] out List<RecentRepoInfo>? repos)
    {
        if (sender is ContextMenu strip)
        {
            sender = strip.PlacementTarget;
        }
        else if (sender is MenuItem item)
        {
            return GetSelectedRepos(item.FindLogicalAncestorOfType<ContextMenu>(), out repos);
        }

        ListBox? list = sender == TopLB
            ? TopLB
            : sender == RecentLB
                ? RecentLB
                : null;

        repos = [];
        if (list?.SelectedItems is { } selectedItems)
        {
            repos.AddRange(selectedItems.OfType<RecentRepoInfo>());
        }

        return repos.Count != 0;
    }

    // Avalonia opens the menu during the bubble phase. Record the source first for pointer and keyboard requests.
    private void ListBox_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        contextMenuStrip1.PlacementTarget = (ListBox)sender!;
    }

    private void ListBox_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox listBox || !e.GetCurrentPoint(listBox).Properties.IsRightButtonPressed)
        {
            return;
        }

        ListBoxItem? item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (listBox.SelectedItems is { } selectedItems
            && item?.DataContext is RecentRepoInfo repo
            && !selectedItems.Contains(repo))
        {
            selectedItems.Clear();
            selectedItems.Add(repo);
        }
    }

    private void AllRecentLB_DoubleClick(object? sender, EventArgs e)
        => AnchorToMostRecentRepositories(sender!);

    private void TopLB_DoubleClick(object? sender, EventArgs e)
        => AnchorToLessRecentRepositories(sender!);

    private void anchorToMostToolStripMenuItem_Click(object? sender, EventArgs e)
        => AnchorToMostRecentRepositories(sender!);

    private void AnchorToMostRecentRepositories(object sender)
    {
        if (GetSelectedRepos(sender, out List<RecentRepoInfo>? repos))
        {
            foreach (RecentRepoInfo repo in repos)
            {
                SetAnchor(repo.Repo, Repository.RepositoryAnchor.AnchoredInTop);
            }

            RefreshRepos();
        }
    }

    private void anchorToLessToolStripMenuItem_Click(object? sender, EventArgs e)
        => AnchorToLessRecentRepositories(sender!);

    private void AnchorToLessRecentRepositories(object sender)
    {
        if (GetSelectedRepos(sender, out List<RecentRepoInfo>? repos))
        {
            foreach (RecentRepoInfo repo in repos)
            {
                SetAnchor(repo.Repo, Repository.RepositoryAnchor.AnchoredInRecent);
            }

            RefreshRepos();
        }
    }

    private void removeAnchorToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (GetSelectedRepos(sender, out List<RecentRepoInfo>? repos))
        {
            foreach (RecentRepoInfo repo in repos)
            {
                SetAnchor(repo.Repo, Repository.RepositoryAnchor.None);
            }

            RefreshRepos();
        }
    }

    // Keep only the changed anchors so a different Browse window can update the saved history.
    private void SetAnchor(Repository repository, Repository.RepositoryAnchor anchor)
    {
        if (repository.Anchor != anchor)
        {
            repository.Anchor = anchor;
            _anchorChanges[repository.Path] = anchor;
        }
    }

    private void removeRecentToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Design.IsDesignMode || !GetSelectedRepos(sender, out List<RecentRepoInfo>? repos))
        {
            return;
        }

        ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            foreach (RecentRepoInfo repo in repos)
            {
                _repositoryHistory = await LocalRepositoryHistory.Manager.RemoveRecentAsync(repo.Repo.Path);
                _anchorChanges.Remove(repo.Repo.Path);
            }
        });

        // The original removal saves immediately. Keep unsaved anchors on the surviving rows.
        foreach (Repository repository in _repositoryHistory ?? [])
        {
            if (_anchorChanges.TryGetValue(repository.Path, out Repository.RepositoryAnchor anchor))
            {
                repository.Anchor = anchor;
            }
        }

        RefreshRepos();
    }

    // Avalonia paints ListBox rows through a TextBlock template rather than a GDI DrawItem event.
    private TextBlock listView_DrawItem(RecentRepoInfo repo)
        => new()
        {
            Width = chdrRepository.SourceWidth,
            Margin = new Thickness(4, 2),
            Text = repo.Caption,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
}
