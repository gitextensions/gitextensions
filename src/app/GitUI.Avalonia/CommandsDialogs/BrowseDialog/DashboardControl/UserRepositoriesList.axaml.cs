using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Host;
using GitExtUtils;
using GitUI.Compat;
using GitUI.Properties;
using GitUIPluginInterfaces;
using ResourceManager;
using Color = Avalonia.Media.Color;
using Font = GitExtensions.Shims.WinForms.Font;
using Size = Avalonia.Size;
using WinFormsShims = GitExtensions.Shims.WinForms;
using WinFormsControls = GitUI.Compat.WinFormsControls;

namespace GitUI.CommandsDialogs.BrowseDialog.DashboardControl;

public partial class UserRepositoriesList : GitExtensionsControl
{
#pragma warning disable SX1309 // Retain the WinForms twin's source field name for structural parity.
    private readonly IReadOnlyList<IImage> imageList1 = [Images.DashboardFolderGit, Images.DashboardFolderError];
#pragma warning restore SX1309
    private readonly TranslationString _groupRecentRepositories = new("Recent repositories");
    private readonly TranslationString _repositorySearchPlaceholder = new("Search repositories...");
    private readonly TranslationString _groupActions = new("Actions");
    private readonly TranslationString _deleteCategoryCaption = new(
        "Delete Category");
    private readonly TranslationString _deleteCategoryQuestion = new(
        "Do you want to delete category \"{0}\" with {1} repositories?\n\nThe action cannot be undone.");

    private readonly TranslationString _clearRecentCategoryCaption = new(
        "Clear recent repositories");
    private readonly TranslationString _clearRecentCategoryQuestion = new(
        "Do you want to clear the list of recent repositories?\n\nThe action cannot be undone.");

    private readonly TranslationString _cannotOpenTheFolder = new("Cannot open the folder");

    private sealed class SelectedRepositoryItem
    {
        public bool IsFavourite { get; }
        public Repository Repository { get; }

        public SelectedRepositoryItem(bool isFavourite, Repository repository)
        {
            IsFavourite = isFavourite;
            Repository = repository;
        }
    }

    private readonly Font _secondaryFont;

    // The designer starts with the Dashboard light palette until the host applies its selected theme.
    private static readonly Color DefaultFavouriteColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.AccentedText);
    private static readonly Color DefaultBranchNameColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.SecondaryText);
    private Color _favouriteColor = DefaultFavouriteColor;
    private Color _branchNameColor = DefaultBranchNameColor;
    private Color _hoverColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.StartBackColor);
    private Color _headerColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.SecondaryHeadingText);
    private Color _headerBackColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.HeaderBackColor);
    private Color _mainBackColor = AvaloniaThemeResources.ToMediaColor(
        AvaloniaThemeResources.ResolveSystemColor(GitUI.Theming.ThemeModule.Settings, System.Drawing.KnownColor.Window));
    private Color _searchBackColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.SearchBackColor);
    private Color _foreColor = AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.PrimaryText);
    private Brush _foreColorBrush;
    private Brush _branchNameColorBrush = AvaloniaThemeResources.DashboardBrush("Branch", DefaultBranchNameColor);
    private Brush _favouriteColorBrush = AvaloniaThemeResources.DashboardBrush("LinkHoverForeground", DefaultFavouriteColor);
    private Brush _hoverColorBrush = AvaloniaThemeResources.DashboardBrush("StartBackground", AvaloniaThemeResources.ToMediaColor(DashboardTheme.Light.StartBackColor));
    private ListBoxItem? _hoveredItem;
    private readonly RepositoryGroupItem _lvgRecentRepositories;
    private bool _hasInvalidRepos;

    // Avalonia recycles the native container before a retained popup may open.
    private RepositoryListItem? _rightClickedItem;

    // Avalonia ListBox has no Groups collection; retain the source group identities beside its flattened rows.
    private RepositoryGroupItem[] _groups = [];
    private bool _isSubscribed;
    private IRepositoryHistoryUIService? _repositoryHistoryUIService;
    private long _metadataRequestVersion;
    private bool _refreshRepositoriesOnAttach;
    private long _categoryActionOwnerVersion;

    public event EventHandler<GitModuleEventArgs>? GitModuleChanged;

    // Use the host path comparison when the Dashboard writes a category.
    private IUserRepositoriesListController Controller
        => field ??= new UserRepositoriesListController(
            LocalRepositoryHistory.Manager,
            new InvalidRepositoryRemover(),
            ServiceProvider.GetRequiredService<IRepositoryCurrentBranchNameCache>());

    public UserRepositoriesList()
    {
        InitializeComponent();
        InitializeComplete();

        // Native's single AutoSize column retains the ListView's Designer preferred width,
        // then receives any surplus width. Grid's star column would shrink both inputs.
        tableLayoutPanel2.SizeChanged += (_, _) =>
            tableLayoutPanel2.ColumnDefinitions[0].Width = new GridLength(Math.Max(445, tableLayoutPanel2.Bounds.Width));

        mnuTop.Items.Clear();
        _lvgRecentRepositories = new RepositoryGroupItem(_groupRecentRepositories.Text, isRecentGroup: true, repositoryCount: 0);
        _foreColorBrush = AvaloniaThemeResources.DashboardBrush("LinkForeground", _foreColor);
        Foreground = _foreColorBrush;
        Resources["DashboardRepositoryTextBrush"] = _foreColorBrush;
        Resources["DashboardRepositoryBranchBrush"] = _branchNameColorBrush;
        menuStripRecentMenu.Foreground = _foreColorBrush;
        Focusable = true;
        GotFocus += (_, e) =>
        {
            if (ReferenceEquals(e.Source, this))
            {
                textBoxSearch.Focus();
            }
        };
        Resources["DashboardRepositoryHoverBrush"] = _hoverColorBrush;
        _secondaryFont = new Font(AppSettings.Font.FontFamily, AppSettings.Font.Size - 1F);
        lblRecentRepositories.FontFamily = new FontFamily(AppSettings.Font.Name);
        lblRecentRepositories.FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size + 5.5F);
        lblRecentRepositories.FontStyle = FontStyle.Normal;
        lblRecentRepositories.FontWeight = FontWeight.Normal;
        lblRecentRepositories.Padding = WinFormsTextMeasurer.GetTextRendererPadding(lblRecentRepositories);
        lblRecentRepositories.Height = Math.Ceiling(WinFormsTextMeasurer.MeasureTextRenderer(
            lblRecentRepositories, lblRecentRepositories.Text ?? string.Empty).Height);

        // Apply owned defaults even when the first theme assignment equals a backing field;
        // the source Designer has already painted these properties before its setters run.
        lblRecentRepositories.Foreground = AvaloniaThemeResources.DashboardBrush("Heading", _headerColor);
        pnlHeader.Background = AvaloniaThemeResources.DashboardBrush("HeaderBackground", _headerBackColor);
        Background = AvaloniaThemeResources.DashboardBrush("WindowBackground", _mainBackColor);
        listView1.Background = AvaloniaThemeResources.DashboardBrush("WindowBackground", _mainBackColor);
        menuStripRecentMenu.Background = AvaloniaThemeResources.DashboardBrush("WindowBackground", _mainBackColor);
        mnuTop.Background = menuStripRecentMenu.Background;
        textBoxSearch.Background = AvaloniaThemeResources.DashboardBrush("SearchBackground", _searchBackColor);
        if (GitUI.Theming.ThemeModule.Settings.Theme.SystemColorMode == GitExtensions.Shims.WinForms.SystemColorMode.Dark)
        {
            AvaloniaThemeResources.ApplyRepositoryColors(this, DashboardTheme.Dark);
        }

        listView1.AddColumns(clmhdrPath, clmhdrBranch, clmhdrCategory);
        listView1.ItemTemplate = new FuncDataTemplate<object>(
            (item, _) => listView1_DrawItem(item),
            supportsRecycling: false);
        listView1.ContainerPrepared += ListView1_ContainerPrepared;
        listView1.AddHandler(PointerPressedEvent, listView1_PointerPressed, RoutingStrategies.Tunnel);
        listView1.PointerReleased += listView1_MouseClick;
        listView1.PointerMoved += listView1_MouseMove;
        listView1.PointerExited += listView1_MouseLeave;
        listView1.KeyDown += listView1_KeyDown;
        listView1.GotFocus += listView1_GotFocus;
        listView1.GroupTaskLinkClick += ListView1_GroupTaskLinkClick;
        textBoxSearch.TextChanged += TextBoxSearch_TextChanged;
        textBoxSearch.KeyDown += TextBoxSearch_KeyDown;

        // Native TextBox cue banners are hidden while the search input has focus.
        textBoxSearch.GotFocus += (_, _) => textBoxSearch.PlaceholderText = null;
        textBoxSearch.LostFocus += (_, _) => textBoxSearch.PlaceholderText = _repositorySearchPlaceholder.Text;
        mnuConfigure.Click += mnuConfigure_Click;
        contextMenuStripRepository.Opening += contextMenuStrip_Opening;
        contextMenuStripRepository.Closed += contextMenuStrip_Closed;
        tsmiCategories.SubmenuOpened += tsmiCategories_DropDownOpening;
        tsmiCategoryNone.Click += tsmiCategory_Click;
        tsmiCategoryAdd.Click += tsmiCategoryAdd_Click;
        tsmiOpenFolder.Click += tsmiOpenFolder_Click;
        tsmiRemoveFromList.Click += tsmiRemoveFromList_Click;
        tsmiRemoveMissingReposFromList.Click += tsmiRemoveMissingReposFromList_Click;
        tsmiCategoryRename.Click += tsmiCategoryRename_Click;
        tsmiCategoryDelete.Click += tsmiCategoryDelete_Click;
        tsmiCategoryClear.Click += tsmiCategoryClear_Click;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                OnVisibleChanged(EventArgs.Empty);
            }
        };
        AttachedToLogicalTree += RecentRepositoriesList_Load;

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragEnter);
        DragDrop.AddDragOverHandler(this, OnDragEnter);
        DragDrop.AddDropHandler(this, OnDragDrop);
        textBoxSearch.PlaceholderText = textBoxSearch.IsFocused ? null : _repositorySearchPlaceholder.Text;
        Avalonia.Automation.AutomationProperties.SetName(this, _groupRecentRepositories.Text);
    }

    [Category("Appearance")]
    public Color BranchNameColor
    {
        get => _branchNameColor;
        set => SetAppearance(ref _branchNameColor, ref _branchNameColorBrush, value, "Branch");
    }

    [Category("Appearance")]
    public Color FavouriteColor
    {
        get => _favouriteColor;
        set => SetAppearance(ref _favouriteColor, ref _favouriteColorBrush, value, "LinkHoverForeground");
    }

    [Category("Appearance")]
    public Color ForeColor
    {
        get => _foreColor;
        set
        {
            SetAppearance(ref _foreColor, ref _foreColorBrush, value, "LinkForeground");

            // Avalonia's Menu style supplies a local palette instead of inheriting its
            // owning control's foreground as the source MenuStrip does.
            menuStripRecentMenu.Foreground = _foreColorBrush;
            Foreground = _foreColorBrush;
        }
    }

    [Category("Appearance")]
    public Color HeaderColor
    {
        get => _headerColor;
        set
        {
            if (_headerColor == value)
            {
                return;
            }

            _headerColor = value;
            lblRecentRepositories.Foreground = AvaloniaThemeResources.DashboardBrush("Heading", value);
        }
    }

    [Category("Appearance")]
    public Color HeaderBackColor
    {
        get => _headerBackColor;
        set
        {
            if (_headerBackColor == value)
            {
                return;
            }

            _headerBackColor = value;
            pnlHeader.Background = AvaloniaThemeResources.DashboardBrush("HeaderBackground", value);
        }
    }

    [Category("Appearance")]
    [DefaultValue(50)]
    public int HeaderHeight
    {
        get => (int)pnlHeader.Height;
        set => pnlHeader.Height = value;
    }

    [Category("Appearance")]
    public Color HoverColor
    {
        get => _hoverColor;
        set
        {
            if (_hoverColor == value)
            {
                return;
            }

            _hoverColor = value;
            _hoverColorBrush = AvaloniaThemeResources.DashboardBrush("StartBackground", value);
            Resources["DashboardRepositoryHoverBrush"] = _hoverColorBrush;
            InvalidateVisual();
        }
    }

    [Category("Appearance")]
    public Color MainBackColor
    {
        get => _mainBackColor;
        set
        {
            if (_mainBackColor == value)
            {
                return;
            }

            _mainBackColor = value;
            Background = AvaloniaThemeResources.DashboardBrush("WindowBackground", value);
            listView1.Background = AvaloniaThemeResources.DashboardBrush("WindowBackground", value);
            menuStripRecentMenu.Background = listView1.Background;
            mnuTop.Background = listView1.Background;
        }
    }

    [Category("Appearance")]
    public Color SearchBackColor
    {
        get => _searchBackColor;
        set
        {
            if (_searchBackColor == value)
            {
                return;
            }

            _searchBackColor = value;
            textBoxSearch.Background = AvaloniaThemeResources.DashboardBrush("SearchBackground", value);
        }
    }

    private ListBoxItem? HoveredItem
    {
        get => _hoveredItem;
        set => _hoveredItem = value;
    }

    private static StringComparer GroupHeaderComparer => StringComparer.CurrentCulture;

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        Avalonia.Automation.AutomationProperties.SetName(this, _groupRecentRepositories.Text);
        textBoxSearch.PlaceholderText = textBoxSearch.IsFocused ? null : _repositorySearchPlaceholder.Text;
        if (IsLoaded)
        {
            ShowRecentRepositories(reloadData: false);
        }
    }

    // The retained list subscribes to persisted history changes while attached.
    public void Initialize(IRepositoryHistoryUIService? repositoryHistoryUIService)
    {
        if (_repositoryHistoryUIService is not null && _isSubscribed)
        {
            _repositoryHistoryUIService.HistoryChanged -= RepositoryHistoryUIService_HistoryChanged;
            _isSubscribed = false;
        }

        _repositoryHistoryUIService = repositoryHistoryUIService;
        if (_repositoryHistoryUIService is not null)
        {
            _repositoryHistoryUIService.HistoryChanged += RepositoryHistoryUIService_HistoryChanged;
            _isSubscribed = true;
            _repositoryHistoryUIService.TriggerBranchNameCacheUpdate(onlyIfEmpty: true);
        }
    }

    public void ShowRecentRepositories(bool reloadData = true)
    {
        long request = Interlocked.Increment(ref _metadataRequestVersion);
        if (reloadData)
        {
            Controller.ClearCache();
        }

        IReadOnlyList<RecentRepoInfo> recentRepositories;
        IReadOnlyList<RecentRepoInfo> favouriteRepositories;
        (recentRepositories, favouriteRepositories) = Controller.PreRenderRepositories(textBoxSearch.Text ?? string.Empty);

        // The native retained list can detach or start a later refresh while history is being read.
        if (request != Volatile.Read(ref _metadataRequestVersion))
        {
            return;
        }

        Size tileSize = recentRepositories.Count > 0 || favouriteRepositories.Count > 0
            ? GetTileSize(recentRepositories, favouriteRepositories)
            : new Size(0, 50);
        List<object> rows = [];
        _hasInvalidRepos = false;
        _lvgRecentRepositories.RepositoryCount = recentRepositories.Count;
        _groups =
        [
            _lvgRecentRepositories,
            .. recentRepositories.Concat(favouriteRepositories)
                .Select(repo => repo.Repo.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(GroupHeaderComparer)
                .OrderBy(c => c)
                .Select(c => new RepositoryGroupItem(c!, isRecentGroup: false, repositoryCount: 0)),
        ];
        BindRepositories(recentRepositories, isFavourite: false);
        BindRepositories(favouriteRepositories, isFavourite: true);

        foreach (RepositoryGroupItem group in _groups)
        {
            RepositoryListItem[] items = [.. rows.OfType<RepositoryListItem>().Where(item => item.Group == group)];
            group.RepositoryCount = items.Length;
            if (items.Length == 0)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(group.Name))
            {
                rows.Add(group);
            }

            rows.AddRange(items);
        }

        rows.RemoveRange(0, recentRepositories.Count + favouriteRepositories.Count);
        HoveredItem = null;
        listView1.ItemsSource = rows;
        listView1.SelectedItem = null;

        // The native list publishes its flattened rows together before updating their metadata.
        IUserRepositoriesListController controller = Controller;
        foreach (RepositoryListItem item in rows.OfType<RepositoryListItem>())
        {
            ThreadHelper.FileAndForget(async () =>
            {
                if (request != Volatile.Read(ref _metadataRequestVersion))
                {
                    return;
                }

                bool isValidGitDir = controller.IsValidGitWorkingDir(item.Repository.Repo.Path);
                if (request != Volatile.Read(ref _metadataRequestVersion))
                {
                    return;
                }

                string branchName = isValidGitDir ? controller.GetCurrentBranchName(item.Repository.Repo.Path) : string.Empty;
                await this.SwitchToMainThreadAsync();
                if (request == Volatile.Read(ref _metadataRequestVersion) && ReferenceEquals(listView1.ItemsSource, rows))
                {
                    _hasInvalidRepos |= !isValidGitDir;
                    item.SetMetadata(branchName, isValidGitDir);
                    //// NB: we can add a 3rd row as well: { repository.Repo.Category, Brushes.Gray, Background, _secondaryFont }
                }
            });
        }

        return;

        void BindRepositories(IReadOnlyList<RecentRepoInfo> repos, bool isFavourite)
        {
            for (int index = 0; index < repos.Count; index++)
            {
                RecentRepoInfo recent = repos[index];
                RepositoryGroupItem group = isFavourite
                    ? GetTileGroup(recent.Repo)
                    : _lvgRecentRepositories;
                rows.Add(new RepositoryListItem(
                    recent.Caption ?? recent.Repo.Path,
                    recent,
                    isFavourite,
                    tileSize,
                    group));
            }
        }
    }

    protected override void OnDetachedFromLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        Interlocked.Increment(ref _metadataRequestVersion);
        _categoryActionOwnerVersion++;
        _refreshRepositoriesOnAttach = listView1.ItemsSource is not null;
        if (_repositoryHistoryUIService is not null && _isSubscribed)
        {
            _repositoryHistoryUIService.HistoryChanged -= RepositoryHistoryUIService_HistoryChanged;
            _isSubscribed = false;
        }

        base.OnDetachedFromLogicalTree(e);
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        bool refresh = _refreshRepositoriesOnAttach;
        _refreshRepositoriesOnAttach = false;
        ResourceManager.GitExtensionsFormBase? owner = this.GetLogicalAncestors()
            .OfType<ResourceManager.GitExtensionsFormBase>().FirstOrDefault();
        if (owner is not null && owner.TryGetUICommands(out IGitUICommands? commands)
            && commands.GetService(typeof(IRepositoryHistoryUIService)) is IRepositoryHistoryUIService history)
        {
            if (!ReferenceEquals(_repositoryHistoryUIService, history))
            {
                refresh |= _repositoryHistoryUIService is not null;
                Initialize(history);
            }
            else if (_repositoryHistoryUIService is not null && !_isSubscribed)
            {
                _repositoryHistoryUIService.HistoryChanged += RepositoryHistoryUIService_HistoryChanged;
                _isSubscribed = true;
                refresh = true;
            }
        }
        else if (_repositoryHistoryUIService is not null && !_isSubscribed)
        {
            _repositoryHistoryUIService.HistoryChanged += RepositoryHistoryUIService_HistoryChanged;
            _isSubscribed = true;
        }

        if (refresh)
        {
            Controller.ClearCache();
            ShowRecentRepositories(reloadData: false);
        }
    }

    protected virtual void OnVisibleChanged(EventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        // Reset the search
        textBoxSearch.Text = string.Empty;
        textBoxSearch.Focus();
    }

    protected virtual void OnModuleChanged(GitModuleEventArgs args)
    {
        EventHandler<GitModuleEventArgs>? handler = GitModuleChanged;
        handler?.Invoke(this, args);
    }

    protected virtual bool ProcessDialogKey(WinFormsShims.Keys keyData)
    {
        if (keyData == WinFormsShims.Keys.Enter)
        {
            // .NET 5.0 introduced collapsible `ListViewGroup`s; the Avalonia repository groups expose their state directly.
            // Whenever the list of repos is collapsed but we still have a repo selected (and hidden), if we hit enter, the selected repo will
            // be opened. This should be a no-op instead, however, since we cannot visually tell what repo is selected. In Avalonia,
            // we can check the repository group's expanded state to fix this issue.
            if (listView1.SelectedItem is RepositoryListItem { Group.IsExpanded: false })
            {
                return true;
            }

            return TryOpenRepository(GetSelectedRepository());
        }

        return false;
    }

    private Control CreateRowCore(object? item)
    {
        // Avalonia templates the original owner-drawn ListView rows as native controls.
        // Avalonia clears a recycled ContentPresenter by invoking the typed template with
        // null before assigning the replacement item.
        if (item is null)
        {
            return new Border();
        }

        if (item is RepositoryGroupItem group)
        {
            Button actions = new()
            {
                Content = _groupActions.Text,
                Classes = { "dashboard-group-action" },
                HorizontalAlignment = HorizontalAlignment.Right,
                Tag = group,
            };
            actions.Click += listView1.RaiseGroupTaskLinkClick;

            // The native grouped tile ListView reserves a 21px header at 96 DPI,
            // with a 3px gap between groups (LVM_GETGROUPRECT, not bitmap offsets).
            Grid header = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                [!Grid.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsTransparentBrush"),
                Height = 21,
                Margin = new Thickness(0, listView1.Items.IndexOf(group) == 0 ? 0 : 3, 0, 0),
            };
            TextBlock caption = new()
            {
                Text = group.Name,
                Margin = new Thickness(10, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            };
            caption[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsNativeListGroupHeadingBrush");
            header.Children.Add(caption);
            Border rule = new()
            {
                Height = 1,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            rule[!Border.BackgroundProperty] = new DynamicResourceExtension("GitExtensionsNativeListGroupDividerBrush");
            Grid.SetColumn(rule, 1);
            header.Children.Add(rule);

            // The native Recent repositories header keeps its task link visible without a pointer.
            if (!group.IsRecentGroup)
            {
                actions.IsVisible = false;
                header.PointerEntered += (_, _) => actions.IsVisible = true;
                header.PointerExited += (_, _) => actions.IsVisible = false;
            }

            Grid.SetColumn(actions, 2);
            PathIcon arrow = new()
            {
                Width = 6,
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 2, 0),
                Data = StreamGeometry.Parse(group.IsExpanded ? "M0,0 L6,0 L3,3 Z" : "M0,0 L3,3 L0,6 Z"),
            };
            arrow[!PathIcon.ForegroundProperty] = new DynamicResourceExtension("GitExtensionsNativeListGroupHeadingBrush");
            ToggleButton toggle = new()
            {
                Classes = { "dashboard-group-toggle" },
                Theme = (ControlTheme)Resources["DashboardGroupActionTheme"]!,
                Content = arrow,
                Tag = group,
                IsChecked = group.IsExpanded,
                Height = 21,
                MinHeight = 0,
                MinWidth = 0,
                Padding = default,
                HorizontalContentAlignment = HorizontalAlignment.Right,
            };
            AutomationProperties.SetName(toggle, group.Name);
            toggle.IsCheckedChanged += (_, _) =>
            {
                group.IsExpanded = toggle.IsChecked == true;
                arrow.Data = StreamGeometry.Parse(group.IsExpanded ? "M0,0 L6,0 L3,3 Z" : "M0,0 L3,3 L0,6 Z");
                foreach (ListBoxItem container in listView1.GetVisualDescendants().OfType<ListBoxItem>())
                {
                    if (container.Content is RepositoryListItem repository && ReferenceEquals(repository.Group, group))
                    {
                        container.IsVisible = group.IsExpanded;
                    }
                }
            };
            Grid.SetColumnSpan(toggle, 3);
            header.Children.Add(toggle);
            actions.Margin = new Thickness(0, 0, arrow.Width + arrow.Margin.Right, 0);
            header.Children.Add(actions);
            return header;
        }

        RepositoryListItem repository = (RepositoryListItem)item;
        Image image = new()
        {
            // The source ImageList stream retains the authored 32px dashboard resource size.
            Width = imageList1[0].Size.Width,
            Height = imageList1[0].Size.Height,
            Margin = new Avalonia.Thickness(4, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid row = new()
        {
            // Native tile Bounds exclude 2px on either side and 1px above/below.
            // The owner-draw offsets below are relative to that inner rectangle.
            Classes = { "repository-tile-content" },
            Margin = new Thickness(2, 1),
            MinHeight = Math.Max(0, repository.TileSize.Height - 2),
            Width = Math.Max(0, repository.TileSize.Width - 4),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (!string.IsNullOrWhiteSpace(repository.Repository.Repo.Category))
        {
            row.Children.Add(new Image
            {
                Width = 16,
                Height = 16,
                Source = Images.Star,
                Margin = new Avalonia.Thickness(4 + image.Width - 12, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            });
        }

        // WinForms paints the category star before the folder so their overlapping pixels
        // retain the original layer order.
        row.Children.Add(image);

        TextBlock path = new()
        {
            FontFamily = new FontFamily(AppSettings.Font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size),
            FontStyle = AppSettings.Font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = AppSettings.Font.Bold ? FontWeight.Bold : FontWeight.Normal,
            Text = ShortenText(
                repository.Text,
                AppSettings.Font,
                (float)Math.Max(1, row.Width - 2 - image.Width - 2)),
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("DashboardRepositoryTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        // DrawItem advances by TextRenderer's measured height, not the Avalonia
        // TextBlock line box. Retain that source baseline algorithm for the branch.
        path.Height = WinFormsTextMeasurer.MeasureTextRenderer(path, repository.Text).Height;
        TextBlock branch = new()
        {
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("DashboardRepositoryBranchBrush"),
            FontFamily = new FontFamily(_secondaryFont.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(_secondaryFont.Size),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        StackPanel text = new()
        {
            Spacing = 1,
            Margin = new Avalonia.Thickness(4 + 2 + image.Width + 2, 6, 4, 0),
            Children =
            {
                path,
                branch,
            },
        };
        row.Children.Add(text);
        ToolTip.SetTip(row, repository.Repository.Repo.Path);
        ApplyMetadata();
        row.AttachedToVisualTree += (_, _) =>
        {
            repository.MetadataChanged += MetadataChanged;
            ApplyMetadata();
        };
        row.DetachedFromVisualTree += (_, _) => repository.MetadataChanged -= MetadataChanged;
        return row;

        void MetadataChanged(object? sender, EventArgs e) => ApplyMetadata();

        void ApplyMetadata()
        {
            branch.Text = repository.BranchName;
            branch.IsVisible = !string.IsNullOrWhiteSpace(repository.BranchName);
            image.Source = imageList1[repository.IsValid ? 0 : 1];
        }
    }

    private void SetAppearance(ref Color field, ref Brush brush, Color value, string role)
    {
        if (field == value)
        {
            return;
        }

        field = value;

        // WinForms repaints existing tiles without changing selection or repository data.
        // Replace the local resource so realized tiles react without changing other Dashboard instances.
        brush = AvaloniaThemeResources.DashboardBrush(role, value);
        if (role is "LinkForeground" or "Branch")
        {
            Resources[role == "Branch" ? "DashboardRepositoryBranchBrush" : "DashboardRepositoryTextBrush"] = brush;
        }

        InvalidateVisual();
    }

    private List<string> GetCategories()
    {
        return [.. GetRepositories()
            .Select(repository => repository.Category)
            .WhereNotNullOrWhiteSpace()
            .OrderBy(x => x)
            .Distinct()];
    }

    private IEnumerable<Repository> GetRepositories()
    {
        return listView1.Items
            .OfType<RepositoryListItem>()
            .Select(item => item.Repository.Repo);
    }

    private static SelectedRepositoryItem? GetSelectedRepositoryItem(MenuItem? menuItem)
    {
        // Retrieve the ContextMenuStrip that owns this MenuItem
        ContextMenu? contextMenu = menuItem?.FindLogicalAncestorOfType<ContextMenu>();

        // Get the control that is displaying this context menu
        SelectedRepositoryItem? selected = contextMenu?.Tag as SelectedRepositoryItem;
        if (string.IsNullOrWhiteSpace(selected?.Repository?.Path))
        {
            return null;
        }

        return selected;
    }

    private Repository? GetSelectedRepository()
    {
        if ((listView1.SelectedItems?.Count ?? 0) < 1)
        {
            return null;
        }

        Repository? selected = (listView1.SelectedItem as RepositoryListItem)?.Repository.Repo;
        if (string.IsNullOrWhiteSpace(selected?.Path))
        {
            return null;
        }

        return selected;
    }

    private RepositoryGroupItem GetTileGroup(Repository repository)
    {
        string category = string.IsNullOrWhiteSpace(repository.Category) ? string.Empty : repository.Category;
        RepositoryGroupItem? group = _groups.SingleOrDefault(x => GroupHeaderComparer.Equals(x.Name, category));
        if (group is null)
        {
            // Avalonia ListBox has no default ListView group; retain unmatched favorites as unheaded rows.
            group = new RepositoryGroupItem(category, isRecentGroup: false, repositoryCount: 0);
            _groups = [.. _groups, group];
        }

        return group;
    }

    private Size GetTileSize(
        IEnumerable<RecentRepoInfo> recentRepositories,
        IEnumerable<RecentRepoInfo> favouriteRepositories)
    {
        TextBlock primaryText = new()
        {
            FontFamily = new FontFamily(AppSettings.Font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(AppSettings.Font.Size),
            FontStyle = AppSettings.Font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = AppSettings.Font.Bold ? FontWeight.Bold : FontWeight.Normal,
        };
        TextBlock secondaryText = new()
        {
            FontFamily = new FontFamily(_secondaryFont.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(_secondaryFont.Size),
        };
        Size longestPath = recentRepositories.Union(favouriteRepositories)
            .Select(repository => WinFormsTextMeasurer.MeasureTextRenderer(primaryText, repository.Caption ?? repository.Repo.Path))
            .OrderByDescending(size => size.Width)
            .First();
        Size branchTextSize = WinFormsTextMeasurer.MeasureTextRenderer(secondaryText, "A");

        double width = AppSettings.RecentReposComboMinWidth;
        if (width < 1)
        {
            width = longestPath.Width + imageList1[0].Size.Width;
        }

        double height = longestPath.Height + (2 * branchTextSize.Height)
            + /* offset from top and bottom */ (2 * 2)
            + /* twice space between text */ (2 * 1);
        return new Size(Math.Ceiling(width + 50), Math.Ceiling(Math.Max(height, 50)));
    }

    private static void RepositoryContextAction(MenuItem? menuItem, Action<SelectedRepositoryItem> action)
    {
        SelectedRepositoryItem? selected = GetSelectedRepositoryItem(menuItem);
        if (selected is not null)
        {
            action(selected);
        }
    }

    private static string ShortenText(string text, Font font, float maxWidth)
    {
        const char ellipsis = '…';
        TextBlock measurement = new()
        {
            FontFamily = new FontFamily(font.Name),
            FontSize = AvaloniaFontSettings.ToDeviceIndependentPixels(font.Size),
            FontStyle = font.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontWeight = font.Bold ? FontWeight.Bold : FontWeight.Normal,
        };
        if (WinFormsTextMeasurer.MeasureTextRenderer(measurement, text).Width < maxWidth)
        {
            return text;
        }

        while (text.Length > 1
               && WinFormsTextMeasurer.MeasureTextRenderer(measurement, text + ellipsis).Width >= maxWidth)
        {
            text = text[..^1];
        }

        return text + ellipsis;
    }

    // Avalonia must finish dismissing the popup before entering the modal loop.
    private void PromptCategoryName(ContextMenu menu, List<string> categories, string? originalName, Action<string> applyName)
    {
        Func<bool> isCurrentOwner = CaptureCategoryActionOwner();
        MenuPopup.InvokeAfterClose(menu.Close, () =>
        {
            if (!isCurrentOwner())
            {
                return;
            }

            using FormDashboardCategoryTitle dialog = new(categories, originalName);
            if (dialog.ShowDialog(GetOwner()) == WinFormsShims.DialogResult.OK
                && dialog.Category is { } name && isCurrentOwner())
            {
                applyName(name);
            }
        });
    }

    private bool PromptUserConfirm(string question, string caption)
    {
        WinFormsShims.DialogResult dialogResult = MessageBoxes.Show(GetOwner(),
            question,
            caption,
            WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question,
            WinFormsShims.MessageBoxDefaultButton.Button2);

        return dialogResult == WinFormsShims.DialogResult.Yes;
    }

    private void UpdateCategoryName(string? originalName, string? newName, IReadOnlyList<Repository> repositories)
    {
        // Native dialogs can dispatch a Dashboard refresh. Apply the change to the offered rows.
        foreach (Repository repository in repositories.Where(r => r.Category == originalName))
        {
            ThreadHelper.JoinableTaskFactory.Run(() => Controller.AssignCategoryAsync(repository, newName));
        }

        ShowRecentRepositories();
    }

    private void contextMenuStrip_Closed(object? sender, EventArgs e)
    {
        _rightClickedItem = null;

        // Avalonia can close the popup during an ItemsSource reset; refresh after that reset finishes.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsLoaded)
            {
                ShowRecentRepositories();
            }
        });
    }

    private void contextMenuStrip_Opening(object? sender, CancelEventArgs e)
    {
        RepositoryListItem? selected = _rightClickedItem;
        if (selected is not null && !listView1.Items.Contains(selected))
        {
            selected = null;
        }

        tsmiOpenFolder.IsVisible = selected is not null;
        toolStripMenuItem1.IsVisible = selected is not null;
        tsmiCategories.IsVisible = selected is not null;
        toolStripMenuItem2.IsVisible = selected is not null;
        tsmiRemoveFromList.IsVisible = selected is not null;
        tsmiRemoveMissingReposFromList.IsVisible = _hasInvalidRepos;

        if (selected is null)
        {
            contextMenuStripRepository.Tag = null;
            e.Cancel = true;
            return;
        }

        // address a bug in context menu implementation
        // nested toolstrip items can't get source control
        // http://stackoverflow.com/questions/30534417/
        contextMenuStripRepository.Tag = new SelectedRepositoryItem(
            isFavourite: selected.Group != _lvgRecentRepositories,
            repository: selected.Repository.Repo);
    }

    private Control listView1_DrawItem(object? item)
    {
        // render anchor icon
        // render icon
        // render path
        // render branch
        // render category
        return CreateRowCore(item);
    }

    private void ListView1_GroupTaskLinkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RepositoryGroupItem group } button)
        {
            return;
        }

        contextMenuStripCategory.Tag = group;
        tsmiCategoryDelete.IsVisible = !group.IsRecentGroup;
        tsmiCategoryRename.IsVisible = !group.IsRecentGroup;
        tsmiCategoryClear.IsVisible = group.IsRecentGroup;

        // Avalonia opens a retained ContextMenu through its declared owner;
        // the clicked task is its placement target, not a different menu owner.
        contextMenuStripCategory.PlacementTarget = button;
        contextMenuStripCategory.Open();
    }

    private void listView1_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Control source
            || (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is not { DataContext: RepositoryListItem item } container)
        {
            return;
        }

        listView1.SelectedItem = item;
        if (e.GetCurrentPoint(container).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            // Avalonia menu items share their owning context menu instead of WinForms SourceControl.
            // Keep the clicked row so nested category actions resolve the same repository after recycling.
            _rightClickedItem = item;
        }
    }

    private void listView1_MouseClick(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left
            || e.Source is not Control source
            || (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is not { DataContext: RepositoryListItem })
        {
            return;
        }

        TryOpenRepository(GetSelectedRepository());
        e.Handled = true;
    }

    private void TextBoxSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        ShowRecentRepositories(reloadData: false);
    }

    private void TextBoxSearch_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // Open the first repo in the list
            Repository? repository = listView1.Items.OfType<RepositoryListItem>().FirstOrDefault()?.Repository.Repo;
            if (repository is null)
            {
                return;
            }

            TryOpenRepository(repository);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            listView1.Focus();
            e.Handled = true;
        }
    }

    private void listView1_MouseMove(object? sender, PointerEventArgs e)
    {
        HoveredItem = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
    }

    private void listView1_MouseLeave(object? sender, PointerEventArgs e)
    {
        HoveredItem = null;
    }

    private void listView1_GotFocus(object? sender, RoutedEventArgs e)
    {
        if (listView1.SelectedItem is null)
        {
            listView1.SelectedItem = listView1.Items.OfType<RepositoryListItem>().FirstOrDefault();
        }
    }

    private void listView1_KeyDown(object? sender, KeyEventArgs e)
    {
        if (ProcessDialogKey(KeysMapper.ToKeys(e)))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Up
                 && listView1.SelectedItem is RepositoryListItem selected
                 && listView1.Items.OfType<RepositoryListItem>().FirstOrDefault() == selected)
        {
            // Compare current item to the very first item to see if it's at the top
            textBoxSearch.Focus();
            listView1.SelectedItem = selected;
            e.Handled = true;
        }
    }

    private void mnuConfigure_Click(object? sender, RoutedEventArgs e)
    {
        using FormRecentReposSettings frm = new();
        WinFormsShims.DialogResult result = frm.ShowDialog(GetOwner());
        if (result == WinFormsShims.DialogResult.OK)
        {
            _repositoryHistoryUIService?.Invalidate();
            ShowRecentRepositories();
        }
    }

    private void RecentRepositoriesList_Load(object? sender, EventArgs e)
    {
        if (this.FindLogicalAncestorOfType<FormBrowse>() is not FormBrowse form)
        {
            return;
        }

        WinFormsControls.ToolStripMenuItem? dashboardMenu =
            form.FindControl<WinFormsControls.ToolStripMenuItem>("dashboardToolStripMenuItem");
        if (dashboardMenu is not null && !dashboardMenu.Items.Contains(mnuConfigure))
        {
            dashboardMenu.Items.Add(mnuConfigure);
        }

        Dispatcher.UIThread.Post(() => textBoxSearch.Focus(), DispatcherPriority.Loaded);
    }

    private void tsmiCategories_DropDownOpening(object? sender, EventArgs e)
    {
        if (sender != tsmiCategories)
        {
            return;
        }

        tsmiCategories.Items.Clear();
        List<string> categories = GetCategories();
        if (categories.Count > 0)
        {
            tsmiCategories.Items.Add(tsmiCategoryNone);
            foreach (string category in categories)
            {
                MenuItem item = new() { Header = category, Tag = category };
                item.Click += tsmiCategory_Click;
                tsmiCategories.Items.Add(item);
            }

            tsmiCategories.Items.Add(new Separator());
        }

        tsmiCategories.Items.Add(tsmiCategoryAdd);
        RepositoryContextAction(sender as MenuItem, selectedRepositoryItem =>
        {
            foreach (MenuItem item in tsmiCategories.Items.OfType<MenuItem>())
            {
                item.IsEnabled = item == tsmiCategoryAdd
                    || !Equals(item.Tag, selectedRepositoryItem.Repository.Category);
            }

            if (string.IsNullOrWhiteSpace(selectedRepositoryItem.Repository.Category) && categories.Count > 0)
            {
                tsmiCategoryNone.IsEnabled = false;
            }
        });
    }

    private void tsmiCategory_Click(object? sender, RoutedEventArgs e)
    {
        SelectedRepositoryItem? selectedRepositoryItem = GetSelectedRepositoryItem(sender as MenuItem);
        if (selectedRepositoryItem is null)
        {
            return;
        }

        string? category = (sender as MenuItem)?.Tag as string;
        ThreadHelper.JoinableTaskFactory.Run(() => Controller.AssignCategoryAsync(selectedRepositoryItem.Repository, category));
        ShowRecentRepositories();
    }

    private void tsmiCategoryAdd_Click(object? sender, RoutedEventArgs e)
    {
        RepositoryContextAction(sender as MenuItem, selectedRepositoryItem =>
        {
            PromptCategoryName(contextMenuStripRepository, GetCategories(), originalName: null, categoryName =>
            {
                ThreadHelper.JoinableTaskFactory.Run(() => Controller.AssignCategoryAsync(selectedRepositoryItem.Repository, categoryName));
                ShowRecentRepositories();
            });
        });
    }

    private void tsmiOpenFolder_Click(object? sender, RoutedEventArgs e)
        => RepositoryContextAction(sender as MenuItem, selectedRepositoryItem => OsShellUtil.OpenWithFileExplorer(selectedRepositoryItem.Repository.Path));

    private void tsmiRemoveFromList_Click(object? sender, RoutedEventArgs e)
    {
        RepositoryContextAction(sender as MenuItem, selectedRepositoryItem =>
        {
            ThreadHelper.JoinableTaskFactory.Run(() =>
                selectedRepositoryItem.IsFavourite
                    ? LocalRepositoryHistory.Manager.RemoveFavouriteAsync(selectedRepositoryItem.Repository.Path)
                    : LocalRepositoryHistory.Manager.RemoveRecentAsync(selectedRepositoryItem.Repository.Path));
            ShowRecentRepositories();
        });
    }

    private void tsmiRemoveMissingReposFromList_Click(object? sender, RoutedEventArgs e)
    {
        RepositoryContextAction(sender as MenuItem, _ =>
        {
            ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.RemoveInvalidRepositoriesAsync(Controller.IsValidGitWorkingDir));
            ShowRecentRepositories();
        });
    }

    private void tsmiCategoryRename_Click(object? sender, RoutedEventArgs e)
    {
        if (contextMenuStripCategory.Tag is not RepositoryGroupItem categoryGroup || !_groups.Contains(categoryGroup))
        {
            return;
        }

        string? originalName = categoryGroup.Name;
        List<string> categories = GetCategories();
        categories.Remove(originalName!);

        Repository[] repositories = [.. GetRepositories()];
        PromptCategoryName(contextMenuStripCategory, categories, originalName,
            newName => UpdateCategoryName(originalName, newName, repositories));
    }

    private void tsmiCategoryDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (contextMenuStripCategory.Tag is not RepositoryGroupItem categoryGroup || !_groups.Contains(categoryGroup))
        {
            return;
        }

        string? name = categoryGroup.Name;
        string question = string.Format(_deleteCategoryQuestion.Text, name, categoryGroup.RepositoryCount);
        Repository[] repositories = [.. GetRepositories()];
        Func<bool> isCurrentOwner = CaptureCategoryActionOwner();
        if (!PromptUserConfirm(question, _deleteCategoryCaption.Text) || !isCurrentOwner())
        {
            return;
        }

        UpdateCategoryName(name, null, repositories);
    }

    private void tsmiCategoryClear_Click(object? sender, RoutedEventArgs e)
    {
        List<Repository> repositories = [.. GetRepositories()];
        string question = string.Format(_clearRecentCategoryQuestion.Text, repositories.Count);
        Func<bool> isCurrentOwner = CaptureCategoryActionOwner();
        if (!PromptUserConfirm(question, _clearRecentCategoryCaption.Text) || !isCurrentOwner())
        {
            return;
        }

        foreach (Repository repository in repositories)
        {
            ThreadHelper.JoinableTaskFactory.Run(
                () => LocalRepositoryHistory.Manager.RemoveRecentAsync(repository.Path));
        }

        ShowRecentRepositories();
    }

    // The native modal loop can detach and reattach the Dashboard before a confirmation returns.
    private Func<bool> CaptureCategoryActionOwner()
    {
        TopLevel? owner = TopLevel.GetTopLevel(this);
        long version = _categoryActionOwnerVersion;
        return () => owner is not null && _categoryActionOwnerVersion == version && IsEffectivelyVisible
            && ReferenceEquals(TopLevel.GetTopLevel(this), owner);
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        string[] fileNameArray = GetDroppedFileNames(e.DataTransfer);
        if (fileNameArray.Length != 1)
        {
            return;
        }

        string dir = fileNameArray[0];
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            IGitExecutorProvider executorProvider = ServiceProvider.GetRequiredService<IGitExecutorProvider>();
            GitModule module = new(executorProvider, dir);
            if (!module.IsValidGitWorkingDir())
            {
                MessageBoxes.Show(GetOwner(), TranslatedStrings.DirectoryInvalidRepository,
                    _cannotOpenTheFolder.Text, WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Exclamation, WinFormsShims.MessageBoxDefaultButton.Button1);
                return;
            }

            OnModuleChanged(new GitModuleEventArgs(module));
        }
    }

    // Avalonia supplies the source's permitted effects on each drag event; reject invalid paths explicitly.
    private static void OnDragEnter(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        string[] fileNameArray = GetDroppedFileNames(e.DataTransfer);

        if (fileNameArray.Length != 1)
        {
            return;
        }

        string dir = fileNameArray[0];
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            // Allow drop (copy, not move) folders
            e.DragEffects = DragDropEffects.Copy;
        }
    }

    private static string[] GetDroppedFileNames(IDataTransfer dataTransfer)
    {
        // Avalonia exposes native dropped paths as storage items instead of a FileDrop string array.
        return [.. (dataTransfer.TryGetFiles() ?? [])
            .Select(file => file.TryGetLocalPath())
            .OfType<string>()];
    }

    /// <summary>
    /// Tries to open the currently selected repository
    /// </summary>
    /// <returns>False if no repo is selected, true otherwise</returns>
    private bool TryOpenRepository(Repository? repository)
    {
        if (repository is null)
        {
            return false;
        }

        if (Controller.IsValidGitWorkingDir(repository.Path))
        {
            IGitExecutorProvider executorProvider = ServiceProvider.GetRequiredService<IGitExecutorProvider>();
            OnModuleChanged(new GitModuleEventArgs(new GitModule(executorProvider, repository.Path)));
            return true;
        }

        if (Controller.RemoveInvalidRepository(repository.Path))
        {
            ShowRecentRepositories();
            return true;
        }

        return true;
    }

    private void ListView1_ContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        bool isHeader = e.Index >= 0
            && e.Index < listView1.ItemCount
            && listView1.Items[e.Index] is RepositoryGroupItem;
        e.Container.IsEnabled = true;
        e.Container.IsVisible = listView1.Items[e.Index] is not RepositoryListItem { Group.IsExpanded: false };
        e.Container.Focusable = !isHeader;
        e.Container.Classes.Set("repository-group", isHeader);
        e.Container.Classes.Set("repository-tile", !isHeader);
        if (e.Container is ListBoxItem container)
        {
            RepositoryListItem? repository = listView1.Items[e.Index] as RepositoryListItem;
            container.Width = repository?.TileSize.Width ?? double.NaN;
            container.HorizontalAlignment = isHeader ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }
    }

    private void RepositoryHistoryUIService_HistoryChanged(object? sender, EventArgs e)
        => this.InvokeAndForget(() =>
        {
            if (!_isSubscribed || (sender is not null && !ReferenceEquals(sender, _repositoryHistoryUIService)))
            {
                return Task.CompletedTask;
            }

            Controller.ClearCache();
            ShowRecentRepositories(reloadData: false);
            return Task.CompletedTask;
        });

    private WinFormsShims.IWin32Window? GetOwner()
        => this.FindAncestorOfType<Window>() as WinFormsShims.IWin32Window;

    internal sealed class RepositoryListItem(
        string text,
        RecentRepoInfo repository,
        bool isFavourite,
        Size tileSize,
        RepositoryGroupItem group)
    {
        public string Text { get; } = text;

        public RecentRepoInfo Repository { get; } = repository;

        public bool IsFavourite { get; } = isFavourite;

        public Size TileSize { get; } = tileSize;

        public RepositoryGroupItem Group { get; } = group;

        public string BranchName { get; private set; } = string.Empty;

        public bool IsValid { get; private set; } = true;

        public event EventHandler? MetadataChanged;

        public void SetMetadata(string branchName, bool isValid)
        {
            BranchName = branchName;
            IsValid = isValid;
            MetadataChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal sealed class RepositoryGroupItem(string name, bool isRecentGroup, int repositoryCount)
    {
        public string Name { get; } = name;

        public bool IsRecentGroup { get; } = isRecentGroup;

        public int RepositoryCount { get; set; } = repositoryCount;

        public bool IsExpanded { get; set; } = true;
    }
}
