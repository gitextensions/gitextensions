using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Gpg;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Host;
using GitExtensions.Platform.Terminal;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI.Avatars;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.Menus;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.HelperDialogs;
using GitUI.Infrastructure.Telemetry;
using GitUI.LeftPanel;
using GitUI.Models;
using GitUI.Properties;
using GitUI.ScriptsEngine;
using GitUI.Shells;
using GitUI.Theming;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft;
using Microsoft.VisualStudio.Threading;

using ResourceManager;
using ResourceManager.CommitDataRenders;
using ResourceManager.Hotkey;
using Keys = GitExtensions.Shims.WinForms.Keys;
using DrawingColor = System.Drawing.Color;
using KnownColor = System.Drawing.KnownColor;
using WinFormsShims = GitExtensions.Shims.WinForms;
using SourceControls = GitUI.Compat.WinFormsControls;

namespace GitUI.CommandsDialogs;

public partial class FormBrowse : GitModuleForm, IBrowseRepo
{
    private const int VerticalScrollBarWidthAt96Dpi = 17;

    /*
        MENUS
        ═════
                ABEFGIJKLMOQUWXYZ
            C   Commands
            D   Dashboard
            H   Help
            N   Navigate (inserted by FormBrowseMenus)
            P   Plugins
            R   Repository
            S   Start
            T   Tools
            V   View (inserted by FormBrowseMenus)
                GitHub (inserted dynamically)

        START menu
        ══════════
                ABDEGHIJKMNPQSTUVWYZ
            C   Create new repository...
            F   Favorite repositories
            L   Clone repository...
            O   Open...
            R   Recent repositories
            X   Exit

        DASHBOARD menu
        ══════════════
            R   Refresh
            S   Recent repositories settings

        REPOSITORY menu
        ═══════════════
                DFHJLNPQVYZ
            A   Edit .gitattributes
            B   Synchronize all submodules
            C   Close (go to Dashboard)
            E   Edit .git/info/exclude
            G   Git maintenance
            I   Edit .gitignore
            K   Sparse Working Copy
            M   Edit .mailmap
            O   Repository settings
            R   Refresh
            S   Manage submodules...
            T   Remote repositories...
            U   Update all submodules
            W   Worktrees
            X   File Explorer

        REPOSITORY ▷ WORKTREES submenu
        ══════════════════════════════
            C   Create a worktree...
            M   Manage worktrees...

        REPOSITORY ▷ GIT MAINTENANCE submenu
        ════════════════════════════════════
            C   Compress git database
            R   Recover lost objects...
            D   Delete index.lock
            E   Edit .git/config

        COMMANDS menu
        ═════════════
                JQXZ
            /   Pull/Fetch...
            A   Apply patch...
            B   Create branch...
            C   Commit...
            D   Delete tag...
            E   Rebase...
            F   Format patch...
            G   Show reflog...
            H   View patch file...
            I   Bisect...
            K   Checkout branch...
            L   Delete branch...
            M   Merge branches...
            N   Manage stashes...
            O   Checkout revision...
            P   Push...
            R   Reset changes...
            S   Solve merge conflicts...
            T   Create tag...
            U   Undo last commit
            V   Archive revision...
            W   Clean working directory...
            Y   Cherry pick...

        GITHUB (Repository hosts) menu
        ══════════════════════════════
                BDEGHIJKLMNOQRSTUVWXYZ
            A   Add upstream remote
            C   Create pull requests...
            F   Fork/Clone repository
            P   View pull requests...

        PLUGINS menu
        ════════════
            S   Plugin Settings

        TOOLS menu
        ══════════
                ADEFHIJLMNOQRTUVWXYZ
            B   Git bash
            C   Git command log
            G   Git GUI
            K   GitK
            P   PuTTY
            S   Settings

        HELP menu
        ═════════
                BEFGHIJKLNOPQSVWXZ
            A   About
            C   Changelog
            D   Donate
            M   User manual
            R   Report an issue
            T   Translate
            U   Check for updates
            Y   Yes, I allow telemetry
    */
    private readonly TranslationString _closeAll = new("Close all windows");
    private readonly TranslationString _noSubmodulesPresent = new("No submodules");
    private readonly TranslationString _topProjectModuleFormat = new("Top project: {0}");
    private readonly TranslationString _superprojectModuleFormat = new("Superproject: {0}");
    private readonly TranslationString _goToSuperProject = new("Go to superproject");
    private readonly TranslationString _indexLockCantDelete = new("Failed to delete index.lock");
    private readonly TranslationString _loading = new("Loading...");
    private readonly TranslationString _noReposHostPluginLoaded = new("No repository host plugin loaded.");
    private readonly TranslationString _noReposHostFound = new("Could not find any relevant repository hosts for the currently open repository.");
    private readonly TranslationString _updateCurrentSubmodule = new("Update current submodule");
    private readonly TranslationString _pullFetch = new("Fetch");
    private readonly TranslationString _pullFetchAll = new("Fetch all");
    private readonly TranslationString _pullFetchPruneAll = new("Fetch and prune all");
    private readonly TranslationString _pullMerge = new("Pull - merge");
    private readonly TranslationString _pullRebase = new("Pull - rebase");
    private readonly TranslationString _pullOpenDialog = new("Open pull dialog");
    private readonly TranslationString _buildReportTabCaption = new("Build Report");
    private readonly TranslationString _consoleTabCaption = new("Console");
    private readonly TranslationString _outputHistoryTabCaption = new("Output");
    private readonly TranslationString _commitButtonText = new("Commit");
    private readonly TranslationString _undoLastCommitText = new("You will still be able to find all the commit's changes in the staging area\n\nDo you want to continue?");
    private readonly TranslationString _undoLastCommitCaption = new("Undo last commit");

    private readonly uint _closeAllMessage = WindowsCloseRequests.RegisterMessage();

    // Avalonia's designer constructs views before the application initializes ThreadHelper.
    private readonly TaskManager _loadOperations = GitUI.Compat.DesignTimeTaskManager.Create();
    private readonly SplitterManager? _splitterManager;
    private readonly GitStatusMonitor? _gitStatusMonitor;
    private FormBrowseMenus? _formBrowseMenus;
    private readonly IGpgInfoProvider? _controller;
    private readonly CancellationTokenSequence _gpgInfoSequence = new();
    private readonly IUpdateCheckService? _updateCheckService;
    private readonly ICommitDataManager _commitDataManager;
    private readonly IAppTitleGenerator? _appTitleGenerator;
    private readonly CancellationTokenSource _loadOperationsCancellationTokenSource = new();

    // The native toolbar may have multiple asynchronous stash counts in flight.
    private long _stashCountRequestVersion;

    private readonly IAheadBehindDataProvider? _aheadBehindDataProvider;
    private readonly IWindowsJumpListManager? _windowsJumpListManager;
    private readonly ISubmoduleStatusProvider? _submoduleStatusProvider;

    // Native submodule windows share the process, with separate status and cancellation state.
    private readonly bool _ownsSubmoduleStatusProvider;
    private readonly IScriptsManager? _scriptsManager;

    // The source adds SystemInformation.VerticalScrollBarWidth (17 pixels at 96 DPI) to its
    // 490-pixel content width. Avalonia DIPs are the same 96-DPI design units.
    // enough to fit CommitInfoHeader in most cases, when the width is (avatar + commit hash)
    private GridLength _commitInfoWidth = new(490 + VerticalScrollBarWidthAt96Dpi);
    private GpgInfo? _gpgInfo;
    private GitRevision? _gpgInfoLoadingRevision;
    private GitRevision? _gpgInfoRevision;
    private GridLength _leftPanelWidth = new(260);
    private GridLength _splitViewBottomHeight = new(1, GridUnitType.Star);
    private GridLength _splitViewTopHeight = new(211);
    private Action? _refreshRightSplitSize;
    private Action<double, double>? _setRightSplitReference;
    private bool _gpgInfoLoaded;
    private bool _hasRuntimeCommands;
    private int _gpgInfoLoadVersion;
    private readonly IRepositoryHistoryUIService? _repositoryHistoryUIService;
    private readonly IConsoleEmulatorsRegistry? _consoleEmulatorsRegistry;
    private List<MenuItem>? _currentSubmoduleMenuItems;
    private readonly FormBrowseDiagnosticsReporter _formBrowseDiagnosticsReporter;
    private BuildReportTabPageExtension? _buildReportTabPageExtension;
    private readonly IShellProvider _shellProvider = new ShellProvider();

    private readonly Lazy<WorktreeListProvider> _workTreeListProvider;

    // Supersedes the wait for the worktree refresh requested by a previous dropdown opening.
    private readonly CancellationTokenSequence _worktreesDropDownSequence = new();

    private IConsoleShellRunner? _terminal;
    private Dashboard? _dashboard;
    private bool _isFileHistoryMode;
    private bool _fileBlameHistoryLeftPanelStartupState;
    private TabItem? _consoleTabPage;
    private OutputHistoryControllerBase? _outputHistoryController;

    private readonly Dictionary<IBrush, TaskbarIcon> _overlayIconByBrush = [];

    // The twin's named status handlers replace the original constructor closure that held the last overlay brush.
    private IBrush? _lastBrush;
    private KeyModifiers _pushActivationModifiers;

    private UpdateTargets _selectedRevisionUpdatedTargets = UpdateTargets.None;

    public RevisionGridControl RevisionGridControl => RevisionGrid;

    public FormBrowse()
    {
        _workTreeListProvider = new(() => new WorktreeListProvider(() => Module));
        _commitDataManager = new CommitDataManager(() => Module);
        _commitDataManager.RevisionDetailsLoaded += (_, _) => RevisionGrid.InvalidateVisual();
        InitializeComponent();
        WindowsCloseRequests.Install(this, WndProc);
        commitInfoBelowHost.SizeChanged += CommitInfoHost_SizeChanged;
        commitInfoLeftHost.SizeChanged += CommitInfoHost_SizeChanged;
        commitInfoRightHost.SizeChanged += CommitInfoHost_SizeChanged;
        toolStripSplitStash.Content = string.Empty;
        _formBrowseMenus = new FormBrowseMenus(mainMenuStrip);
        _formBrowseDiagnosticsReporter = new FormBrowseDiagnosticsReporter(this);
        InitializeWorkspaceLayout();
        InitializeToolbarOverflow();
        InitializeComplete();
        InitMenusAndToolbars(revFilter: null, pathFilter: null);
        InitializeToolbarsMenus();
    }

    /// <summary>
    /// Open Browse - main GUI including dashboard.
    /// </summary>
    /// <param name="commands">The commands in the current form.</param>
    /// <param name="args">The start up arguments.</param>
    public FormBrowse(IGitUICommands commands, BrowseArguments args)
#pragma warning disable CS0618 // Type or member is obsolete
        : this(commands, args, new AppSettingsPath("FormBrowse.Avalonia"))
#pragma warning restore CS0618 // Type or member is obsolete
    {
    }

    [Obsolete("Test only!")]
    internal FormBrowse(IGitUICommands commands, BrowseArguments args, SettingsSource settingsSource)
        : base(commands, enablePositionRestore: true)
    {
        _workTreeListProvider = new(() => new WorktreeListProvider(() => Module));
        _commitDataManager = new CommitDataManager(() => Module);
        _commitDataManager.RevisionDetailsLoaded += (_, _) => RevisionGrid.InvalidateVisual();
        InitializeComponent();
        WindowsCloseRequests.Install(this, WndProc);
        toolStripSplitStash.Content = string.Empty;
        _formBrowseMenus = new FormBrowseMenus(mainMenuStrip);
        _formBrowseDiagnosticsReporter = new FormBrowseDiagnosticsReporter(this);

        _hasRuntimeCommands = true;
        _shellProvider = commands.GetService(typeof(IShellProvider)) as IShellProvider ?? _shellProvider;
        _isFileHistoryMode = args.IsFileHistoryMode;
        _appTitleGenerator = commands.GetRequiredService<IAppTitleGenerator>();
        _windowsJumpListManager = commands.GetService(typeof(IWindowsJumpListManager)) as IWindowsJumpListManager;
        _scriptsManager = UICommands.GetService(typeof(IScriptsManager)) as IScriptsManager;
        Func<ISubmoduleStatusProvider>? createSubmoduleStatusProvider =
            UICommands.GetService(typeof(Func<ISubmoduleStatusProvider>)) as Func<ISubmoduleStatusProvider>;
        _ownsSubmoduleStatusProvider = createSubmoduleStatusProvider is not null;
        _submoduleStatusProvider = createSubmoduleStatusProvider?.Invoke()
            ?? UICommands.GetService(typeof(ISubmoduleStatusProvider)) as ISubmoduleStatusProvider;
        if (_submoduleStatusProvider is not null)
        {
            _submoduleStatusProvider.StatusUpdating += SubmoduleStatusProvider_StatusUpdating;
            _submoduleStatusProvider.StatusUpdated += SubmoduleStatusProvider_StatusUpdated;
        }

        _updateCheckService = UICommands.GetService(typeof(IUpdateCheckService)) as IUpdateCheckService;
        _repositoryHistoryUIService = UICommands.GetService(typeof(IRepositoryHistoryUIService)) as IRepositoryHistoryUIService;
        fileToolStripMenuItem.Initialize(() => UICommands);
        fileToolStripMenuItem.GitModuleChanged += SetGitModule;
        fileToolStripMenuItem.RecentRepositoriesCleared += fileToolStripMenuItem_RecentRepositoriesCleared;
        helpToolStripMenuItem.Initialize(() => UICommands);
        toolsToolStripMenuItem.Initialize(() => UICommands);
        toolsToolStripMenuItem.SettingsChanged += toolsToolStripMenuItem_SettingsChanged;
        RevisionGrid.UICommandsSource = this;
        RevisionInfo.UICommandsSource = this;
        RevisionGrid.ShowBuildServerInfo = true;
        revisionDiff.UICommandsSource = this;
        fileTree.UICommandsSource = this;
        notificationBarBisectInProgress.UICommandsSource = this;
        notificationBarGitActionInProgress.UICommandsSource = this;
        _consoleEmulatorsRegistry = UICommands.GetService(typeof(IConsoleEmulatorsRegistry)) as IConsoleEmulatorsRegistry;
        _controller = new GpgInfoProvider(new GitGpgController(() => Module));
        _aheadBehindDataProvider = new AheadBehindDataProvider(() => Module.GitExecutable);
        RevisionGrid.SetAheadBehindDataProvider(_aheadBehindDataProvider);
        repoObjectsTree.BindSubmoduleStatusProvider(_submoduleStatusProvider);
        repoObjectsTree.Initialize(_aheadBehindDataProvider, RevisionGrid.SetAndApplyBranchFilter, RevisionGrid, RevisionGrid);
        RevisionGrid.SuspendRefreshRevisions();

        ToolStripFilters.Bind(() => Module, RevisionGrid);
        revisionDiff.Bind(RevisionGrid, RevisionGrid, fileTree, () => RevisionGrid.CurrentFilter.PathFilter, RefreshGitStatusMonitor);
        fileTree.Bind(RevisionGrid, RevisionGrid, revisionFileTree: null, () => RevisionGrid.CurrentFilter.PathFilter, RefreshGitStatusMonitor, requestBlame: _isFileHistoryMode);
        _splitterManager = new(settingsSource);
        InitRevisionGrid(args.SelectedId, args.FirstId, args.IsFileHistoryMode);

        InitCommitDetails();
        RevisionInfo.CommandClicked += RevisionInfo_CommandClicked;
        CommitInfoTabControl.SelectionChanged += CommitInfoTabControl_SelectedIndexChanged;

        refreshToolStripMenuItem.Click += RefreshToolStripMenuItemClick;
        refreshDashboardToolStripMenuItem.Click += RefreshDashboardToolStripMenuItemClick;
        fileExplorerToolStripMenuItem.Click += FileExplorerToolStripMenuItemClick;
        manageRemoteRepositoriesToolStripMenuItem1.Click += ManageRemoteRepositoriesToolStripMenuItemClick;
        manageSubmodulesToolStripMenuItem.Click += ManageSubmodulesToolStripMenuItemClick;
        updateAllSubmodulesToolStripMenuItem.Click += UpdateAllSubmodulesToolStripMenuItemClick;
        synchronizeAllSubmodulesToolStripMenuItem.Click += SynchronizeAllSubmodulesToolStripMenuItemClick;
        manageWorktreeToolStripMenuItem.Click += manageWorktreeToolStripMenuItem_Click;
        compressGitDatabaseToolStripMenuItem.Click += CompressGitDatabaseToolStripMenuItemClick;
        recoverLostObjectsToolStripMenuItem.Click += recoverLostObjectsToolStripMenuItemClick;
        deleteIndexLockToolStripMenuItem.Click += deleteIndexLockToolStripMenuItem_Click;
        editLocalGitConfigToolStripMenuItem.Click += EditLocalGitConfigToolStripMenuItemClick;
        repoSettingsToolStripMenuItem.Click += RepoSettingsToolStripMenuItemClick;
        editgitignoreToolStripMenuItem1.Click += EditGitignoreToolStripMenuItem1Click;
        editgitinfoexcludeToolStripMenuItem.Click += EditGitInfoExcludeToolStripMenuItemClick;
        editGitAttributesToolStripMenuItem.Click += editGitAttributesToolStripMenuItem_Click;
        editmailmapToolStripMenuItem.Click += EditMailMapToolStripMenuItemClick;
        menuitemSparse.Click += menuitemSparseWorkingCopy_Click;
        closeToolStripMenuItem.Click += CloseToolStripMenuItemClick;
        commitToolStripMenuItem.Click += CommitToolStripMenuItemClick;
        undoLastCommitToolStripMenuItem.Click += undoLastCommitToolStripMenuItem_Click;
        pushToolStripMenuItem.Click += PushToolStripMenuItemClick;
        resetToolStripMenuItem.Click += ResetToolStripMenuItem_Click;
        cleanupToolStripMenuItem.Click += CleanupToolStripMenuItemClick;
        checkoutBranchToolStripMenuItem.Click += CheckoutBranchToolStripMenuItemClick;
        branchToolStripMenuItem.Click += CreateBranchToolStripMenuItemClick;
        deleteBranchToolStripMenuItem.Click += DeleteBranchToolStripMenuItemClick;
        pullToolStripMenuItem.Click += PullToolStripMenuItemClick;
        mergeBranchToolStripMenuItem.Click += MergeBranchToolStripMenuItemClick;
        rebaseToolStripMenuItem.Click += RebaseToolStripMenuItemClick;
        runMergetoolToolStripMenuItem.Click += RunMergetoolToolStripMenuItemClick;
        tagToolStripMenuItem.Click += TagToolStripMenuItemClick;
        deleteTagToolStripMenuItem.Click += DeleteTagToolStripMenuItemClick;
        cherryPickToolStripMenuItem.Click += CherryPickToolStripMenuItemClick;
        archiveToolStripMenuItem.Click += ArchiveToolStripMenuItemClick;
        checkoutToolStripMenuItem.Click += CheckoutToolStripMenuItemClick;
        bisectToolStripMenuItem.Click += BisectClick;
        stashToolStripMenuItem.Click += StashToolStripMenuItemClick;
        toolStripMenuItemReflog.Click += toolStripMenuItemReflog_Click;
        formatPatchToolStripMenuItem.Click += FormatPatchToolStripMenuItemClick;
        applyPatchToolStripMenuItem.Click += ApplyPatchToolStripMenuItemClick;
        patchToolStripMenuItem.Click += PatchToolStripMenuItemClick;
        _forkCloneRepositoryToolStripMenuItem.Click += _forkCloneMenuItem_Click;
        _viewPullRequestsToolStripMenuItem.Click += _viewPullRequestsToolStripMenuItem_Click;
        _createPullRequestsToolStripMenuItem.Click += _createPullRequestToolStripMenuItem_Click;
        _addUpstreamRemoteToolStripMenuItem.Click += _addUpstreamRemoteToolStripMenuItem_Click;
        pluginSettingsToolStripMenuItem.Click += PluginSettingsToolStripMenuItemClick;
        RefreshButton.Click += RefreshToolStripMenuItemClick;
        toggleLeftPanel.Click += toggleLeftPanel_Click;
        InitializeWorkspaceLayout();
        InitializeOutputHistory();
        SetSplitterPositions();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, FormBrowse_DragEnter);
        DragDrop.AddDragOverHandler(this, FormBrowse_DragEnter);
        DragDrop.AddDropHandler(this, FormBrowse_DragDrop);
        branchSelect.Click += CurrentBranchClick;
        BranchSelectFlyout.Opening += CurrentBranchDropDownOpening;
        branchSelect.AddHandler(
            PointerReleasedEvent,
            branchSelect_MouseUp,
            RoutingStrategies.Tunnel);
        toolStripWorktrees.Click += toolStripWorktrees_ButtonClick;
        WorktreeFlyout.Opening += toolStripWorktrees_DropDownOpening;
        toolStripButtonLevelUp.Click += toolStripButtonLevelUp_ButtonClick;
        InitializeToolbarOverflow();
        toolStripButtonPull.Click += ToolStripButtonPullClick;
        toolStripButtonPush.Click += ToolStripButtonPushClick;
        InitializePushActivationModifiers();
        toolStripButtonCommit.Click += CommitToolStripMenuItemClick;
        toolStripSplitStash.Click += ToolStripSplitStashButtonClick;
        toolStripFileExplorer.Click += FileExplorerToolStripMenuItemClick;
        userShell.Click += userShell_Click;
        EditSettings.Click += OnShowSettingsClick;
        pullToolStripMenuItem1.Click += pullToolStripMenuItem1_Click;
        mergeToolStripMenuItem.Click += mergeToolStripMenuItem_Click;
        rebaseToolStripMenuItem1.Click += rebaseToolStripMenuItem1_Click;
        fetchToolStripMenuItem.Click += fetchToolStripMenuItem_Click;
        fetchAllToolStripMenuItem.Click += fetchAllToolStripMenuItem_Click;
        fetchPruneAllToolStripMenuItem.Click += fetchPruneAllToolStripMenuItem_Click;
        stashChangesToolStripMenuItem.Click += StashChangesToolStripMenuItemClick;
        stashStagedToolStripMenuItem.Click += StashStagedToolStripMenuItemClick;
        stashPopToolStripMenuItem.Click += StashPopToolStripMenuItemClick;
        manageStashesToolStripMenuItem.Click += ManageStashesToolStripMenuItemClick;
        createAStashToolStripMenuItem.Click += CreateStashToolStripMenuItemClick;

        _gitStatusMonitor = new GitStatusMonitor(this, () => WindowState == WindowState.Minimized);
        _gitStatusMonitor.GitStatusMonitorStateChanged += GitStatusMonitorStateChanged;
        _gitStatusMonitor.GitWorkingDirectoryStatusChanged += GitWorkingDirectoryStatusChanged;

        InitializeComplete();
        _NO_TRANSLATE_WorkingDir.Initialize(() => UICommands,
            _repositoryHistoryUIService ?? throw new InvalidOperationException($"{nameof(IRepositoryHistoryUIService)} is not registered."),
            fileToolStripMenuItem, closeToolStripMenuItem);
        HotkeysEnabled = true;
        LoadHotkeys(HotkeySettingsName);
        SetShortcutKeyDisplayStringsFromHotkeySettings();
        _NO_TRANSLATE_WorkingDir.RefreshShortcutKeys(Hotkeys);
        ToolStripFilters.RefreshBrowseDialogShortcutKeys(Hotkeys ?? []);
        IReadOnlyList<HotkeyCommand> revisionGridHotkeys = UICommands
            .GetRequiredService<IHotkeySettingsLoader>()
            .LoadHotkeys(RevisionGridControl.HotkeySettingsName);
        ToolStripFilters.RefreshRevisionGridShortcutKeys(revisionGridHotkeys);
        RevisionGrid.RefreshMenuShortcutKeys(revisionGridHotkeys);

        // The toolstrip and menu items must be initialised after InitializeComplete
        // which invokes the translation logic and applies the current language to the components.
        InitMenusAndToolbars(args.RevFilter, args.PathFilter.ToPosixPath());
        InitializeToolbarsMenus();
        LoadUserMenu();

        RevisionGrid.ResumeRefreshRevisions();

        // Application is init, the repo related operations are triggered in InternalInitialize()
        RevisionGrid.OnRepositoryChanged();
        if (Module.IsValidGitWorkingDir())
        {
            RefreshRevisions();
        }
        else
        {
            InternalInitialize();
        }
    }

    private void LoadUserMenu()
    {
        ReloadScriptHotkeys();
        for (int i = ToolStripScripts.Items.Count - 1; i >= 0; i--)
        {
            if (ToolStripScripts.Items[i].Tag as string == "userscript")
            {
                ToolStripScripts.Items.RemoveAt(i);
            }
        }

        if (_scriptsManager is null)
        {
            ToolStripScripts.GripVisible = false;
            return;
        }

        IReadOnlyList<HotkeyCommand> hotkeys = UICommands
            .GetRequiredService<IHotkeySettingsLoader>()
            .LoadHotkeys(FormSettings.HotkeySettingsName);
        foreach (ScriptInfo script in _scriptsManager.GetScripts()
                     .Where(script => script.Enabled && script.OnEvent == ScriptEvent.ShowInUserMenuBar))
        {
            IconButton button = new()
            {
                // store scriptname
                Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(script.Name ?? string.Empty),
                Icon = script.GetIcon(),
                Tag = "userscript",
            };
            button.Classes.Add("gitextensions-toolbar-button");
            NativeToolStrip.SetItemUseNativeButtonSize(button, true);
            KeyGesture? gesture = KeysMapper.ToKeyGesture(
                hotkeys.FirstOrDefault(hotkey => hotkey.Name == script.GetDisplayName())?.KeyData);
            ToolTip.SetTip(button, gesture is null ? script.Name : $"{script.Name} ({gesture})");
            button.Click += (_, _) => ExecuteCommand(script.HotkeyCommandIdentifier);

            // add to toolstrip
            ToolStripScripts.Children.Add(button);
        }

        ToolStripScripts.GripVisible = ToolStripScripts.Items.Any(item => item.Tag as string == "userscript");
    }

    private void InitializeToolbarOverflow()
    {
        ToolStripMain.PreferredSizeChanged += (_, _) => UpdateMainToolbarOverflow();
        foreach (Control toolbar in new Control[] { ToolStripMain, ToolStripFilters })
        {
            toolbar.PropertyChanged += (_, args) =>
            {
                if (args.Property == IsVisibleProperty)
                {
                    // Hidden wrapper grids can retain a zero measure constraint; the source
                    // owners notify their actual ToolStripPanel when visibility is restored.
                    _topPanel.InvalidateMeasure();
                }
            };
        }

        _NO_TRANSLATE_WorkingDir.PropertyChanged += (_, args) =>
        {
            if (args.Property == WidthProperty)
            {
                NativeToolStrip.SetItemAutoSize(_NO_TRANSLATE_WorkingDir, double.IsNaN(_NO_TRANSLATE_WorkingDir.Width));
            }
        };
        NativeToolStrip.SetItemAutoSize(_NO_TRANSLATE_WorkingDir, double.IsNaN(_NO_TRANSLATE_WorkingDir.Width));

        // The filter strip owns item-by-item overflow. ToolStripPanel supplies the
        // remaining row width without clipping items or moving the whole toolbar.
    }

    private void UpdateMainToolbarOverflow()
    {
        double preferredWidth = ToolStripMain.PreferredSize.Width;
        double preferredHeight = Math.Max(25, ToolStripMain.PreferredSize.Height);
        if (_topPanel.MainPreferredWidth != preferredWidth || _topPanel.MainPreferredHeight != preferredHeight)
        {
            _topPanel.MainPreferredWidth = preferredWidth;
            _topPanel.MainPreferredHeight = preferredHeight;
            _topPanel.InvalidateMeasure();
        }
    }

    protected override void OnApplicationActivated()
    {
        // The mintty console integration in FormStatus/FormProcess moves the focus to the external mintty process and back to GE. Do not react on this.
        if (_hasRuntimeCommands && AppSettings.RefreshArtificialCommitOnApplicationActivated && !ApplicationForms.GetWindows().OfType<FormProcess>().Any())
        {
            if (CommitInfoTabControl.SelectedItem == DiffTabPage)
            {
                revisionDiff.RefreshArtificial();
            }
            else if (CommitInfoTabControl.SelectedItem == TreeTabPage)
            {
                fileTree.RefreshArtificial();
            }
        }

        base.OnApplicationActivated();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _formBrowseDiagnosticsReporter.Report();
        UpdateLayout();
        _splitterManager?.RestoreSplitters();
        if (_isFileHistoryMode)
        {
            _fileBlameHistoryLeftPanelStartupState = !leftPanel.IsVisible;
            SetMainPanelCollapsed(panel1: true, collapsed: true);
            RefreshLayoutToggleButtonStates();
        }

        // All app init is done, make all repo related similar to switching repos
        bool isDashboard = _dashboard?.IsVisible ?? false;
        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(async () =>
        {
            try
            {
                await TaskScheduler.Default;

                if (isDashboard)
                {
                    // Load only the git hoster plugin to quickly provide related features in dashboard
                    PluginRegistry.InitializeGitHostersOnly();

                    await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

                    // Now that hoster plugin is registered, populate Git-host-plugin actions on Dashboard, like "Clone GitHub repository"
                    UpdateRepositoryHostsMenu();

                    // Check if during plugin loading user left dashboard
                    if (_dashboard?.IsVisible is true)
                    {
                        _dashboard.RefreshContent();
                    }

                    // Come back to background to load all the other plugins (that could be long...)
                    await TaskScheduler.Default;
                }

                await InitializeAndRegisterAllPluginsAsync();

                await Task.Delay(millisecondsDelay: 100, cancellationToken);
                _repositoryHistoryUIService?.TriggerBranchNameCacheUpdate(onlyIfEmpty: true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
            }
        });

        return;

        async Task InitializeAndRegisterAllPluginsAsync()
        {
            PluginRegistry.InitializeAll();
            await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            RegisterPlugins();
            UpdateRepositoryHostsMenu();
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        // The Avalonia preview constructor has no repository to refresh.
        if (!_hasRuntimeCommands)
        {
            base.OnActivated(e);
            return;
        }

        // wait for windows to really be displayed, which isn't necessarily the case in OnLoad()
        if (_windowsJumpListManager?.NeedsJumpListCreation is true)
        {
            _windowsJumpListManager.CreateJumpList(
                ApplicationForms.GetHandle(this),
                new WindowsThumbnailToolbarButtons(
                    new WindowsThumbnailToolbarButton((string)toolStripButtonCommit.Content!, toolStripButtonCommit.Icon!, CommitToolStripMenuItemClick),
                    new WindowsThumbnailToolbarButton((string)toolStripButtonPush.Content!, toolStripButtonPush.Icon!, PushToolStripMenuItemClick),
                    new WindowsThumbnailToolbarButton((string)toolStripButtonPull.Content!, toolStripButtonPull.Icon!, PullToolStripMenuItemClick),
                    new WindowsThumbnailToolbarButton(_closeAll.Text, Images.DeleteFile, (s, e) => WindowsCloseRequests.BroadcastCloseAll(_closeAllMessage))));
        }

        _windowsJumpListManager?.EnableThumbnailToolbar(_dashboard?.IsVisible is not true && Module.IsValidGitWorkingDir());

        Dispatcher.UIThread.Post(OnActivate);
        base.OnActivated(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        if (_hasRuntimeCommands)
        {
            bool formDeactivatedByOwnModalDialog = ApplicationForms.ActiveForm is not null;
            _windowsJumpListManager?.EnableThumbnailToolbar(!formDeactivatedByOwnModalDialog && _dashboard?.IsVisible is not true && Module.IsValidGitWorkingDir());
        }

        base.OnDeactivate(e);
    }

    protected override void OnFormClosing(WindowClosingEventArgs e)
    {
        // Restore state at startup if file history mode, ignore the forced setting
        if (_isFileHistoryMode)
        {
            SetMainPanelCollapsed(panel1: true, collapsed: _fileBlameHistoryLeftPanelStartupState);
        }

        _splitterManager?.SaveSplitters();
        SaveApplicationSettings();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(EventArgs e)
    {
        if (_hasRuntimeCommands)
        {
            PluginRegistry.Unregister(UICommands);
            UICommands.PostRepositoryChanged -= UICommands_PostRepositoryChanged;
            UICommands.BrowseRepo = null;
        }

        _loadOperationsCancellationTokenSource.Cancel();
        _buildReportTabPageExtension?.FillBuildReport(null);
        if (_submoduleStatusProvider is not null)
        {
            _submoduleStatusProvider.StatusUpdating -= SubmoduleStatusProvider_StatusUpdating;
            _submoduleStatusProvider.StatusUpdated -= SubmoduleStatusProvider_StatusUpdated;
        }

        _submoduleStatusProvider?.Init();
        _gpgInfoSequence.Dispose();
        _worktreesDropDownSequence.Dispose();

        // _workTreeListProvider is only assigned in the constructor, so it can be null when
        // the form is created without the constructor running to completion (e.g. the
        // translation tooling instantiates translatable forms via reflection).
        if (_workTreeListProvider is not null && _workTreeListProvider.IsValueCreated)
        {
            _workTreeListProvider.Value.Dispose();
        }

        _gitStatusMonitor?.Dispose();
        _windowsJumpListManager?.Dispose();
        ((IDisposable)RevisionGrid).Dispose();
        revisionDiff.CancelBackgroundTasks();
        fileTree.CancelBackgroundTasks();
        _loadOperations.JoinPendingOperations();

        if (_ownsSubmoduleStatusProvider)
        {
            _submoduleStatusProvider?.Dispose();
        }

        // Avalonia does not dispose the child controls when the owner closes.
        ((IDisposable)revisionDiff).Dispose();
        ((IDisposable)fileTree).Dispose();

        _loadOperationsCancellationTokenSource.Dispose();
        (_terminal as IDisposable)?.Dispose();
        _terminal = null;
        _outputHistoryController?.Dispose();
        _outputHistoryController = null;
        _formBrowseMenus?.Dispose();
        _formBrowseMenus = null;
        DragDrop.RemoveDragEnterHandler(this, FormBrowse_DragEnter);
        DragDrop.RemoveDragOverHandler(this, FormBrowse_DragEnter);
        DragDrop.RemoveDropHandler(this, FormBrowse_DragDrop);
        base.OnFormClosed(e);
    }

    protected override void OnUICommandsChanged(GitUICommandsChangedEventArgs e)
    {
        IGitUICommands? oldCommands = e.OldCommands;
        RefreshDefaultPullAction();

        if (oldCommands is not null)
        {
            oldCommands.PostRepositoryChanged -= UICommands_PostRepositoryChanged;
            oldCommands.BrowseRepo = null;
        }

        UICommands.PostRepositoryChanged += UICommands_PostRepositoryChanged;
        UICommands.BrowseRepo = this;

        base.OnUICommandsChanged(e);
    }

    // Framework constraint: Avalonia routes this native callback instead of overriding WinForms WndProc.
    private nint WndProc(nint windowHandle, uint message, nint wordParameter, nint longParameter, ref bool handled)
    {
        // A failed native registration returns zero, which denotes WM_NULL in a received message.
        if ((_closeAllMessage != 0 && message == _closeAllMessage)
            || (message == WindowsCloseRequests.SystemCommand
                && (wordParameter & WindowsCloseRequests.SystemCommandMask) == WindowsCloseRequests.CloseCommand))
        {
            // Application close is requested, e.g. using the Taskbar context menu.
            // This request is directed to the main form also if a modal form like FormCommit is on top.
            // So forward the request and try to close the modal form.
            Window? modalForm = WindowsCloseRequests.FindModalForm();
            modalForm?.Close();

            Close();
            handled = true;
        }

        // Framework constraint: unhandled messages continue through Avalonia's native window procedure.
        return 0;
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        translation.AddTranslationItem(nameof(FormBrowse), nameof(ToolStripMain), "Text", "Standard");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(ToolStripFilters), "Text", "Filters");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(ToolStripScripts), "Text", "Scripts");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toolsToolStripMenuItem), "Text", "&Tools");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(RefreshButton), "ToolTipText", "Refresh");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toggleLeftPanel), "ToolTipText", "Toggle left panel");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toggleSplitViewLayout), "ToolTipText", "Toggle split view layout");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(menuCommitInfoPosition), "ToolTipText", "Commit info position");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(branchSelect), "ToolTipText", "Change current branch");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toolStripButtonLevelUp), "ToolTipText", "Submodules");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toolStripSplitStash), "ToolTipText", "Manage stashes");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toolStripWorktrees), "ToolTipText", "Worktrees");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(toolStripFileExplorer), "ToolTipText", "File Explorer");
        translation.AddTranslationItem(nameof(FormBrowse), nameof(userShell), "ToolTipText", "Git bash");
        fileToolStripMenuItem.AddControlTranslationItems(translation);
        toolsToolStripMenuItem.AddControlTranslationItems(translation);
        helpToolStripMenuItem.AddControlTranslationItems(translation);
        _formBrowseMenus?.AddTranslationItems(translation);
        _NO_TRANSLATE_WorkingDir.AddControlTranslationItems(translation);
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        SetTranslatedToolTip(RefreshButton, nameof(RefreshButton), "Refresh");
        SetTranslatedToolTip(toggleLeftPanel, nameof(toggleLeftPanel), "Toggle left panel");
        SetTranslatedToolTip(toggleSplitViewLayout, nameof(toggleSplitViewLayout), "Toggle split view layout");
        SetTranslatedToolTip(menuCommitInfoPosition, nameof(menuCommitInfoPosition), "Commit info position");
        SetTranslatedToolTip(branchSelect, nameof(branchSelect), "Change current branch");
        SetTranslatedToolTip(toolStripButtonLevelUp, nameof(toolStripButtonLevelUp), "Submodules");
        SetTranslatedToolTip(toolStripSplitStash, nameof(toolStripSplitStash), "Manage stashes");
        SetTranslatedToolTip(toolStripWorktrees, nameof(toolStripWorktrees), "Worktrees");
        SetTranslatedToolTip(toolStripFileExplorer, nameof(toolStripFileExplorer), "File Explorer");
        SetTranslatedToolTip(userShell, nameof(userShell), "Git bash");
        fileToolStripMenuItem.TranslateControlItems(translation);
        toolsToolStripMenuItem.TranslateControlItems(translation);
        helpToolStripMenuItem.TranslateControlItems(translation);
        _formBrowseMenus?.TranslateItems(translation);
        _NO_TRANSLATE_WorkingDir.TranslateControlItems(translation);

        RefreshCommitInfoPositionToolTip();
        UpdateTooltipWithShortcut(toolStripButtonPull, Command.QuickPullOrFetch);
        UpdateTooltipWithShortcut(toolStripFileExplorer, fileExplorerToolStripMenuItem.InputGesture is { } gesture
            ? KeysMapper.ToKeys(gesture.Key, gesture.KeyModifiers)
            : WinFormsShims.Keys.None);

        return;

        string SetTranslatedToolTip(Control control, string name, string source)
        {
            string translated = translation.TranslateItem(
                nameof(FormBrowse),
                name,
                "ToolTipText",
                () => source) ?? source;
            ToolTip.SetTip(control, translated);
            return translated;
        }
    }

    public override void CancelButtonClick(object? sender, EventArgs e)
    {
        // If a filter is applied, clear it
        if (RevisionGrid.FilterIsApplied())
        {
            // Clear filter
            ToolStripFilters.SetRevisionFilter(string.Empty);
        }
    }

    private static bool NeedsGitStatusMonitor()
        => AppSettings.ShowGitStatusInBrowseToolbar
            || (AppSettings.ShowGitStatusForArtificialCommits
                && AppSettings.RevisionGraphShowArtificialCommits);

    private void ChangeWorkingDirectory(string path)
    {
        string normalizedPath;
        try
        {
            normalizedPath = string.IsNullOrWhiteSpace(path)
                ? string.Empty
                : Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            MessageBoxes.ShowError(this, exception.Message);
            return;
        }

        IGitModule module = new GitModule(
            UICommands.GetRequiredService<IGitExecutorProvider>(),
            normalizedPath);
        SetGitModule(this, new GitModuleEventArgs(module));
    }

    private void OpenRepositoryDialog()
    {
        IGitModule? module = FormOpenDirectory.OpenModule(this, UICommands.GetRequiredService<IGitExecutorProvider>(), Module);
        if (module is not null)
        {
            ChangeWorkingDirectory(module.WorkingDir);
        }
    }

    private void ConfigureRecentRepositories()
    {
        using FormRecentReposSettings form = new();
        form.ShowDialog(this);
        _repositoryHistoryUIService?.Invalidate();
        _NO_TRANSLATE_WorkingDir.RefreshContent();
        if (_dashboard?.IsVisible is true)
        {
            _dashboard.RefreshContent();
        }
    }

    private void UICommands_PostRepositoryChanged(object? sender, GitUIEventArgs e)
    {
        // Note that this called in most FormBrowse context to "be sure"
        // that the repo has not been updated externally.

        // It can also be called from background tasks, e.g. from BackgroundFetchPlugin.
        if (!ThreadHelper.JoinableTaskContext.IsOnMainThread)
        {
            ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    await this.SwitchToMainThreadAsync();
                    RefreshCurrentRepository();
                });
            return;
        }

        RefreshCurrentRepository();

        return;

        void RefreshCurrentRepository()
        {
            // A previously queued notification may arrive after Browse replaces its commands.
            if (TryGetUICommands(out IGitUICommands? current) && ReferenceEquals(current, e.GitUICommands))
            {
                RefreshRevisions(e.GetRefs);
            }
        }
    }

    /// <summary>
    /// Refresh revisions, also handling changes external to GE.
    /// </summary>
    private void RefreshRevisions()
    {
        RefreshRevisions(new FilteredGitRefsProvider(UICommands.Module).GetRefs);
    }

    /// <summary>
    /// Refresh revisions, also handling changes external to GE.
    /// </summary>
    /// <param name="getRefs">(Lazy) func to get refs.</param>
    private void RefreshRevisions(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs)
    {
        // Avalonia has no WinForms disposal flags; this token is cancelled before the owned grid is disposed.
        if (_loadOperationsCancellationTokenSource.IsCancellationRequested)
        {
            return;
        }

        _aheadBehindDataProvider?.ResetCache();
        bool isDashboard = string.IsNullOrEmpty(Module.WorkingDir) || (_dashboard?.IsVisible ?? false);
        if (isDashboard)
        {
            // Explicit call: Title is normally updated on RevisionGrid filter change
            Title = _appTitleGenerator!.Generate();

            // "Repo" related methods, creates _dashboard
            InternalInitialize();

            return;
        }

        // Start a fresh worktree fetch off the UI thread (independent of the left panel being
        // visible), so a dead UNC path never blocks the UI. The left-panel tree consumes the
        // same fetch when the revision grid raises RevisionsLoading (see #13059).
        _workTreeListProvider.Value.StartFetch();

        // Pre-warm the ahead/behind cache in the background so the revision grid can pick it up synchronously. GetData checks the AppSetting itself.
        ThreadHelper.FileAndForget(() => _ = _aheadBehindDataProvider?.GetData());

        RevisionGrid.PerformRefreshRevisions(getRefs, forceRefreshRefs: true);

        InternalInitialize();
        ToolStripFilters.RefreshRevisionFunction(getRefs);
        UpdateSubmodulesStructure();

        RefreshGitStatusMonitor();
        UpdateStashCount();
    }

    private void RefreshGitStatusMonitor()
        => _gitStatusMonitor?.RequestRefresh();

    private void RefreshSelection()
    {
        IReadOnlyList<GitRevision> selectedRevisions = RevisionGrid.GetSelectedRevisions();
        GitRevision? selectedRevision = selectedRevisions.Count > 0 ? selectedRevisions[0] : null;

        FillFileTree(selectedRevision);
        FillDiff(selectedRevisions);

        (string? body, string? notes) old = (selectedRevision?.Body, selectedRevision?.Notes);
        FillCommitInfo(selectedRevision);

        // If the revision's body has been updated then the grid needs to be refreshed to display it
        if (AppSettings.ShowCommitBodyInRevisionGrid
            && selectedRevision?.HasMultiLineMessage is true
            && old != (selectedRevision.Body, selectedRevision.Notes))
        {
            RevisionGrid.InvalidateVisual();
        }

        RefreshGpgInfo(selectedRevision);
        FillBuildReport(selectedRevision);
        repoObjectsTree.SelectionChanged(selectedRevisions);
    }

    #region IBrowseRepo

    public GitRevision? GetLatestSelectedRevision() => RevisionGrid.LatestSelectedRevision;
    public IReadOnlyList<GitRevision> GetSelectedRevisions() => RevisionGrid.GetSelectedRevisions();
    public System.Drawing.Point GetQuickItemSelectorLocation() => RevisionGrid.GetQuickItemSelectorLocation();

    #endregion

    public void GoToRef(string refName, bool showNoRevisionMsg, bool toggleSelection = false) => RevisionGrid.GoToRef(refName, showNoRevisionMsg, toggleSelection);

    private void UpdateRepositoryHostsMenu()
    {
        IRepositoryHostPlugin? firstHost = PluginRegistry.GitHosters.FirstOrDefault();

        // Show "Repository hosts" menu item when there is at least 1 repository host plugin loaded
        _repositoryHostsToolStripMenuItem.IsVisible = firstHost is not null;
        if (firstHost is not null)
        {
            // TODO: support more than one Git hosting provider plugin (ADO, GitLab,...)
            _repositoryHostsToolStripMenuItem.Header = firstHost.Name;
        }
    }

    /// <summary>
    /// Set the path filter.
    /// </summary>
    /// <param name="pathFilter">Zero or more quoted paths, separated by spaces.</param>
    public void SetPathFilter(string pathFilter)
    {
        RevisionGrid.SetAndApplyPathFilter(pathFilter);
    }

    private void ShowDashboard()
    {
        _windowsJumpListManager?.EnableThumbnailToolbar(false);

        ToolStripMain.CloseOverflow();
        if (_dashboard is null)
        {
            _dashboard = new Dashboard
            {
                Name = "dashboard",
                UICommandsSource = this,
            };
            _dashboard.GitModuleChanged += SetGitModule;
            _contentPanel.Children.Add(_dashboard);
        }

        mainContentGrid.IsVisible = false;
        toolStripMainHost.IsVisible = false;
        toolStripFiltersHost.IsVisible = false;
        ToolStripScripts.IsVisible = false;
        toolPanel.IsVisible = true;
        _dashboard.IsVisible = true;
        _dashboard.RefreshContent();
        _dashboard.Focus();

        DiagnosticsClient.TrackPageView("Dashboard");
    }

    private void HideDashboard()
    {
        if (_dashboard is not null)
        {
            _dashboard.IsVisible = false;
        }

        mainContentGrid.IsVisible = true;
        toolPanel.IsVisible = true;
        toolStripMainHost.IsVisible = true;
        toolStripFiltersHost.IsVisible = true;
        ToolStripScripts.IsVisible = true;
        _repositoryHistoryUIService?.TriggerBranchNameCacheUpdate(onlyIfEmpty: true);

        DiagnosticsClient.TrackPageView("Revision graph");
    }

    private void UpdatePluginMenu(bool validWorkingDir)
    {
        foreach (MenuItem item in pluginsToolStripMenuItem.Items.OfType<MenuItem>())
        {
            if (item == pluginsLoadingToolStripMenuItem)
            {
                continue;
            }

            item.IsEnabled = item.Tag is not IGitPluginForRepository || validWorkingDir;
        }
    }

    private void RegisterPlugins()
    {
        const string PluginManagerName = "Plugin Manager";
        ILookup<object?, SourceControls.ToolStripMenuItem> existingPluginMenus = pluginsToolStripMenuItem.Items.OfType<SourceControls.ToolStripMenuItem>().ToLookup(c => c.Tag);

        lock (PluginRegistry.Plugins)
        {
            if (PluginRegistry.Plugins.Count == 0)
            {
                return;
            }

            if (pluginsToolStripMenuItem.Items.Contains(pluginsLoadingToolStripMenuItem))
            {
                pluginsToolStripMenuItem.Items.Remove(pluginsLoadingToolStripMenuItem);
            }

            IOrderedEnumerable<IGitPlugin> pluginEntries = PluginRegistry.Plugins
                .OrderByDescending(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase);

            // pluginsToolStripMenuItem.Items menu already contains at least 2 items:
            //    [1] Separator
            //    [0] Plugin Settings
            // insert all plugins except 'Plugin Manager' above the separator
            foreach (IGitPlugin plugin in pluginEntries)
            {
                // don't add the plugin to the Plugins menu, if already added
                if (existingPluginMenus.Contains(plugin))
                {
                    continue;
                }

                SourceControls.ToolStripMenuItem item = new()
                {
                    Header = plugin.Name,
                    Tag = plugin,
                };
                Avalonia.Media.IImage? icon = PluginIconProvider.GetIcon(plugin);
                if (icon is not null)
                {
                    item.Icon = new Image { Width = 16, Height = 16, Source = icon };
                }

                item.Click += (_, _) =>
                {
                    if (plugin.Execute(new GitUIEventArgs(this, UICommands)))
                    {
                        UICommands.RepoChangedNotifier.Notify();
                    }
                };

                if (plugin.Name == PluginManagerName)
                {
                    // insert Plugin Manager below the separator
                    pluginsToolStripMenuItem.Items.Insert(pluginsToolStripMenuItem.Items.Count - 1, item);
                }
                else
                {
                    // Handle special case where Git Hosting plugin has already been loaded
                    object? first = pluginsToolStripMenuItem.Items[0];
                    int index = first is Separator || string.CompareOrdinal((first as MenuItem)?.Header as string, plugin.Name) >= 0 ? 0 : 1;

                    pluginsToolStripMenuItem.Items.Insert(index, item);
                }
            }
        }

        // Allow the plugin to perform any self-registration actions
        PluginRegistry.Register(UICommands);

        UICommands.RaisePostRegisterPlugin(this);

        UpdateRepositoryHostsMenu();
        UpdatePluginMenu(Module.IsValidGitWorkingDir());
        revisionDiff.RegisterGitHostingPluginInBlameControl();
        fileTree.RegisterGitHostingPluginInBlameControl();
    }

    /// <summary>
    /// to avoid showing menu items that should not be there during
    /// the transition from dashboard to repo browser and vice versa
    ///
    /// and reset hotkeys that are shared between mutual exclusive menu items.
    /// </summary>
    private void HideVariableMainMenuItems()
    {
        dashboardToolStripMenuItem.IsVisible = false;
        repositoryToolStripMenuItem.IsVisible = false;
        commandsToolStripMenuItem.IsVisible = false;
        pluginsToolStripMenuItem.IsVisible = false;
        refreshToolStripMenuItem.InputGesture = null;
        refreshDashboardToolStripMenuItem.InputGesture = null;
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(refreshToolStripMenuItem, string.Empty);
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(refreshDashboardToolStripMenuItem, string.Empty);
        _formBrowseMenus?.RemoveRevisionGridMainMenuItems();
        mainMenuStrip.InvalidateVisual();
    }

    private void InternalInitialize()
    {
        IGitModule module = Module;

        // check for updates
        if (_updateCheckService is not null
            && AppSettings.CheckForUpdates
            && AppSettings.LastUpdateCheck.AddDays(7) < DateTime.Now)
        {
            AppSettings.LastUpdateCheck = DateTime.Now;
            _updateCheckService.SearchForUpdatesAndShow(this, AppSettings.AppVersion, alwaysShow: false);
        }

        bool hasWorkingDir = !string.IsNullOrEmpty(module.WorkingDir);
        bool isValidWorkingDir = module.IsValidGitWorkingDir();
        bool isBareRepository = isValidWorkingDir && module.IsBareRepository();
        bool enableWorkingTreeCommands = isValidWorkingDir && !isBareRepository;
        string branchName = isValidWorkingDir ? module.GetSelectedBranch() : string.Empty;

        if (!isValidWorkingDir)
        {
            Title = _appTitleGenerator!.Generate();
        }

        refreshToolStripMenuItem.IsEnabled = isValidWorkingDir;
        refreshToolStripMenuItem.InputGesture = isValidWorkingDir ? new KeyGesture(Key.F5) : null;
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(
            refreshToolStripMenuItem,
            isValidWorkingDir ? "F5" : string.Empty);
        refreshDashboardToolStripMenuItem.InputGesture = isValidWorkingDir ? null : new KeyGesture(Key.F5);
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(
            refreshDashboardToolStripMenuItem,
            isValidWorkingDir ? string.Empty : "F5");

        // repositoryToolStripMenuItem.Visible
        repositoryToolStripMenuItem.IsVisible = isValidWorkingDir;
        dashboardToolStripMenuItem.IsVisible = !isValidWorkingDir;
        _formBrowseMenus?.SetVisible(isValidWorkingDir);

        // commandsToolStripMenuItem.Visible
        commandsToolStripMenuItem.IsVisible = isValidWorkingDir;
        fileExplorerToolStripMenuItem.IsEnabled = isValidWorkingDir;
        manageRemoteRepositoriesToolStripMenuItem1.IsEnabled = isValidWorkingDir;
        commitToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        checkoutBranchToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        branchToolStripMenuItem.IsEnabled = isValidWorkingDir;
        deleteBranchToolStripMenuItem.IsEnabled = isValidWorkingDir;
        pullToolStripMenuItem.IsEnabled = isValidWorkingDir;
        fetchAllToolStripMenuItem.IsEnabled = isValidWorkingDir;
        mergeBranchToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        rebaseToolStripMenuItem.IsEnabled = false;
        tagToolStripMenuItem.IsEnabled = isValidWorkingDir;
        deleteTagToolStripMenuItem.IsEnabled = isValidWorkingDir;
        archiveToolStripMenuItem.IsEnabled = false;
        stashToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        toolStripMenuItemReflog.IsEnabled = enableWorkingTreeCommands;
        cleanupToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        applyPatchToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        manageWorktreeToolStripMenuItem.IsEnabled = isValidWorkingDir;
        gitMaintenanceToolStripMenuItem.IsEnabled = isValidWorkingDir;
        repoSettingsToolStripMenuItem.IsEnabled = isValidWorkingDir;
        editgitignoreToolStripMenuItem1.IsEnabled = enableWorkingTreeCommands;
        editgitinfoexcludeToolStripMenuItem.IsEnabled = isValidWorkingDir;
        editGitAttributesToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        editmailmapToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        menuitemSparse.IsEnabled = enableWorkingTreeCommands;
        manageSubmodulesToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        updateAllSubmodulesToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        synchronizeAllSubmodulesToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        _createPullRequestsToolStripMenuItem.IsEnabled = isValidWorkingDir;
        _viewPullRequestsToolStripMenuItem.IsEnabled = isValidWorkingDir;
        _addUpstreamRemoteToolStripMenuItem.IsEnabled = isValidWorkingDir;
        RefreshButton.IsEnabled = isValidWorkingDir;
        branchSelect.IsEnabled = isValidWorkingDir;
        toolStripButtonLevelUp.IsEnabled = hasWorkingDir && !isBareRepository;
        toolStripButtonLevelUp.Icon = isValidWorkingDir && module.SuperprojectModule is not null
            ? Images.NavigateUp
            : Images.SubmodulesManage;
        toolStripButtonPull.IsEnabled = isValidWorkingDir;
        toolStripButtonPush.IsEnabled = isValidWorkingDir;
        toolStripButtonPush.ResetBeforeUpdate();
        toolStripButtonCommit.IsEnabled = enableWorkingTreeCommands;
        toolStripSplitStash.IsEnabled = enableWorkingTreeCommands;
        pullToolStripMenuItem1.IsEnabled = enableWorkingTreeCommands;
        mergeToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        rebaseToolStripMenuItem1.IsEnabled = enableWorkingTreeCommands;
        stashChangesToolStripMenuItem.IsEnabled = enableWorkingTreeCommands;
        stashStagedToolStripMenuItem.IsVisible = module.GitVersion.SupportStashStaged;
        toolStripFileExplorer.IsEnabled = isValidWorkingDir;
        userShell.IsEnabled = Directory.Exists(module.WorkingDir);
        ToolStripFilters.IsEnabled = isValidWorkingDir;

        // Avalonia uses underscores for access keys; retain the source ampersand notation and literal branch underscores.
        branchSelect.Content = AvaloniaTranslationUtils.ToAvaloniaMnemonics(string.IsNullOrEmpty(branchName) ? "Branch" : branchName);
        pluginsToolStripMenuItem.IsVisible = isValidWorkingDir;
        UpdateRepositoryHostsMenu();
        UpdatePluginMenu(isValidWorkingDir);
        RefreshDefaultPullAction();
        toolsToolStripMenuItem.RefreshState(module.IsBareRepository());

        if (isValidWorkingDir)
        {
            HideDashboard();
            toolStripWorktrees.IsEnabled = true;

            _windowsJumpListManager?.AddToRecent(module.WorkingDir);

            // add Navigate and View menu
            _formBrowseMenus?.InsertRevisionGridMainMenuItems(repositoryToolStripMenuItem);
            _NO_TRANSLATE_WorkingDir.RefreshContent();
            lblRepoPath.Text = $"{module.WorkingDir}  —  {branchName}";
            lblStatus.Text = $"git: {GitVersion.Current}";
            RefreshPushButton(module, branchName);

            // Do not steal focus from an open dropdown menu.
            if (_NO_TRANSLATE_WorkingDir.Flyout?.IsOpen != true)
            {
                RevisionGrid.FocusRevisionGrid();
            }
        }
        else
        {
            ShowDashboard();
            toolStripWorktrees.IsEnabled = false;
            _NO_TRANSLATE_WorkingDir.RefreshContent();
            lblRepoPath.Text = "No git repository";
            lblStatus.Text = "Start the app inside a repository or pass one on the command line: GitExtensions.Avalonia browse <path>";
            toolStripButtonPush.ResetToDefaultState();
        }

        _gitStatusMonitor?.Active = isValidWorkingDir && NeedsGitStatusMonitor();
        OnActivate();
        LoadUserMenu();

        _windowsJumpListManager?.EnableThumbnailToolbar(isValidWorkingDir);

        UICommands.RaisePostBrowseInitialize(this);
    }

    private void SetShortcutKeyDisplayStringsFromHotkeySettings()
    {
        // Add shortcuts to the menu items
        // Avalonia keeps display gestures separately from routed hotkeys. Preserve the
        // original ToolStrip menu text column as well as the form-level command route.
        SetShortcutKeyDisplayString(commitToolStripMenuItem, Command.Commit);
        SetShortcutKeyDisplayString(stashChangesToolStripMenuItem, Command.Stash);
        SetShortcutKeyDisplayString(stashStagedToolStripMenuItem, Command.StashStaged);
        SetShortcutKeyDisplayString(stashPopToolStripMenuItem, Command.StashPop);
        SetShortcutKeyDisplayString(closeToolStripMenuItem, Command.CloseRepository);
        SetShortcutKeyDisplayString(checkoutBranchToolStripMenuItem, Command.CheckoutBranch);
        SetShortcutKeyDisplayString(branchToolStripMenuItem, Command.CreateBranch);
        SetShortcutKeyDisplayString(tagToolStripMenuItem, Command.CreateTag);
        SetShortcutKeyDisplayString(mergeBranchToolStripMenuItem, Command.MergeBranches);
        SetShortcutKeyDisplayString(pullToolStripMenuItem, Command.PullOrFetch);
        SetShortcutKeyDisplayString(pullToolStripMenuItem1, Command.PullOrFetch);
        SetShortcutKeyDisplayString(pushToolStripMenuItem, Command.Push);
        SetShortcutKeyDisplayString(rebaseToolStripMenuItem, Command.Rebase);
        SetShortcutKeyDisplayString(manageWorktreeToolStripMenuItem, Command.ManageWorkTrees);

        fileToolStripMenuItem.RefreshShortcutKeys(Hotkeys);
        helpToolStripMenuItem.RefreshShortcutKeys(Hotkeys);
        toolsToolStripMenuItem.RefreshShortcutKeys(Hotkeys);

        // Set shortcuts on the Browse toolbar with commands in RevGrid
        // TODO: add more
        UpdateTooltipWithShortcut(toggleLeftPanel, Command.ToggleLeftPanel);
        UpdateTooltipWithShortcut(toolStripButtonCommit, Command.Commit);
        UpdateTooltipWithShortcut(EditSettings, Command.OpenSettings);
        UpdateTooltipWithShortcut(branchSelect, Command.CheckoutBranch);
        UpdateTooltipWithShortcut(toolStripFileExplorer, fileExplorerToolStripMenuItem.InputGesture is { } gesture
            ? KeysMapper.ToKeys(gesture.Key, gesture.KeyModifiers)
            : WinFormsShims.Keys.None);
        UpdateTooltipWithShortcut(RefreshButton, WinFormsShims.Keys.F5);
        UpdateTooltipWithShortcut(userShell, Command.GitBash);

        void SetShortcutKeyDisplayString(MenuItem item, Command command)
        {
            item.InputGesture = KeysMapper.ToKeyGesture(GetShortcutKeys(command));
            WinFormsToolStripMenuSizer.SetShortcutDisplayString(item, GetShortcutKeyDisplayString(command));
        }
    }

    private void OnActivate()
    {
        // The native activation can be queued until after the window closes.
        if (_loadOperationsCancellationTokenSource.IsCancellationRequested)
        {
            return;
        }

        // check if we are in the middle of bisect
        notificationBarBisectInProgress.RefreshBisect();

        // check if we are in the middle of an action (merge/rebase/etc.)
        notificationBarGitActionInProgress.RefreshGitAction(
            checkForConflicts: AppSettings.GitAsyncWhenMinimized || WindowState != WindowState.Minimized);
    }

    private void UpdateStashCount()
    {
        // Only the latest native toolbar request owns the count, including requests that hide it.
        long version = ++_stashCountRequestVersion;
        IGitModule module = Module;
        if (!AppSettings.ShowStashCount || !module.IsValidGitWorkingDir() || module.IsBareRepository())
        {
            toolStripSplitStash.Content = string.Empty;
            toolStripSplitStash.Classes.Set("gitextensions-icon-only", true);
            return;
        }

        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(async () =>
        {
            // Add a delay to not interfere with GUI updates when switching repository
            await Task.Delay(500, cancellationToken);
            int result = module.GetStashes(noLocks: true).Count;
            await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (version == _stashCountRequestVersion && ReferenceEquals(module, Module))
            {
                toolStripSplitStash.Content = $"({result})";
                toolStripSplitStash.Classes.Set("gitextensions-icon-only", false);
            }
        });
    }

    internal void QueueRepositoryHostOperation(
        Func<JoinableTaskFactory, CancellationToken, Task> operation)
    {
        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(
            () => operation(_loadOperations.JoinableTaskFactory, cancellationToken));
    }

    public override IScriptOptionsProvider GetScriptOptionsProvider()
    {
        // Inactive Avalonia tab content is detached and can retain effective visibility.
        // Source Control.Visible excludes that page as well as a collapsed parent pane.
        if (fileTree.IsEffectivelyVisible && TopLevel.GetTopLevel(fileTree) == this)
        {
            return fileTree.ScriptOptionsProvider;
        }

        if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
        {
            return revisionDiff.ScriptOptionsProvider;
        }

        return base.GetScriptOptionsProvider();
    }

    private void FillFileTree(GitRevision? revision)
    {
        // "File Tree" tab implemented using git-grep works for artificial commits, too
        bool showFileTreeTab = true;

        TreeTabPage.IsVisible = showFileTreeTab;
        if (!showFileTreeTab
            || CommitInfoTabControl.SelectedItem != TreeTabPage
            || _selectedRevisionUpdatedTargets.HasFlag(UpdateTargets.FileTree))
        {
            return;
        }

        _selectedRevisionUpdatedTargets |= UpdateTargets.FileTree;
        fileTree.DisplayDiffTab(revision is null ? [] : [revision]);
    }

    private void FillDiff(IReadOnlyList<GitRevision> revisions)
    {
        if (CommitInfoTabControl.SelectedItem != DiffTabPage)
        {
            return;
        }

        if (_selectedRevisionUpdatedTargets.HasFlag(UpdateTargets.DiffList))
        {
            return;
        }

        _selectedRevisionUpdatedTargets |= UpdateTargets.DiffList;
        revisionDiff.DisplayDiffTab(revisions);
    }

    private void FillCommitInfo(GitRevision? revision)
    {
        if (_selectedRevisionUpdatedTargets.HasFlag(UpdateTargets.CommitInfo))
        {
            return;
        }

        if (AppSettings.CommitInfoPosition == CommitInfoPosition.BelowList
            && CommitInfoTabControl.SelectedItem != CommitInfoTabPage)
        {
            return;
        }

        if (revision is null)
        {
            return;
        }

        _selectedRevisionUpdatedTargets |= UpdateTargets.CommitInfo;

        IReadOnlyList<ObjectId> children = RevisionGrid.GetRevisionChildren(revision.ObjectId);
        RevisionInfo.SetRevisionWithChildren(revision, children);
    }

    private void InitializeToolbarsMenus()
    {
        _formBrowseMenus!.CreateToolbarsMenus(
            (ToolStripMain, "Standard"),
            (ToolStripFilters, "Filters"),
            (ToolStripScripts, "Scripts"));
        _formBrowseMenus.ResetMenuCommandSets();
        _formBrowseMenus.AddMenuCommandSet(MainMenuItem.NavigateMenu, RevisionGrid.MenuCommands.NavigateMenuCommands);
        _formBrowseMenus.AddMenuCommandSet(MainMenuItem.ViewMenu, RevisionGrid.MenuCommands.ViewMenuCommands);
        _formBrowseMenus.InsertRevisionGridMainMenuItems(repositoryToolStripMenuItem);
        toolPanel.ContextMenu = _formBrowseMenus.ToolStripContextMenu;
    }

    private void InitializeWorkspaceLayout()
    {
        // The WinForms Designer sets RightSplitContainer to 502 high with a
        // 209-pixel splitter distance; its unfixed panes resize proportionally.
        _refreshRightSplitSize = WinFormsSplitContainerSizer.Attach(
            RightSplitContainer, sourceHeight: 502, sourceSplitterDistance: 209, out _setRightSplitReference,
            isExpanded: () => RevisionsSplitContainer.IsVisible && CommitInfoTabControl.IsVisible);
        toggleSplitViewLayout.Click += toggleSplitViewLayout_Click;
        menuCommitInfoPosition.Click += CommitInfoPositionClick;
        commitInfoBelowMenuItem.Click += CommitInfoBelowClick;
        commitInfoLeftwardMenuItem.Click += CommitInfoLeftwardClick;
        commitInfoRightwardMenuItem.Click += CommitInfoRightwardClick;
        RefreshSplitViewLayout();
        LayoutRevisionInfo();
    }

    private void CommitInfoHost_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is Border host && ReferenceEquals(host.Child, RevisionInfo))
        {
            RevisionInfo.Width = e.NewSize.Width;
            RevisionInfo.Height = e.NewSize.Height;
        }
    }

    private async Task FillGpgInfoAsync(GitRevision? revision, CancellationToken cancellationToken)
    {
        if (revision is null || _controller is null)
        {
            return;
        }

        int loadVersion = _gpgInfoLoadVersion;
        using CancellationTokenSource linkedCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _loadOperationsCancellationTokenSource.Token);
        CancellationToken linkedCancellationToken = linkedCancellationTokenSource.Token;

        // Verifying spawns git and gpg, which can take seconds while the agent is cold. Until it is
        // done, neither the result for the previously selected revision nor the default "not signed"
        // may be presented as if it was verified.
        GpgInfo? info = await _controller.LoadGpgInfoAsync(revision, linkedCancellationToken).WaitAsync(linkedCancellationToken);

        // A newer selection may have started (and cancelled this token) while awaiting above;
        // avoid overwriting its result with this now-stale verdict.
        await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(linkedCancellationToken);
        if (loadVersion != _gpgInfoLoadVersion
            || !ReferenceEquals(RevisionGrid.SelectedRevision, revision))
        {
            return;
        }

        _gpgInfo = info;
        _gpgInfoLoadingRevision = null;
        _gpgInfoRevision = revision;
        _gpgInfoLoaded = true;
        if (CommitInfoTabControl.SelectedItem == GpgInfoTabPage)
        {
            revisionGpgInfo1.DisplayGpgInfo(info);
        }
    }

    private void RefreshLeftPanel(Func<RefsFilter, IReadOnlyList<IGitRef>> getRefs, Lazy<IReadOnlyCollection<GitRevision>> getStashRevs, bool forceRefresh)
    {
        repoObjectsTree.RefreshRevisionsLoading(getRefs, getStashRevs, _workTreeListProvider.Value.GetWorktreesAsync(), forceRefresh);
    }

    private void CheckoutToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCheckoutRevisionDialog(this);
    }

    private void CommitToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCommitDialog(this);
    }

    private void RememberWorkspaceDimensions()
    {
        CommitInfoPosition position = AppSettings.CommitInfoPosition;
        if (position == CommitInfoPosition.LeftwardFromList
            && RevisionsSplitContainer.ColumnDefinitions[0].Width.IsAbsolute
            && RevisionsSplitContainer.ColumnDefinitions[0].Width.Value > 0)
        {
            _commitInfoWidth = RevisionsSplitContainer.ColumnDefinitions[0].Width;
        }
        else if (position == CommitInfoPosition.RightwardFromList
                 && RevisionsSplitContainer.ColumnDefinitions[4].Width.IsAbsolute
                 && RevisionsSplitContainer.ColumnDefinitions[4].Width.Value > 0)
        {
            _commitInfoWidth = RevisionsSplitContainer.ColumnDefinitions[4].Width;
        }

        if (RevisionsSplitContainer.IsVisible && CommitInfoTabControl.IsVisible
            && RightSplitContainer.RowDefinitions[0].Height.IsAbsolute
            && RightSplitContainer.RowDefinitions[2].Height.Value > 0)
        {
            _splitViewTopHeight = RightSplitContainer.RowDefinitions[0].Height;
            _splitViewBottomHeight = RightSplitContainer.RowDefinitions[2].Height;
        }
    }

    private void ApplyRevisionInfoLayout(
        bool selectCommitInfoTab = true,
        bool refreshCommitInfoPositionToolTip = false)
    {
        CommitInfoPosition position = AppSettings.CommitInfoPosition;
        bool below = position == CommitInfoPosition.BelowList;

        Border commitInfoHost = position switch
        {
            CommitInfoPosition.BelowList => commitInfoBelowHost,
            CommitInfoPosition.LeftwardFromList => commitInfoLeftHost,
            CommitInfoPosition.RightwardFromList => commitInfoRightHost,
            _ => throw new NotSupportedException(),
        };
        if (!ReferenceEquals(commitInfoHost.Child, RevisionInfo))
        {
            if (ReferenceEquals(commitInfoBelowHost.Child, RevisionInfo))
            {
                commitInfoBelowHost.Child = null;
            }
            else if (ReferenceEquals(commitInfoLeftHost.Child, RevisionInfo))
            {
                commitInfoLeftHost.Child = null;
            }
            else if (ReferenceEquals(commitInfoRightHost.Child, RevisionInfo))
            {
                commitInfoRightHost.Child = null;
            }

            commitInfoHost.Child = RevisionInfo;
        }

        commitInfoLeftHost.IsVisible = position == CommitInfoPosition.LeftwardFromList;
        commitInfoRightHost.IsVisible = position == CommitInfoPosition.RightwardFromList;
        RevisionGridContainer.IsVisible = true;
        ApplyRevisionsSplitLayout();
        CommitInfoTabPage.IsVisible = below;

        if (below)
        {
            CommitInfoTabControl.InsertIfNotExists(0, CommitInfoTabPage);
            if (selectCommitInfoTab)
            {
                CommitInfoTabControl.SelectedItem = CommitInfoTabPage;
            }
        }
        else
        {
            if (CommitInfoTabControl.SelectedItem == CommitInfoTabPage)
            {
                CommitInfoTabControl.SelectedItem = DiffTabPage;
            }

            CommitInfoTabControl.RemoveIfExists(CommitInfoTabPage);
        }

        RefreshLayoutToggleButtonStates();
        if (refreshCommitInfoPositionToolTip)
        {
            RefreshCommitInfoPositionToolTip();
        }
    }

    private void PushToolStripMenuItemClick(object? sender, EventArgs e)
    {
        KeyModifiers modifiers = _pushActivationModifiers;
        _pushActivationModifiers = KeyModifiers.None;
        UICommands.StartPushDialog(this, pushOnShow: modifiers.HasFlag(KeyModifiers.Shift));
    }

    private void InitializePushActivationModifiers()
    {
        // WinForms reads the current modifiers at Click. Capture only this activation's
        // input, including popup events and Space's release, before framework dispatch.
        foreach (InputElement target in new InputElement[] { pushToolStripMenuItem, toolStripButtonPush })
        {
            target.AddHandler(PointerReleasedEvent, CapturePushPointerModifiers, RoutingStrategies.Tunnel);
            target.AddHandler(KeyDownEvent, CapturePushKeyModifiers, RoutingStrategies.Tunnel);
            target.AddHandler(KeyUpEvent, CapturePushKeyModifiers, RoutingStrategies.Tunnel);
        }

        AddHandler(PointerReleasedEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
        mainMenuStrip.Loaded += (_, _) =>
        {
            // The menu attaches its interaction handler with the visual tree. Register
            // cleanup afterwards so it cannot clear modifiers before the menu's Click.
            mainMenuStrip.RemoveHandler(PointerReleasedEvent, ClearPushActivationModifiers);
            mainMenuStrip.RemoveHandler(KeyDownEvent, ClearPushActivationModifiers);
            mainMenuStrip.RemoveHandler(KeyUpEvent, ClearPushActivationModifiers);
            mainMenuStrip.AddHandler(PointerReleasedEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
            mainMenuStrip.AddHandler(KeyDownEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
            mainMenuStrip.AddHandler(KeyUpEvent, ClearPushActivationModifiers, RoutingStrategies.Bubble, handledEventsToo: true);
        };
        mainMenuStrip.Closed += ClearPushActivationModifiers;
        Deactivated += (_, _) => _pushActivationModifiers = KeyModifiers.None;
    }

    private void CapturePushPointerModifiers(object? sender, PointerReleasedEventArgs e)
        => _pushActivationModifiers = e.KeyModifiers;

    private void CapturePushKeyModifiers(object? sender, KeyEventArgs e)
        => _pushActivationModifiers = e.KeyModifiers;

    private void ClearPushActivationModifiers(object? sender, RoutedEventArgs e)
        => _pushActivationModifiers = KeyModifiers.None;

    private void RefreshToolStripMenuItemClick(object sender, EventArgs e)
    {
        // Broadcast RepoChanged in case repo was changed outside of GE
        UICommands.RepoChangedNotifier.Notify();
        RefreshGitStatusMonitor();
    }

    private void RefreshDashboardToolStripMenuItemClick(object sender, EventArgs e)
    {
        _dashboard?.RefreshContent();
    }

    private void PatchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartViewPatchDialog(this);
    }

    private void ApplyPatchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartApplyPatchDialog(this);
    }

    // Cross-platform constraint: a confined app cannot execute a host terminal.
    private void userShell_Click(object? sender, EventArgs e)
    {
        IShellDescriptor? selected = (sender as Control)?.Tag as IShellDescriptor;
        if (TerminalLauncher.SelectMenuAction(selected?.ExecutablePath is not null, fallbackOnWindows: true) == TerminalMenuAction.OpenShell
            && selected is { ExecutablePath: { } executablePath } shell)
        {
            try
            {
                UICommands.GetRequiredService<ITerminalLauncher>().LaunchShell(Module.WorkingDir, executablePath);
            }
            catch (Exception exception)
            {
                MessageBoxes.FailedToRunShell(this, shell.Name, exception);
            }

            return;
        }

        try
        {
            UICommands.GetRequiredService<ITerminalLauncher>().Launch(Module.WorkingDir);
        }
        catch (Exception exception)
        {
            MessageBoxes.FailedToRunShell(this, "Git bash", exception);
        }
    }

    private void FormatPatchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartFormatPatchDialog(this);
    }

    private void CheckoutBranchToolStripMenuItemClick(object? sender, EventArgs e)
    {
        UICommands.StartCheckoutBranch(this);
    }

    private void StashToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartStashDialog(this);
        UpdateStashCount();
    }

    private void ResetToolStripMenuItem_Click(object sender, EventArgs e)
    {
        UICommands.StartResetChangesDialog(this, Module.GetWorkTreeFiles(), onlyWorkTree: false);
        RefreshGitStatusMonitor();
        revisionDiff.RefreshArtificial();
    }

    private void RunMergetoolToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartResolveConflictsDialog(this);
    }

    private void QueueBranchCheckout(string branch = "")
    {
        IGitUICommands commands = UICommands;
        MenuPopup.InvokeAfterClose(BranchSelectFlyout.Hide, () =>
        {
            if (!_loadOperationsCancellationTokenSource.IsCancellationRequested && ReferenceEquals(commands, UICommands))
            {
                commands.StartCheckoutBranch(this, branch);
            }
        });
    }

    private MenuFlyout BranchSelectFlyout => (MenuFlyout)branchSelect.Flyout!;

    private MenuFlyout WorktreeFlyout => (MenuFlyout)toolStripWorktrees.Flyout!;

    private void CurrentBranchClick(object sender, EventArgs e)
    {
        branchSelect.ShowDropDown();
    }

    private void DeleteBranchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartDeleteBranchDialog(this, string.Empty);
    }

    private void DeleteTagToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartDeleteTagDialog(this, null);
    }

    private static MenuItem CreateWorktreeFlyoutItem(string header, Avalonia.Media.IImage? icon = null)
        => new()
        {
            Header = header,
            Icon = icon is null ? null : new Image { Width = 16, Height = 16, Source = icon },
        };

    private void CherryPickToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = RevisionGrid.GetSelectedRevisions(SortDirection.Descending);
        UICommands.StartCherryPickDialog(this, revisions);
    }

    private void RevisionGrid_SelectionChanged(object? sender, EventArgs e)
    {
        RefreshSelection();

        IReadOnlyList<GitRevision> selectedRevisions = RevisionGrid.GetSelectedRevisions();
        rebaseToolStripMenuItem.IsEnabled =
            RevisionGrid.SelectedRevision is { IsArtificial: false }
            && !Module.IsBareRepository();
        archiveToolStripMenuItem.IsEnabled =
            selectedRevisions.Count == 1
            && selectedRevisions[0] is { IsArtificial: false };
    }

    private void MergeBranchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartMergeBranchDialog(this, branch: null);
    }

    private void toolsToolStripMenuItem_SettingsChanged(object sender, Menus.SettingsChangedEventArgs e)
    {
        HandleSettingsChanged(e.OldTranslation, e.OldCommitInfoPosition);
    }

    private void OnShowSettingsClick(object sender, EventArgs e)
    {
        string translation = AppSettings.Translation;
        CommitInfoPosition commitInfoPosition = AppSettings.CommitInfoPosition;

        // Await plugin registration
        _loadOperations.JoinPendingOperations();
        UICommands.StartSettingsDialog(this);
        HandleSettingsChanged(translation, commitInfoPosition);
    }

    private void HandleSettingsChanged(string oldTranslation, CommitInfoPosition oldCommitInfoPosition)
    {
        Module.InvalidateGitSettings();

        if (oldTranslation != AppSettings.Translation)
        {
            Translator.Translate(this, AppSettings.CurrentTranslation);
            AvaloniaTranslationUtils.RemoveTextBlockMnemonicMarkers(this);
        }

        if (oldCommitInfoPosition != AppSettings.CommitInfoPosition)
        {
            ApplyRevisionInfoLayout(refreshCommitInfoPositionToolTip: true);
        }

        LoadHotkeys(HotkeySettingsName);
        RevisionGrid.ReloadHotkeys();
        RevisionGrid.ReloadTranslation();
        RevisionInfo.ReloadHotkeys();
        fileTree.ReloadHotkeys();
        revisionDiff.ReloadHotkeys();
        repoObjectsTree.ReloadHotkeys();
        SetShortcutKeyDisplayStringsFromHotkeySettings();
        _NO_TRANSLATE_WorkingDir.RefreshShortcutKeys(Hotkeys);
        ToolStripFilters.RefreshBrowseDialogShortcutKeys(Hotkeys ?? []);
        IReadOnlyList<HotkeyCommand> revisionGridHotkeys = UICommands
            .GetRequiredService<IHotkeySettingsLoader>()
            .LoadHotkeys(RevisionGridControl.HotkeySettingsName);
        ToolStripFilters.RefreshRevisionGridShortcutKeys(revisionGridHotkeys);
        RevisionGrid.RefreshMenuShortcutKeys(revisionGridHotkeys);
        LoadUserMenu();
        AvatarService.UpdateAvatarInitialFontsSettings();

        // Clear the separate caches for diff/merge tools
        _loadOperations.FileAndForget(() => new CustomDiffMergeToolProvider().ClearAsync(isDiff: false));
        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(async () =>
        {
            revisionDiff.CancelLoadCustomDifftools();
            RevisionGrid.CancelLoadCustomDifftools();

            await new CustomDiffMergeToolProvider().ClearAsync(isDiff: true);

            // The tool lists are created when the forms are init, must be redone after clearing the cache
            await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            revisionDiff.LoadCustomDifftools();
            RevisionGrid.LoadCustomDifftools();
        });

        _dashboard?.RefreshContent();

        RevisionGrid.ApplyColumnSettings();
        RevisionGrid.RefreshRealizedRows();

        // Refresh the translated header through the same child lookup as a selection change.
        _selectedRevisionUpdatedTargets &= ~UpdateTargets.CommitInfo;
        FillCommitInfo(RevisionGrid.SelectedRevision);
        RefreshDefaultPullAction();
        _gitStatusMonitor?.Active = Module.IsValidGitWorkingDir() && NeedsGitStatusMonitor();
        RefreshGitStatusMonitor();
        RefreshPushButton(Module, Module.IsValidGitWorkingDir() ? Module.GetSelectedBranch() : string.Empty);
    }

    private void TagToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCreateTagDialog(this, RevisionGrid.LatestSelectedRevision);
    }

    private static void SaveApplicationSettings()
        => AppSettings.SaveSettings();

    private void EditGitignoreToolStripMenuItem1Click(object sender, EventArgs e)
    {
        UICommands.StartEditGitIgnoreDialog(this, false);
    }

    private void EditGitInfoExcludeToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartEditGitIgnoreDialog(this, true);
    }

    internal void RefreshGpgInfo(GitRevision? revision)
    {
        _gpgInfoSequence.CancelCurrent();
        _gpgInfoLoadVersion++;
        _gpgInfo = null;
        _gpgInfoLoadingRevision = null;
        _gpgInfoRevision = revision;
        _gpgInfoLoaded = false;
        revisionGpgInfo1.DisplayVerificationPending();

        // Don't show the "GPG" tab for artificial commits
        bool showGpgInfoTab = revision?.IsArtificial is false && AppSettings.ShowGpgInformation;
        if (!showGpgInfoTab)
        {
            if (CommitInfoTabControl.SelectedItem == GpgInfoTabPage)
            {
                // WinForms selects the first tab when its selected page is removed.
                CommitInfoTabControl.SelectedIndex = 0;
            }

            CommitInfoTabControl.RemoveIfExists(GpgInfoTabPage);
            GpgInfoTabPage.IsVisible = false;
            return;
        }

        GpgInfoTabPage.IsVisible = true;
        int index = CommitInfoTabControl.Items.IndexOf(TreeTabPage);
        Debug.Assert(index != -1, "TabControl should contain file tree tab page");
        CommitInfoTabControl.InsertIfNotExists(index + 1, GpgInfoTabPage);

        if (CommitInfoTabControl.SelectedItem == GpgInfoTabPage)
        {
            FillGpgInfo();
        }
    }

    private void FillGpgInfo()
    {
        if (!GpgInfoTabPage.IsVisible
            || CommitInfoTabControl.SelectedItem != GpgInfoTabPage
            || RevisionGrid.SelectedRevision is not GitRevision revision
            || revision.IsArtificial)
        {
            return;
        }

        if (_gpgInfoLoaded && ReferenceEquals(_gpgInfoRevision, revision))
        {
            revisionGpgInfo1.DisplayGpgInfo(_gpgInfo);
            return;
        }

        if (ReferenceEquals(_gpgInfoLoadingRevision, revision) || _controller is null)
        {
            return;
        }

        _gpgInfoLoadingRevision = revision;
        CancellationToken cancellationToken = _gpgInfoSequence.Next();
        _loadOperations.FileAndForget(() => FillGpgInfoAsync(revision, cancellationToken));
    }

    private void ArchiveToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = RevisionGrid.GetSelectedRevisions();
        if (revisions.Count is (< 1 or > 2))
        {
            MessageBoxes.SelectOnlyOneOrTwoRevisions(this);
            return;
        }

        GitRevision mainRevision = revisions[0];
        GitRevision? diffRevision = revisions.Count == 2 ? revisions[1] : null;
        UICommands.StartArchiveDialog(this, mainRevision, diffRevision);
    }

    private void EditMailMapToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartMailMapDialog(this);
    }

    private void EditLocalGitConfigToolStripMenuItemClick(object sender, EventArgs e)
    {
        string fileName = Path.Combine(Module.ResolveGitInternalPath("config"));
        UICommands.StartFileEditorDialog(fileName, showWarning: true);
    }

    private void CompressGitDatabaseToolStripMenuItemClick(object sender, EventArgs e)
    {
        FormProcess.ReadDialog(this, UICommands, arguments: "gc", Module.WorkingDir, input: null, useDialogSettings: true);
    }

    private void recoverLostObjectsToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartVerifyDatabaseDialog(this);
    }

    private void ManageRemoteRepositoriesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartRemotesDialog(this);
    }

    private void GitStatusMonitorStateChanged(object? sender, GitStatusMonitorStateEventArgs e)
    {
        if (e.State != GitStatusMonitorState.Stopped)
        {
            return;
        }

        // fall back to operation without info in the button
        UpdateCommitButtonAndGetBrush(status: null, showCount: false);
        RevisionGrid.UpdateArtificialCommitCount(status: null);

        // Cross-platform constraint: the taskbar shell also carries the macOS Dock, so it decides the main-window check.
        if (TaskbarManager.RunningWithMainWindow)
        {
            TaskbarManager.Instance.SetOverlayIcon(null, "");
        }

        _lastBrush = null;
    }

    private void GitWorkingDirectoryStatusChanged(object? sender, GitWorkingDirectoryStatusEventArgs? e)
    {
        IReadOnlyList<GitItemStatus>? status = e?.ItemStatuses;

        bool countToolbar = AppSettings.ShowGitStatusInBrowseToolbar;
        bool countArtificial = AppSettings.ShowGitStatusForArtificialCommits && AppSettings.RevisionGraphShowArtificialCommits;

        IBrush brush = UpdateCommitButtonAndGetBrush(status, countToolbar);

        RevisionGrid.UpdateArtificialCommitCount(countArtificial ? status : null);

        if (countToolbar || countArtificial)
        {
            UpdateStatusInTaskbar();
        }

        return;

        void UpdateStatusInTaskbar()
        {
            // Cross-platform constraint: the taskbar shell also carries the macOS Dock, so it decides the main-window check.
            if (!TaskbarManager.RunningWithMainWindow)
            {
                return;
            }

            if (ReferenceEquals(brush, _lastBrush))
            {
                TaskbarManager.Instance.SetOverlayIcon(_overlayIconByBrush[_lastBrush], "");
                return;
            }

            _lastBrush = brush;

            if (!_overlayIconByBrush.TryGetValue(brush, out TaskbarIcon? overlay))
            {
                const int imgDim = 32;
                const int dotDim = 15;
                const int pad = 2;

                // Framework constraint: Avalonia draws an antialiased ellipse into a cleared render-target bitmap instead of GDI+ Graphics.
                using RenderTargetBitmap bmp = new(new PixelSize(imgDim, imgDim));
                using (DrawingContext g = bmp.CreateDrawingContext())
                {
                    g.DrawEllipse(brush, null, new Rect(imgDim - dotDim - pad, imgDim - dotDim - pad, dotDim, dotDim));
                }

                overlay = TaskbarIcon.FromBitmap(bmp);
                _overlayIconByBrush.Add(brush, overlay);
            }

            TaskbarManager.Instance.SetOverlayIcon(overlay, "");

            _windowsJumpListManager?.UpdateCommitIcon(toolStripButtonCommit.Icon!);
        }
    }

    private void RefreshPushButton(IGitModule module, string branchName)
    {
        if (_aheadBehindDataProvider is null
            || !AppSettings.ShowAheadBehindData
            || string.IsNullOrWhiteSpace(branchName))
        {
            toolStripButtonPush.ResetToDefaultState();
            return;
        }

        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(async () =>
        {
            // Always query only current branch here
            // because, due to race condition with left panel async refresh:
            // * when there are a lot of branches, we end up here 1st (and so, we want only the current branch data
            // because getting ahead - behind data for all branches will be (very ?) long
            // * when there are few branches, we will end up here not in 1st
            // and the data will be taken from cache (so what we pass as argument is kind of useless)
            IReadOnlyDictionary<string, AheadBehindData>? aheadBehindData = await Task.Run(
                () => _aheadBehindDataProvider.GetData(branchName),
                cancellationToken);
            await Dispatcher.UIThread.InvokeAsync(
                () =>
                {
                    if (!ReferenceEquals(module, Module)
                        || !string.Equals(branchName, Module.GetSelectedBranch(), StringComparison.Ordinal))
                    {
                        return;
                    }

                    toolStripButtonPush.DisplayAheadBehindInformation(
                        aheadBehindData,
                        branchName,
                        GetShortcutKeyTooltipString(Command.Push));
                },
                DispatcherPriority.Normal,
                cancellationToken);
        });
    }

    private void RebaseToolStripMenuItemClick(object sender, EventArgs e)
    {
        IReadOnlyList<GitRevision> revisions = RevisionGrid.GetSelectedRevisions();

        if (revisions.Count == 0 || revisions[0].IsArtificial)
        {
            return;
        }

        string onto = revisions[0].ObjectId.ToString(); // 2nd selected commit
        if (revisions.Count == 2)
        {
            // Set defaults in rebase form to rebase commits defined by the range *from* first selected commit *to* HEAD
            // *onto* 2nd selected commit
            string from = revisions[1].ObjectId.ToShortString(); // 1st selected commit (excluded from rebase)
            string to = RevisionGrid.CurrentBranch.Value; // current branch checked out (HEAD)

            UICommands.StartRebaseDialog(this, from, to, onto, interactive: false, startRebaseImmediately: false);
        }
        else
        {
            UICommands.StartRebaseDialog(this, onto);
        }
    }

    private void CommitInfoTabControl_SelectedIndexChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Avalonia bubbles child selections; WinForms raises this only for a tab change.
        if (!ReferenceEquals(e.Source, CommitInfoTabControl))
        {
            return;
        }

        object? selectedTab = CommitInfoTabControl.SelectedItem;
        bool selectingGpgInfo = selectedTab == GpgInfoTabPage;
        if (!selectingGpgInfo)
        {
            // Avalonia is still updating the selection indices, so refresh dynamic tabs after this event.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_loadOperationsCancellationTokenSource.IsCancellationRequested
                    && ReferenceEquals(selectedTab, CommitInfoTabControl.SelectedItem))
                {
                    RefreshSelection();
                }
            });
        }

        if (CommitInfoTabControl.SelectedItem == TreeTabPage)
        {
            // The hidden file pane defers hotkey loading until its tab is first selected.
            fileTree.ReloadHotkeys();
            fileTree.SwitchFocus(alreadyContainedFocus: false);
        }
        else if (CommitInfoTabControl.SelectedItem == DiffTabPage)
        {
            revisionDiff.ReloadHotkeys();

            // workaround to avoid focusing the "filter files" combobox
            revisionDiff.SwitchFocus(alreadyContainedFocus: false);
        }
        else if (selectingGpgInfo)
        {
            // Avalonia keeps the revision prepared by the selection event while the GPG tab receives focus.
            FillGpgInfo();
            revisionGpgInfo1.Focus();
        }
        else if (CommitInfoTabControl.SelectedItem == _consoleTabPage)
        {
            StartTerminal();
        }
    }

    private void ToolStripButtonPushClick(object sender, EventArgs e)
    {
        PushToolStripMenuItemClick(sender, e);
    }

    private void ManageSubmodulesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartSubmodulesDialog(this);
        UpdateSubmodulesStructure();
    }

    private void UpdateSubmoduleToolStripMenuItemClick(object? sender, EventArgs e)
    {
        if (sender is MenuItem { Tag: string submodule } && Module.SuperprojectModule is not null)
        {
            FormProcess.ShowDialog(
                this,
                UICommands,
                arguments: Commands.SubmoduleUpdate(submodule),
                Module.SuperprojectModule.WorkingDir,
                input: null,
                useDialogSettings: true);
        }

        RefreshRevisions();
    }

    private void UpdateAllSubmodulesToolStripMenuItemClick(object? sender, EventArgs e)
    {
        UICommands.StartUpdateSubmodulesDialog(this);
        UpdateSubmodulesStructure();
    }

    private void SynchronizeAllSubmodulesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartSyncSubmodulesDialog(this);
        UpdateSubmodulesStructure();
    }

    private void ToolStripSplitStashButtonClick(object sender, EventArgs e)
    {
        UICommands.StartStashDialog(this);
        UpdateStashCount();
    }

    private void StashChangesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StashSave(this, AppSettings.IncludeUntrackedFilesInManualStash);
        UpdateStashCount();
    }

    private void StashStagedToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StashStaged(this);
        UpdateStashCount();
    }

    private void StashPopToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StashPop(this);
        UpdateStashCount();
    }

    private void ManageStashesToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartStashDialog(this);
        UpdateStashCount();
    }

    private void CreateStashToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartStashDialog(this, manageStashes: false);
        UpdateStashCount();
    }

    private void PluginSettingsToolStripMenuItemClick(object sender, EventArgs e)
        => UICommands.StartPluginSettingsDialog(this);

    private void RepoSettingsToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartRepoSettingsDialog(this);
    }

    private void CloseToolStripMenuItemClick(object sender, EventArgs e)
    {
        SetWorkingDir(string.Empty);
    }

    private void CleanupToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCleanupRepositoryDialog(this);
    }

    public void SetWorkingDir(string? path, ObjectId selectedId = default, ObjectId firstId = default)
    {
        RevisionGrid.SelectedId = selectedId;
        RevisionGrid.FirstId = firstId;
        ChangeWorkingDirectory(path ?? string.Empty);
    }

    private void SetGitModule(object? sender, GitModuleEventArgs e)
    {
        IGitModule module = e.GitModule;
        string originalWorkingDir = Module.WorkingDir;
        HideVariableMainMenuItems();
        PluginRegistry.Unregister(UICommands);
        _gitStatusMonitor?.InvalidateGitWorkingDirectoryStatus();
        _submoduleStatusProvider?.Init();
        repoObjectsTree.ClearTrees();

        // Reset branch colors whenever we open a new repository
        module.ResetRemoteColors();

        UICommands = UICommands.WithGitModule(module);

        // Invalidate the cached worktree list and the in-flight fetch chain when the
        // repository changes so the previous repository's entries don't linger in the dropdown
        // while the new repository's fetch is pending (or indefinitely if it fails) and the
        // new repository's fetch runs immediately (see #13059). The previous value is
        // retained only for refreshes of the same repository.
        if (!string.Equals(originalWorkingDir, Module.WorkingDir, FileSystemPath.Comparison))
        {
            _workTreeListProvider.Value.Reset();
        }

        RevisionGrid.OnRepositoryChanged();

        // The native dashboard also clears the old repository's filters when its working directory changes.
        bool isValidGitWorkingDir = Module.IsValidGitWorkingDir();
        RevisionGrid.SuspendRefreshRevisions();
        try
        {
            if (isValidGitWorkingDir)
            {
                string path = Module.WorkingDir;
                AppSettings.RecentWorkingDir.Value = path;

                HideDashboard();
            }

            if (!string.Equals(originalWorkingDir, Module.WorkingDir, FileSystemPath.Comparison))
            {
                ChangeTerminalActiveFolder(Module.WorkingDir);

#if DEBUG
                if (isValidGitWorkingDir)
                {
                    // Current encodings
                    Debug.WriteLine($"Encodings for {Module.WorkingDir}");
                    Debug.WriteLine($"Files content encoding: {Module.FilesEncoding.EncodingName}");
                    Debug.WriteLine($"Commit encoding: {Module.CommitEncoding.EncodingName}");
                    if (Module.LogOutputEncoding.CodePage != Module.CommitEncoding.CodePage)
                    {
                        Debug.WriteLine($"Log output encoding: {Module.LogOutputEncoding.EncodingName}");
                    }
                }
#endif

                // Reset the filter when switching repos

                // If we're applying custom branch or revision filters - reset them
                RevisionGrid.ResetAllFilters();
                ToolStripFilters.ClearQuickFilters();
                revisionDiff.RepositoryChanged();

                _selectedRevisionUpdatedTargets = UpdateTargets.None;
            }

            if (isValidGitWorkingDir)
            {
                RevisionInfo.SetRevisionWithChildren(revision: null, children: []);
            }
        }
        finally
        {
            // The refresh must not be skipped if anything above failed, the grid would keep displaying
            // the revisions of the previous repository, and the suspend counter would stay unbalanced.
            RevisionGrid.ResumeRefreshRevisions();

            if (isValidGitWorkingDir)
            {
                RefreshRevisions();
                SetShortcutKeyDisplayStringsFromHotkeySettings();
            }
        }

        if (!isValidGitWorkingDir)
        {
            InternalInitialize();
        }

        RegisterPlugins();
    }

    private void FileExplorerToolStripMenuItemClick(object sender, EventArgs e)
    {
        OsShellUtil.OpenWithFileExplorer(Module.WorkingDir);
    }

    private void CreateBranchToolStripMenuItemClick(object sender, EventArgs e)
    {
        UICommands.StartCreateBranchDialog(this, RevisionGrid.LatestSelectedRevision?.ObjectId ?? default);
    }

    private void editGitAttributesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        UICommands.StartEditGitAttributesDialog(this);
    }

    private void deleteIndexLockToolStripMenuItem_Click(object sender, EventArgs e)
    {
        try
        {
            Module.UnlockIndex(includeSubmodules: true);
        }
        catch (FileDeleteException exception)
        {
            throw new UserExternalOperationException(
                _indexLockCantDelete.Text,
                new ExternalOperationException(
                    arguments: exception.FileName,
                    workingDirectory: Module.WorkingDir,
                    innerException: exception));
        }
    }

    private void BisectClick(object sender, EventArgs e)
    {
        using FormBisect form = new(RevisionGrid);
        form.ShowDialog(this);
        RefreshRevisions();
    }

    private void CurrentBranchDropDownOpening(object? sender, EventArgs e)
    {
        BranchSelectFlyout.Items.Clear();
        MenuItem checkout = new()
        {
            Header = checkoutBranchToolStripMenuItem.Header,
            InputGesture = KeysMapper.ToKeyGesture(GetShortcutKeys(Command.CheckoutBranch)),
            Icon = new Image
            {
                Width = 16,
                Height = 16,
                Source = Images.BranchCheckout,
            },
        };
        WinFormsToolStripMenuSizer.SetShortcutDisplayString(checkout, GetShortcutKeyDisplayString(Command.CheckoutBranch));
        checkout.Click += (_, _) => QueueBranchCheckout();
        BranchSelectFlyout.Items.Add(checkout);
        BranchSelectFlyout.Items.Add(new Separator());

        // Make sure there are never more than a 100 branches added to the menu
        // Git Extensions will hang when the drop down is too large...
        foreach (IGitRef branch in Module.GetRefs(RefsFilter.Heads).Take(100))
        {
            if (branch.ObjectId.IsZero)
            {
                throw new InvalidOperationException($"Branch '{branch.Name}' has no ObjectId.");
            }

            bool isBranchVisible = ((ICheckRefs)RevisionGrid).Contains(branch.ObjectId);
            DrawingColor menuBackColor = AvaloniaThemeResources.ResolveSystemColor(
                ThemeModule.Settings,
                KnownColor.Menu);
            MenuItem item = new()
            {
                // WinForms treats underscores literally; escape Avalonia's mnemonic marker only.
                Header = branch.Name.Replace("_", "__", StringComparison.Ordinal),
                Icon = new Image
                {
                    Width = 16,
                    Height = 16,
                    Source = (isBranchVisible ? Images.Branch : Images.EyeClosed).AdaptLightness(),
                },
                Foreground = isBranchVisible
                    ? branchSelect.Foreground
                    : new SolidColorBrush(AvaloniaThemeResources.ToMediaColor(
                        DrawingColor.Silver.AdaptForeColor(menuBackColor))),
            };

            item.Classes.Add("gitextensions-branch-entry");
            item.Click += (_, _) => QueueBranchCheckout(branch.Name);
            BranchSelectFlyout.Items.Add(item);
        }
    }

    private void _forkCloneMenuItem_Click(object? sender, EventArgs e)
    {
        IRepositoryHostPlugin? repoHost = PluginRegistry.GitHosters.FirstOrDefault();
        if (repoHost is null)
        {
            MessageBoxes.ShowError(this, _noReposHostPluginLoaded.Text, TranslatedStrings.Error);
            return;
        }

        UICommands.StartCloneForkFromHoster(
            this,
            repoHost,
            SetGitModule);
    }

    private void _viewPullRequestsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (TryGetRepositoryHost(out IRepositoryHostPlugin? repoHost))
        {
            UICommands.StartPullRequestsDialog(this, repoHost);
        }
    }

    private void _createPullRequestToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (TryGetRepositoryHost(out IRepositoryHostPlugin? repoHost))
        {
            UICommands.StartCreatePullRequest(this, repoHost);
        }
    }

    private void _addUpstreamRemoteToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (TryGetRepositoryHost(out IRepositoryHostPlugin? repoHost))
        {
            UICommands.AddUpstreamRemote(this, repoHost);
        }
    }

    private bool TryGetRepositoryHost([NotNullWhen(returnValue: true)] out IRepositoryHostPlugin? repoHost)
    {
        repoHost = PluginRegistry.TryGetGitHosterForModule(Module);
        if (repoHost is not null)
        {
            return true;
        }

        MessageBoxes.Show(
            this,
            _noReposHostFound.Text,
            TranslatedStrings.Error,
            WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error);
        return false;
    }

    public static readonly string HotkeySettingsName = "Browse";

    internal enum Command
    {
        // Focus or visuals
        FocusLeftPanel = 25,
        FocusRevisionGrid = 3,
        FocusCommitInfo = 4,
        FocusDiff = 5,
        FocusFileTree = 6,
        FocusGpgInfo = 26,
        FocusGitConsole = 29,
        FocusBuildServerStatus = 30,
        FocusOutputHistoryAndToggleIfPanel = 47,
        FocusNextTab = 31,
        FocusPrevTab = 32,

        FocusFilter = 18,

        ToggleLeftPanel = 21,

        // START menu
        OpenRepo = 45,

        // DASHBOARD menu

        // REPOSITORY menu
        CloseRepository = 15,
        ManageWorkTrees = 49,

        // COMMANDS menu
        Commit = 7,
        CheckoutBranch = 10,
        PullOrFetch = 39,
        Push = 40,
        CreateBranch = 41,
        MergeBranches = 42,
        CreateTag = 43,
        Rebase = 44,

        // PLUGINS menu

        // TOOLS menu
        GitBash = 0,
        GitGui = 1,
        GitGitK = 2,
        OpenSettings = 20,

        // HELP menu

        // Toolbar
        AddNotes = 8,
        FindFileInSelectedCommit = 9,
        QuickPullOrFetch = 48, // Default user action configured in toolbar
        QuickFetch = 11,
        QuickPull = 12,
        QuickPush = 13,
        Stash = 16,
        StashStaged = 46,
        StashPop = 17,
        GoToSuperproject = 27,
        GoToSubmodule = 28,

        // Diff or File Tree tab
        OpenWithDifftool = 19,
        EditFile = 22,
        OpenAsTempFile = 23,
        OpenAsTempFileWith = 24,
        OpenWithDifftoolFirstToLocal = 33,
        OpenWithDifftoolSelectedToLocal = 34,

        // Revision grid
        OpenCommitsWithDifftool = 35,
        ToggleBetweenArtificialAndHeadCommits = 36,
        GoToChild = 37,
        GoToParent = 38,

        /* deprecated: RotateApplicationIcon = 14, */
    }

    private void AddNotes()
    {
        GitRevision? revision = RevisionGrid.SelectedRevision;
        if (revision?.IsArtificial is not false)
        {
            return;
        }

        Module.EditNotes(revision.ObjectId);
        FillCommitInfo(revision);
    }

    private void FindFileInSelectedCommit()
    {
        IReadOnlyList<GitRevision> selectedRevisions = RevisionGrid.GetSelectedRevisions();
        if (selectedRevisions.Count > 1 || (selectedRevisions.Count == 1 && selectedRevisions[0].IsArtificial))
        {
            GitRevision potentialRevision = selectedRevisions[0];
            ObjectId targetCommit = potentialRevision.IsArtificial ? RevisionGrid.CurrentCheckout : potentialRevision.ObjectId;
            RevisionGrid.SetSelectedRevision(targetCommit);
        }

        CommitInfoTabControl.SelectedItem = TreeTabPage;

        AppSettings.ShowSplitViewLayout.Value = true;
        RefreshSplitViewLayout();

        fileTree.ExecuteCommand(RevisionDiffControl.Command.FindFile);
    }

    private void QuickFetch()
    {
        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforeFetch, this);
        if (!success)
        {
            return;
        }

        success = FormProcess.ShowDialog(
            this,
            UICommands,
            arguments: Module.FetchCmd(string.Empty, string.Empty, string.Empty),
            Module.WorkingDir,
            input: null,
            useDialogSettings: true);
        if (!success)
        {
            return;
        }

        ScriptsRunner.RunEventScripts(ScriptEvent.AfterFetch, this);
        UICommands.RepoChangedNotifier.Notify();
    }

    public override bool ProcessHotkey(Keys keyData)
    {
        if (IsDesignMode || !HotkeysEnabled)
        {
            return false;
        }

        // Avalonia resolves menu access keys after the window key handler; preserve WinForms menu precedence.
        string? gesture = KeysMapper.ToKeyGesture(keyData)?.ToString();
        MenuItem? accessKeyMenu = gesture is null
            ? null
            : mainMenuStrip.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => string.Equals(
                    AutomationProperties.GetAccessKey(item),
                    gesture,
                    StringComparison.OrdinalIgnoreCase));
        if (accessKeyMenu is not null)
        {
            // Use the menu keyboard route so the first command is selected when the popup opens.
            mainMenuStrip.ActivateAccessKey(accessKeyMenu);
            return true;
        }

        if (repoObjectsTree.IsKeyboardFocusWithin && repoObjectsTree.ProcessHotkey(keyData))
        {
            return true;
        }

        // generic handling of this form's hotkeys (upstream)
        KeyModifiers previousModifiers = _pushActivationModifiers;
        _pushActivationModifiers = KeysMapper.ToKeyGesture(keyData)?.KeyModifiers ?? KeyModifiers.None;
        try
        {
            if (base.ProcessHotkey(keyData))
            {
                return true;
            }
        }
        finally
        {
            _pushActivationModifiers = previousModifiers;
        }

        object? focused = FocusManager?.GetFocusedElement();

        // downstream (without keys for quick search and without keys for text selection and copy e.g. in CommitInfo)
        // but allow routing Ctrl+A away from RevisionGridControl in order to not select all revisions
        if (focused is TextBox && GitExtensionsControl.IsTextEditKey(keyData, multiLine: true))
        {
            return false;
        }

        // route to visible controls which have their own hotkeys
        return (keyData != (WinFormsShims.Keys.Control | WinFormsShims.Keys.A) && RevisionGrid.ProcessHotkey(keyData))
            || (CommitInfoTabControl.SelectedItem == DiffTabPage && revisionDiff.ProcessHotkey(keyData))
            || (CommitInfoTabControl.SelectedItem == TreeTabPage && fileTree.ProcessHotkey(keyData));
    }

    protected override bool ExecuteCommand(int cmd)
    {
        switch ((Command)cmd)
        {
            case Command.GitBash: userShell_Click(userShell, EventArgs.Empty); break;
            case Command.GitGui: Module.RunGui(); break;
            case Command.GitGitK: Module.RunGitK(); break;
            case Command.FocusLeftPanel:
                if (leftPanel.IsVisible)
                {
                    repoObjectsTree.Focus();
                }

                break;
            case Command.FocusRevisionGrid: RevisionGrid.FocusRevisionGrid(); break;
            case Command.FocusCommitInfo:
                if (AppSettings.CommitInfoPosition == CommitInfoPosition.BelowList)
                {
                    CommitInfoTabControl.SelectedItem = CommitInfoTabPage;
                }

                RevisionInfo.Focus();
                break;
            case Command.FocusDiff:
                bool diffAlreadyContainedFocus = revisionDiff.IsKeyboardFocusWithin;
                CommitInfoTabControl.SelectedItem = DiffTabPage;
                revisionDiff.SwitchFocus(diffAlreadyContainedFocus);
                break;
            case Command.FocusFileTree:
                bool fileTreeAlreadyContainedFocus = fileTree.IsKeyboardFocusWithin;
                CommitInfoTabControl.SelectedItem = TreeTabPage;
                fileTree.SwitchFocus(fileTreeAlreadyContainedFocus);
                break;
            case Command.FocusGpgInfo when GpgInfoTabPage.IsVisible:
                CommitInfoTabControl.SelectedItem = GpgInfoTabPage;
                revisionGpgInfo1.Focus();
                break;
            case Command.FocusGitConsole:
                FillTerminalTab();
                if (_consoleTabPage is not null)
                {
                    CommitInfoTabControl.SelectedItem = _consoleTabPage;
                    StartTerminal();
                }

                break;
            case Command.FocusOutputHistoryAndToggleIfPanel:
                return _outputHistoryController?.FocusAndToggleIfPanel() ?? false;
            case Command.FocusBuildServerStatus:
                if (_buildReportTabPageExtension?.Control is Control buildReport)
                {
                    TabItem? tab = CommitInfoTabControl.Items.OfType<TabItem>()
                        .FirstOrDefault(item => ReferenceEquals(item.Content, buildReport));
                    if (tab is not null)
                    {
                        CommitInfoTabControl.SelectedItem = tab;
                        buildReport.Focus();
                    }
                }

                break;
            case Command.FocusFilter: ToolStripFilters.SetFocus(); break;
            case Command.ToggleLeftPanel: toggleLeftPanel_Click(this, EventArgs.Empty); break;
            case Command.OpenSettings: OnShowSettingsClick(this, EventArgs.Empty); break;
            case Command.FocusNextTab: FocusNextWorkspaceTab(forward: true); break;
            case Command.FocusPrevTab: FocusNextWorkspaceTab(forward: false); break;
            case Command.Commit: CommitToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.AddNotes: AddNotes(); break;
            case Command.FindFileInSelectedCommit: FindFileInSelectedCommit(); break;
            case Command.GoToSuperproject: toolStripButtonLevelUp_ButtonClick(toolStripButtonLevelUp, EventArgs.Empty); break;
            case Command.GoToSubmodule: toolStripButtonLevelUp.ShowDropDown(); break;
            case Command.CheckoutBranch: CheckoutBranchToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.QuickFetch: QuickFetch(); break;
            case Command.QuickPull: DoPull(pullAction: GitPullAction.Merge, isSilent: true); break;
            case Command.QuickPullOrFetch: ToolStripButtonPullClick(this, EventArgs.Empty); break;
            case Command.QuickPush: UICommands.StartPushDialog(this, pushOnShow: true); break;
            case Command.Stash: UICommands.StashSave(this, AppSettings.IncludeUntrackedFilesInManualStash); break;
            case Command.StashStaged: UICommands.StashStaged(this); break;
            case Command.StashPop: UICommands.StashPop(this); break;
            case Command.OpenCommitsWithDifftool: RevisionGrid.DiffSelectedCommitsWithDifftool(); break;
            case Command.OpenWithDifftool: OpenWithDifftool(); break;
            case Command.OpenWithDifftoolFirstToLocal: OpenWithDifftoolFirstToLocal(); break;
            case Command.OpenWithDifftoolSelectedToLocal: OpenWithDifftoolSelectedToLocal(); break;
            case Command.EditFile: EditFile(); break;
            case Command.OpenAsTempFile when fileTree.IsEffectivelyVisible && TopLevel.GetTopLevel(fileTree) == this: fileTree.ExecuteCommand(RevisionDiffControl.Command.OpenAsTempFile); break;
            case Command.OpenAsTempFileWith when fileTree.IsEffectivelyVisible && TopLevel.GetTopLevel(fileTree) == this: fileTree.ExecuteCommand(RevisionDiffControl.Command.OpenAsTempFileWith); break;
            case Command.ToggleBetweenArtificialAndHeadCommits: RevisionGrid?.ExecuteCommand(RevisionGridControl.Command.ToggleBetweenArtificialAndHeadCommits); break;
            case Command.GoToChild: RestoreFileStatusListFocus(() => RevisionGrid?.ExecuteCommand(RevisionGridControl.Command.GoToChild)); break;
            case Command.GoToParent: RestoreFileStatusListFocus(() => RevisionGrid?.ExecuteCommand(RevisionGridControl.Command.GoToParent)); break;
            case Command.PullOrFetch: PullToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.Push: PushToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.CreateBranch: CreateBranchToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.MergeBranches: MergeBranchToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.CreateTag: TagToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.Rebase: RebaseToolStripMenuItemClick(this, EventArgs.Empty); break;
            case Command.ManageWorkTrees: manageWorktreeToolStripMenuItem_Click(this, EventArgs.Empty); break;
            case Command.OpenRepo: OpenRepositoryDialog(); break;
            case Command.CloseRepository: ChangeWorkingDirectory(string.Empty); break;
            default: return base.ExecuteCommand(cmd);
        }

        return true;

        void OpenWithDifftool()
        {
            if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
            {
                revisionDiff.ExecuteCommand(RevisionDiffControl.Command.OpenWithDifftool);
            }
            else if (fileTree.IsEffectivelyVisible && TopLevel.GetTopLevel(fileTree) == this)
            {
                fileTree.ExecuteCommand(RevisionDiffControl.Command.OpenWithDifftool);
            }
        }

        void OpenWithDifftoolFirstToLocal()
        {
            if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
            {
                revisionDiff.ExecuteCommand(RevisionDiffControl.Command.OpenWithDifftoolFirstToLocal);
            }
        }

        void OpenWithDifftoolSelectedToLocal()
        {
            if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
            {
                revisionDiff.ExecuteCommand(RevisionDiffControl.Command.OpenWithDifftoolSelectedToLocal);
            }
        }

        void EditFile()
        {
            if (revisionDiff.IsEffectivelyVisible && TopLevel.GetTopLevel(revisionDiff) == this)
            {
                revisionDiff.ExecuteCommand(RevisionDiffControl.Command.EditFile);
            }
            else if (fileTree.IsEffectivelyVisible && TopLevel.GetTopLevel(fileTree) == this)
            {
                fileTree.ExecuteCommand(RevisionDiffControl.Command.EditFile);
            }
        }

        void RestoreFileStatusListFocus(Action action)
        {
            bool restoreFocus = revisionDiff.IsKeyboardFocusWithin;

            action();

            if (restoreFocus)
            {
                revisionDiff.SwitchFocus(alreadyContainedFocus: false);
            }
        }
    }

    internal bool ExecuteCommand(Command cmd)
    {
        return ExecuteCommand((int)cmd);
    }

    public static void OpenContainingFolder(FileStatusList diffFiles, IGitModule module)
    {
        string workingDir = module.WorkingDir;
        if (diffFiles.SelectedFolder is RelativePath relativePath)
        {
            OpenInContainingFolder(workingDir, relativePath.Length == 0 ? string.Empty : $"{relativePath.Value}/");
            return;
        }

        foreach (FileStatusItem item in diffFiles.SelectedItems)
        {
            OpenInContainingFolder(workingDir, item.Item.Name);
        }

        return;

        static void OpenInContainingFolder(string workingDir, string relativePath)
        {
            string filePath = Path.Combine(workingDir, relativePath.ToNativePath());
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                FormBrowseUtil.ShowFileOrParentFolderInFileExplorer(filePath);
            }
        }
    }

    private void SetSplitterPositions()
    {
        if (_splitterManager is null)
        {
            return;
        }

        MainSplitContainer.ColumnDefinitions[0].MinWidth = leftPanel.IsVisible ? 192 : 0;
        _splitterManager.AddSplitter(
            nameof(MainSplitContainer),
            getDistance: () => leftPanel.IsVisible && RightSplitContainer.IsVisible && MainSplitContainer.ColumnDefinitions[0].ActualWidth > 0
                ? MainSplitContainer.ColumnDefinitions[0].ActualWidth : _leftPanelWidth.Value,
            setDistance: value =>
            {
                _leftPanelWidth = new GridLength(value);
                if (leftPanel.IsVisible && RightSplitContainer.IsVisible)
                {
                    MainSplitContainer.ColumnDefinitions[0].Width = _leftPanelWidth;
                }
            },
            getSize: () => MainSplitContainer.Bounds.Width,
            fixedPanel: FixedPanel.Panel1,
            panel1MinSize: 192,
            getPanel1Collapsed: () => !leftPanel.IsVisible,
            setPanel1Collapsed: value => SetMainPanelCollapsed(panel1: true, value),
            getPanel2Collapsed: () => !RightSplitContainer.IsVisible,
            setPanel2Collapsed: value => SetMainPanelCollapsed(panel1: false, value),
            visibilityControls: [leftPanel, RightSplitContainer]);
        _splitterManager.AddSplitter(
            nameof(RevisionsSplitContainer),
            getDistance: () => AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList
                ? GetCommitInfoWidth() : RevisionsSplitContainer.Bounds.Width - GetCommitInfoWidth(),
            setDistance: value =>
            {
                _commitInfoWidth = new GridLength(AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList
                    ? value : Math.Max(0, RevisionsSplitContainer.Bounds.Width - value));
                ApplyRevisionsSplitLayout();
            },
            getSize: () => RevisionsSplitContainer.Bounds.Width,
            getPanel1Collapsed: () => !(AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList ? commitInfoLeftHost.IsVisible : RevisionGridContainer.IsVisible),
            setPanel1Collapsed: value => SetRevisionPanelCollapsed(panel1: true, value),
            getPanel2Collapsed: () => !(AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList ? RevisionGridContainer.IsVisible : commitInfoRightHost.IsVisible),
            setPanel2Collapsed: value => SetRevisionPanelCollapsed(panel1: false, value),
            getFixedPanel: () => AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList ? FixedPanel.Panel1 : FixedPanel.Panel2,
            fromLegacyDistance: value => AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList ? value : RevisionsSplitContainer.Bounds.Width - value,
            visibilityControls: [commitInfoLeftHost, RevisionGridContainer, commitInfoRightHost]);
        _splitterManager.AddSplitter(
            nameof(RightSplitContainer),
            getDistance: () => RevisionsSplitContainer.IsVisible && CommitInfoTabControl.IsVisible && RightSplitContainer.RowDefinitions[0].ActualHeight > 0
                ? RightSplitContainer.RowDefinitions[0].ActualHeight : _splitViewTopHeight.Value,
            setDistance: value =>
            {
                _splitViewTopHeight = new GridLength(value);
                _setRightSplitReference?.Invoke(RightSplitContainer.Bounds.Height, value);
                ApplyRightSplitLayout();
            },
            getSize: () => RightSplitContainer.Bounds.Height,
            panel2MinSize: 0,
            getPanel1Collapsed: () => !RevisionsSplitContainer.IsVisible,
            setPanel1Collapsed: value =>
            {
                if (value)
                {
                    CommitInfoTabControl.IsVisible = true;
                }

                RevisionsSplitContainer.IsVisible = !value;
                ApplyRightSplitLayout();
            },
            getPanel2Collapsed: () => !CommitInfoTabControl.IsVisible,
            setPanel2Collapsed: value =>
            {
                if (value)
                {
                    RevisionsSplitContainer.IsVisible = true;
                }

                CommitInfoTabControl.IsVisible = !value;
                ApplyRightSplitLayout();
            },
            visibilityControls: [RevisionsSplitContainer, CommitInfoTabControl]);
        if (_outputHistoryController is OutputHistoryPanelController outputHistoryPanelController)
        {
            _splitterManager.AddSplitter(
                nameof(LeftSplitContainer),
                getDistance: () => outputHistoryPanelController.SplitterSize - outputHistoryPanelController.SplitterDistance - 6,
                setDistance: value => outputHistoryPanelController.SplitterDistance = Math.Max(0, outputHistoryPanelController.SplitterSize - value - 6),
                getSize: () => outputHistoryPanelController.SplitterSize,
                fixedPanel: FixedPanel.Panel2,
                panel2MinSize: 0,
                getPanel1Collapsed: () => outputHistoryPanelController.Panel1Collapsed,
                setPanel1Collapsed: value => outputHistoryPanelController.Panel1Collapsed = value,
                getPanel2Collapsed: () => outputHistoryPanelController.Panel2Collapsed,
                setPanel2Collapsed: value => outputHistoryPanelController.Panel2Collapsed = value,
                fromLegacyDistance: value => outputHistoryPanelController.SplitterSize - value - 6,
                visibilityControls: outputHistoryPanelController.VisibilityControls);
        }

        revisionDiff.InitSplitterManager(_splitterManager);
        fileTree.InitSplitterManager(_splitterManager);
        _splitterManager.RestoreSplitters();

        double GetCommitInfoWidth()
        {
            if (RevisionGridContainer.IsVisible)
            {
                if (AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList && commitInfoLeftHost.IsVisible
                    && RevisionsSplitContainer.ColumnDefinitions[0].ActualWidth > 0)
                {
                    return RevisionsSplitContainer.ColumnDefinitions[0].ActualWidth;
                }

                if (AppSettings.CommitInfoPosition == CommitInfoPosition.RightwardFromList && commitInfoRightHost.IsVisible
                    && RevisionsSplitContainer.ColumnDefinitions[4].ActualWidth > 0)
                {
                    return RevisionsSplitContainer.ColumnDefinitions[4].ActualWidth;
                }
            }

            return _commitInfoWidth.Value;
        }
    }

    private void CommandsToolStripMenuItem_DropDownOpening(object? sender, EventArgs e)
    {
        // Most options do not make sense for artificial commits or no revision selected at all
        IReadOnlyList<GitRevision> selectedRevisions = RevisionGrid.GetSelectedRevisions();
        bool singleNormalCommit = selectedRevisions.Count == 1 && !selectedRevisions[0].IsArtificial;

        // Some commands like stash, undo commit etc has no relation to selections
        // Require that a single commit is selected
        // Some commands like delete branch could be available for artificial as no default is used,
        // but hide for consistency
        // Not operating on selected revision
        bool hasWorkingTree = !Module.IsBareRepository();

        branchToolStripMenuItem.IsEnabled =
        deleteBranchToolStripMenuItem.IsEnabled =
        mergeBranchToolStripMenuItem.IsEnabled =
        checkoutBranchToolStripMenuItem.IsEnabled =
        cherryPickToolStripMenuItem.IsEnabled =
        checkoutToolStripMenuItem.IsEnabled =
        bisectToolStripMenuItem.IsEnabled =
            singleNormalCommit && hasWorkingTree;

        rebaseToolStripMenuItem.IsEnabled =
            selectedRevisions.Count is (1 or 2)
            && selectedRevisions.All(revision => !revision.IsArtificial)
            && hasWorkingTree;

        tagToolStripMenuItem.IsEnabled =
        deleteTagToolStripMenuItem.IsEnabled =
        archiveToolStripMenuItem.IsEnabled =
            singleNormalCommit;

        commitToolStripMenuItem.IsEnabled =
        undoLastCommitToolStripMenuItem.IsEnabled =
        runMergetoolToolStripMenuItem.IsEnabled =
        stashToolStripMenuItem.IsEnabled =
        resetToolStripMenuItem.IsEnabled =
        cleanupToolStripMenuItem.IsEnabled =
        toolStripMenuItemReflog.IsEnabled =
        applyPatchToolStripMenuItem.IsEnabled =
            hasWorkingTree;
    }

    private void PullToolStripMenuItemClick(object? sender, EventArgs e)
    {
        // "Pull/Fetch..." menu item always opens the dialog
        DoPull(pullAction: AppSettings.FormPullAction, isSilent: false);
    }

    private void ToolStripButtonPullClick(object sender, EventArgs e)
    {
        GitPullAction action = AppSettings.DefaultPullAction == GitPullAction.None
            ? AppSettings.FormPullAction
            : AppSettings.DefaultPullAction;

        // Clicking on the Pull button toolbar button will perform the default selected action silently,
        // except if that action is to open the dialog (PullAction.None)
        DoPull(action, isSilent: AppSettings.DefaultPullAction != GitPullAction.None);
    }

    private void pullToolStripMenuItem1_Click(object sender, EventArgs e)
    {
        // "Open Pull Dialog..." toolbar menu item always open the dialog with the current default action
        DoPull(pullAction: AppSettings.FormPullAction, isSilent: false);
    }

    private void mergeToolStripMenuItem_Click(object sender, EventArgs e)
    {
        DoPull(pullAction: GitPullAction.Merge, isSilent: true);
    }

    private void rebaseToolStripMenuItem1_Click(object sender, EventArgs e)
    {
        DoPull(pullAction: GitPullAction.Rebase, isSilent: true);
    }

    private void fetchToolStripMenuItem_Click(object sender, EventArgs e)
    {
        DoPull(pullAction: GitPullAction.Fetch, isSilent: true);
    }

    private void fetchAllToolStripMenuItem_Click(object sender, EventArgs e)
    {
        DoPull(pullAction: GitPullAction.FetchAll, isSilent: true);
    }

    private void fetchPruneAllToolStripMenuItem_Click(object sender, EventArgs e)
    {
        DoPull(pullAction: GitPullAction.FetchPruneAll, isSilent: true);
    }

    private void DoPull(GitPullAction pullAction, bool isSilent)
    {
        if (isSilent)
        {
            UICommands.StartPullDialogAndPullImmediately(this, pullAction: pullAction);
        }
        else
        {
            UICommands.StartPullDialog(this, pullAction: pullAction);
        }
    }

    private void branchSelect_MouseUp(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right)
        {
            return;
        }

        CheckoutBranchToolStripMenuItemClick(sender, e);
        e.Handled = true;
    }

    private void RevisionInfo_CommandClicked(object? sender, CommandEventArgs e)
    {
        // TODO this code duplicated in FormFileHistory.Blame_CommandClick
        switch (e.Command)
        {
            case "gotocommit":
                Validates.NotNull(e.Data);
                if (!Module.TryResolvePartialCommitId(e.Data, out ObjectId commitId)
                    || !RevisionGrid.SetSelectedRevision(commitId))
                {
                    if (commitId.IsZero)
                    {
                        return;
                    }

                    // This may occur at various filters, like AppSettings.ShowOnlyFirstParent
                    // will hide other than the first parent.
                    MessageBoxes.RevisionFilteredInGrid(this, commitId);
                }

                break;
            case "gotobranch":
            case "gototag":
                Validates.NotNull(e.Data);
                CommitData? commit = _commitDataManager.GetCommitData(e.Data);
                if (commit is null)
                {
                    break;
                }

                if (!RevisionGrid.SetSelectedRevision(commit.ObjectId))
                {
                    MessageBoxes.RevisionFilteredInGrid(this, commit.ObjectId);
                }

                break;
            case "navigatebackward":
                RevisionGrid.NavigateBackward();
                break;
            case "navigateforward":
                RevisionGrid.NavigateForward();
                break;
            default:
                throw new InvalidOperationException($"unexpected internal link: {e.Command}/{e.Data}");
        }
    }

    private void SubmoduleToolStripButtonClick(object? sender, EventArgs e)
    {
        if (sender is not MenuItem { Tag: string path })
        {
            return;
        }

        if (!Directory.Exists(path))
        {
            MessageBoxes.SubmoduleDirectoryDoesNotExist(this, path);
            return;
        }

        SetWorkingDir(path);
    }

    private MenuItem CreateSubmoduleMenuItem(SubmoduleInfo info, string textFormat = "{0}")
    {
        MenuItem item = new()
        {
            Width = 200,
            Header = string.Format(textFormat, info.Text),
            Tag = info.Path,
            Icon = CreateSubmoduleMenuIcon(Properties.Images.FolderSubmodule),
            FontWeight = info.Bold ? FontWeight.Bold : FontWeight.Normal,
        };
        item.Click += SubmoduleToolStripButtonClick;
        return item;
    }

    private static void UpdateSubmoduleMenuItemStatus(MenuItem item, SubmoduleInfo info, string textFormat = "{0}")
    {
        if (info.Detailed is null)
        {
            return;
        }

        item.Icon = CreateSubmoduleMenuIcon(GetSubmoduleItemImage(info.Detailed));
        item.Header = string.Format(textFormat, info.Text + info.Detailed.AddedAndRemovedText);

        static IImage GetSubmoduleItemImage(DetailedSubmoduleInfo details)
        {
            return (details.Status, details.IsDirty) switch
            {
                (null, _) => Properties.Images.FolderSubmodule,
                (SubmoduleStatus.FastForward, true) => Properties.Images.SubmoduleRevisionUpDirty,
                (SubmoduleStatus.FastForward, false) => Properties.Images.SubmoduleRevisionUp,
                (SubmoduleStatus.Rewind, true) => Properties.Images.SubmoduleRevisionDownDirty,
                (SubmoduleStatus.Rewind, false) => Properties.Images.SubmoduleRevisionDown,
                (SubmoduleStatus.NewerTime, true) => Properties.Images.SubmoduleRevisionSemiUpDirty,
                (SubmoduleStatus.NewerTime, false) => Properties.Images.SubmoduleRevisionSemiUp,
                (SubmoduleStatus.OlderTime, true) => Properties.Images.SubmoduleRevisionSemiDownDirty,
                (SubmoduleStatus.OlderTime, false) => Properties.Images.SubmoduleRevisionSemiDown,
                (_, true) => Properties.Images.SubmoduleDirty,
                (_, false) => Properties.Images.FileStatusModified,
            };
        }
    }

    private void UpdateSubmodulesStructure()
    {
        // Submodule status is updated on git-status updates. To make sure supermodule status is updated, update immediately (once)
        if (_submoduleStatusProvider is null)
        {
            return;
        }

        ToolTip.SetTip(toolStripButtonLevelUp, string.Empty);
        IGitUICommands commands = UICommands;
        string workingDirectory = commands.Module.WorkingDir;
        CancellationToken cancellationToken = _loadOperationsCancellationTokenSource.Token;
        _loadOperations.FileAndForget(async () =>
        {
            try
            {
                await _submoduleStatusProvider.UpdateSubmodulesStructureAsync(
                    workingDirectory,
                    TranslatedStrings.NoBranch,
                    updateStatus: AppSettings.ShowSubmoduleStatus);
                if (AppSettings.ShowSubmoduleStatus)
                {
                    await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    if (!ReferenceEquals(commands, UICommands))
                    {
                        return;
                    }

                    await TaskScheduler.Default;
                    cancellationToken.ThrowIfCancellationRequested();
                    IReadOnlyList<GitItemStatus> status = new GitModule(
                        commands.GetRequiredService<IGitExecutorProvider>(),
                        workingDirectory).GetAllChangedFilesWithSubmodulesStatus(cancellationToken);
                    await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                    if (!ReferenceEquals(commands, UICommands))
                    {
                        return;
                    }

                    await _submoduleStatusProvider.UpdateSubmodulesStatusAsync(workingDirectory, status, forceUpdate: true);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (GitCommands.Config.GitConfigurationException exception)
            {
                await _loadOperations.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                if (ReferenceEquals(commands, UICommands))
                {
                    MessageBoxes.ShowGitConfigurationExceptionMessage(this, exception);
                }
            }
        });
    }

    private static Image CreateSubmoduleMenuIcon(IImage image)
        => new() { Width = 16, Height = 16, Source = image };

    private void SubmoduleStatusProvider_StatusUpdating(object? sender, EventArgs e)
    {
        IGitUICommands commands = UICommands;
        Dispatcher.UIThread.Post(() =>
        {
            // A native provider notification can already be queued when the window closes.
            if (_loadOperationsCancellationTokenSource.IsCancellationRequested || !ReferenceEquals(commands, UICommands))
            {
                return;
            }

            RemoveSubmoduleButtons();
            SubmoduleFlyout.Items.Add(new MenuItem { Header = _loading.Text });
        });
    }

    private void SubmoduleStatusProvider_StatusUpdated(object? sender, SubmoduleStatusEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_loadOperationsCancellationTokenSource.IsCancellationRequested || e.Token.IsCancellationRequested
                || !SubmoduleTree.IsForCurrentModule(e.Info, Module))
            {
                return;
            }

            if (e.StructureUpdated || _currentSubmoduleMenuItems is null)
            {
                _currentSubmoduleMenuItems = PopulateToolbar(e.Info);
            }

            UpdateSubmoduleMenuStatus(e.Info);
        });
    }

    private List<MenuItem> PopulateToolbar(SubmoduleInfoResult result)
    {
        // Second task: Populate submodule toolbar menu on UI thread.
        RemoveSubmoduleButtons();
        List<MenuItem> newItems = [.. result.OurSubmodules.Select(submodule => CreateSubmoduleMenuItem(submodule))];

        if (result.OurSubmodules.Count == 0)
        {
            newItems.Add(new MenuItem { Header = _noSubmodulesPresent.Text });
        }

        foreach (MenuItem item in newItems)
        {
            SubmoduleFlyout.Items.Add(item);
        }

        if (result.SuperProject is not null)
        {
            SubmoduleFlyout.Items.Add(new Separator());

            // Show top project only if it's not our super project
            if (result.TopProject is not null && result.TopProject != result.SuperProject)
            {
                MenuItem topProjectItem = CreateSubmoduleMenuItem(result.TopProject, _topProjectModuleFormat.Text);
                newItems.Add(topProjectItem);
                SubmoduleFlyout.Items.Add(topProjectItem);
            }

            MenuItem superProjectItem = CreateSubmoduleMenuItem(result.SuperProject, _superprojectModuleFormat.Text);
            newItems.Add(superProjectItem);
            SubmoduleFlyout.Items.Add(superProjectItem);
            foreach (SubmoduleInfo submodule in result.AllSubmodules)
            {
                MenuItem item = CreateSubmoduleMenuItem(submodule);
                newItems.Add(item);
                SubmoduleFlyout.Items.Add(item);
            }

            ToolTip.SetTip(toolStripButtonLevelUp, _goToSuperProject.Text);
        }

        SubmoduleFlyout.Items.Add(new Separator());
        MenuItem updateAllItem = new()
        {
            Header = updateAllSubmodulesToolStripMenuItem.Header,
            Icon = CreateSubmoduleMenuIcon(Properties.Images.SubmodulesUpdate),
        };
        updateAllItem.Click += UpdateAllSubmodulesToolStripMenuItemClick;
        SubmoduleFlyout.Items.Add(updateAllItem);

        if (result.CurrentSubmoduleName is not null)
        {
            MenuItem updateCurrentItem = new()
            {
                Width = 200,
                Header = _updateCurrentSubmodule.Text,
                Tag = Module.WorkingDir,
                Icon = CreateSubmoduleMenuIcon(Properties.Images.FolderSubmodule),
            };
            updateCurrentItem.Click += UpdateSubmoduleToolStripMenuItemClick;
            SubmoduleFlyout.Items.Add(updateCurrentItem);
        }

        return newItems;
    }

    private void UpdateSubmoduleMenuStatus(SubmoduleInfoResult result)
    {
        if (_currentSubmoduleMenuItems is null)
        {
            return;
        }

        Validates.NotNull(result.TopProject);
        Dictionary<string, SubmoduleInfo> infos = result.AllSubmodules.ToDictionary(info => info.Path, info => info);
        infos[result.TopProject.Path] = result.TopProject;
        foreach (MenuItem item in _currentSubmoduleMenuItems)
        {
            if (item.Tag is not string path)
            {
                // not a submodule
                continue;
            }

            if (infos.TryGetValue(path, out SubmoduleInfo? info))
            {
                UpdateSubmoduleMenuItemStatus(item, info);
            }
            else
            {
                DebugHelpers.Fail($"Status info for {path} ({1 + result.AllSubmodules.Count} records) has no match in current nodes ({_currentSubmoduleMenuItems.Count})");
            }
        }
    }

    private void RemoveSubmoduleButtons()
    {
        foreach (MenuItem item in SubmoduleFlyout.Items.OfType<MenuItem>())
        {
            item.Click -= SubmoduleToolStripButtonClick;
            item.Click -= UpdateAllSubmodulesToolStripMenuItemClick;
            item.Click -= UpdateSubmoduleToolStripMenuItemClick;
        }

        SubmoduleFlyout.Items.Clear();
        _currentSubmoduleMenuItems = null;
    }

    private MenuFlyout SubmoduleFlyout => (MenuFlyout)toolStripButtonLevelUp.Flyout!;

    private void toolStripButtonLevelUp_ButtonClick(object? sender, EventArgs e)
    {
        if (Module.SuperprojectModule is not null)
        {
            SetGitModule(sender, new GitModuleEventArgs(Module.SuperprojectModule));
        }
        else
        {
            toolStripButtonLevelUp.ShowDropDown();
        }
    }

    /// <summary>
    /// Adds a tab with console interface to Git over the current working copy. Recreates the terminal on tab activation if user exits the shell.
    /// Uses the configured console emulator (portable shell).
    /// </summary>
    private void FillTerminalTab()
    {
        // Tab page already created
        // Check if there are available console emulators
        if (!AppSettings.ShowConEmuTab
            || _consoleEmulatorsRegistry is null
            || _consoleEmulatorsRegistry.AvailableConsoleEmulators.Count == 0
            || _consoleTabPage is not null)
        {
            return;
        }

        _consoleTabPage = new TabItem
        {
            Header = _consoleTabCaption.Text,
            Name = _consoleTabCaption.Text,
            Icon = Properties.Images.Console,
        };
        _consoleTabPage.Classes.Add("gitextensions-workspace-tab");
        CommitInfoTabControl.Items.Add(_consoleTabPage);
    }

    private void StartTerminal()
    {
        if (_consoleTabPage is null || _consoleEmulatorsRegistry is null)
        {
            return;
        }

        // Delay-create the terminal window when the tab is first selected
        _terminal ??= _consoleEmulatorsRegistry.CreateShellRunner();
        if (_terminal is null)
        {
            return;
        }

        if (!ReferenceEquals(_consoleTabPage.Content, _terminal.Control))
        {
            _consoleTabPage.Content = _terminal.Control;
        }

        if (!_terminal.IsShellRunning)
        {
            _terminal.StartShell(Module.WorkingDir);
        }

        // If terminal control already exists, just focus it
        _terminal.FocusTerminal();
    }

    private void InitializeOutputHistory()
    {
        if (UICommands.GetService(typeof(IOutputHistoryProvider)) is not IOutputHistoryProvider outputHistoryProvider)
        {
            return;
        }

        OutputHistoryControl outputHistoryControl = new();
        _outputHistoryController = AppSettings.ShowOutputHistoryAsTab
            ? new OutputHistoryTabController(
                outputHistoryProvider,
                outputHistoryControl,
                CommitInfoTabControl,
                _outputHistoryTabCaption.Text)
            : new OutputHistoryPanelController(
                outputHistoryProvider,
                outputHistoryControl,
                mainContentGrid,
                outputHistorySplitter,
                outputHistoryPanelHost,
                AppSettings.OutputHistoryPanelVisible);
    }

    public void ChangeTerminalActiveFolder(string path)
    {
        // The PTY runner can receive the latest repository before its asynchronous start completes.
        if (_terminal is not null)
        {
            _terminal.ChangeWorkingDirectory(path);
        }
    }

    private void menuitemSparseWorkingCopy_Click(object sender, EventArgs e)
    {
        UICommands.StartSparseWorkingCopyDialog(this);
    }

    private void toolStripMenuItemReflog_Click(object sender, EventArgs e)
    {
        using FormReflog formReflog = new(UICommands);
        formReflog.ShowDialog(this);
    }

    private void toggleSplitViewLayout_Click(object? sender, EventArgs e)
    {
        RememberWorkspaceDimensions();
        AppSettings.ShowSplitViewLayout.Value = !AppSettings.ShowSplitViewLayout;
        DiagnosticsClient.TrackEvent("Layout change",
            new Dictionary<string, string> { { nameof(AppSettings.ShowSplitViewLayout), AppSettings.ShowSplitViewLayout.ToString() } });
        RefreshSplitViewLayout();
    }

    private void toggleLeftPanel_Click(object? sender, EventArgs e)
    {
        SetMainPanelCollapsed(panel1: true, leftPanel.IsVisible);
        DiagnosticsClient.TrackEvent("Layout change",
            new Dictionary<string, string> { { "ShowLeftPanel", (!leftPanel.IsVisible).ToString() } });

        RefreshLayoutToggleButtonStates();

        if (leftPanel.IsVisible && _hasRuntimeCommands)
        {
            // Refresh the left panel, update visibility of objects separately
            // Get the "main" stash commit, including the reflog selector
            Lazy<IReadOnlyCollection<GitRevision>> getStashRevs = new(() =>
                !AppSettings.ShowStashes
                ? []
                : new RevisionReader(new GitModule(UICommands.GetRequiredService<IGitExecutorProvider>(), UICommands.Module.WorkingDir)).GetStashes(CancellationToken.None));

            RefreshLeftPanel(new FilteredGitRefsProvider(UICommands.Module).GetRefs, getStashRevs, forceRefresh: true);
            repoObjectsTree.RefreshRevisionsLoaded();
        }
    }

    private void CommitInfoPositionClick(object sender, EventArgs e)
    {
        CommitInfoPosition[] positions = Enum.GetValues<CommitInfoPosition>();
        int next = ((int)AppSettings.CommitInfoPosition.Value + 1) % positions.Length;
        SetCommitInfoPosition((CommitInfoPosition)next);
    }

    private void CommitInfoBelowClick(object sender, EventArgs e)
        => SetCommitInfoPosition(CommitInfoPosition.BelowList);

    private void CommitInfoLeftwardClick(object sender, EventArgs e)
        => SetCommitInfoPosition(CommitInfoPosition.LeftwardFromList);

    private void CommitInfoRightwardClick(object sender, EventArgs e)
        => SetCommitInfoPosition(CommitInfoPosition.RightwardFromList);

    private void SetCommitInfoPosition(CommitInfoPosition position)
    {
        RememberWorkspaceDimensions();
        AppSettings.CommitInfoPosition.Value = position;
        DiagnosticsClient.TrackEvent("Layout change",
            new Dictionary<string, string> { { nameof(AppSettings.CommitInfoPosition), AppSettings.CommitInfoPosition.ToString() } });
        ApplyRevisionInfoLayout(refreshCommitInfoPositionToolTip: true);
    }

    private void RefreshSplitViewLayout()
    {
        CommitInfoTabControl.IsVisible = AppSettings.ShowSplitViewLayout;
        DiagnosticsClient.TrackEvent("Layout change",
            new Dictionary<string, string> { { nameof(AppSettings.ShowSplitViewLayout), AppSettings.ShowSplitViewLayout.ToString() } });
        ApplyRightSplitLayout();
        RefreshLayoutToggleButtonStates();
    }

    // Avalonia grids have no collapsed-panel properties; retain their definitions and visibility here.
    private void SetMainPanelCollapsed(bool panel1, bool collapsed)
    {
        if ((panel1 ? !leftPanel.IsVisible : !RightSplitContainer.IsVisible) == collapsed)
        {
            return;
        }

        ColumnDefinition leftColumn = MainSplitContainer.ColumnDefinitions[0];
        if (leftPanel.IsVisible && RightSplitContainer.IsVisible && leftColumn.Width.IsAbsolute && leftColumn.Width.Value > 0)
        {
            _leftPanelWidth = leftColumn.Width;
        }

        if (collapsed)
        {
            if (panel1)
            {
                RightSplitContainer.IsVisible = true;
            }
            else
            {
                leftPanel.IsVisible = true;
            }
        }

        if (panel1)
        {
            leftPanel.IsVisible = !collapsed;
        }
        else
        {
            RightSplitContainer.IsVisible = !collapsed;
        }

        bool bothVisible = leftPanel.IsVisible && RightSplitContainer.IsVisible;
        leftColumn.MinWidth = leftPanel.IsVisible ? 192 : 0;
        leftColumn.Width = leftPanel.IsVisible ? bothVisible ? _leftPanelWidth : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        MainSplitContainer.ColumnDefinitions[1].Width = new GridLength(bothVisible ? 6 : 0);
        MainSplitContainer.ColumnDefinitions[2].Width = RightSplitContainer.IsVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        leftPanelSplitter.IsVisible = bothVisible;
        RefreshLayoutToggleButtonStates();
    }

    private void SetRevisionPanelCollapsed(bool panel1, bool collapsed)
    {
        bool leftward = AppSettings.CommitInfoPosition == CommitInfoPosition.LeftwardFromList;
        Control first = leftward ? commitInfoLeftHost : RevisionGridContainer;
        Control second = leftward ? RevisionGridContainer : commitInfoRightHost;
        Control panel = panel1 ? first : second;
        if (panel.IsVisible == !collapsed)
        {
            return;
        }

        if (collapsed)
        {
            (panel1 ? second : first).IsVisible = true;
        }

        panel.IsVisible = !collapsed;
        ApplyRevisionsSplitLayout();
    }

    private void ApplyRevisionsSplitLayout()
    {
        ColumnDefinitions columns = RevisionsSplitContainer.ColumnDefinitions;
        bool history = RevisionGridContainer.IsVisible;
        bool left = commitInfoLeftHost.IsVisible;
        bool right = commitInfoRightHost.IsVisible;
        columns[0].MinWidth = left ? 25 : 0;
        columns[2].MinWidth = history ? 25 : 0;
        columns[4].MinWidth = right ? 25 : 0;
        columns[0].Width = left ? history ? _commitInfoWidth : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        columns[1].Width = new GridLength(0);
        columns[2].Width = history ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        columns[3].Width = new GridLength(0);
        columns[4].Width = right ? history ? _commitInfoWidth : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        commitInfoLeftSplitter.IsVisible = left && history;
        commitInfoRightSplitter.IsVisible = right && history;
    }

    private void ApplyRightSplitLayout()
    {
        bool first = RevisionsSplitContainer.IsVisible;
        bool second = CommitInfoTabControl.IsVisible;
        RowDefinitions rows = RightSplitContainer.RowDefinitions;
        rows[0].MinHeight = first ? 25 : 0;
        rows[0].Height = first ? second ? _splitViewTopHeight : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        rows[1].Height = new GridLength(first && second ? 6 : 0);
        rows[2].Height = second ? first ? _splitViewBottomHeight : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        splitViewSplitter.IsVisible = first && second;
        if (first && second)
        {
            _refreshRightSplitSize?.Invoke();
        }
    }

    private void RefreshLayoutToggleButtonStates()
    {
        toggleLeftPanel.Classes.Set("checked", leftPanel.IsVisible);
        toggleSplitViewLayout.Classes.Set("checked", AppSettings.ShowSplitViewLayout);
        CommitInfoPosition position = AppSettings.CommitInfoPosition;
        menuCommitInfoPositionImage.Source = position switch
        {
            CommitInfoPosition.BelowList => Properties.Images.LayoutFooterTab,
            CommitInfoPosition.LeftwardFromList => Properties.Images.LayoutSidebarTopLeft,
            CommitInfoPosition.RightwardFromList => Properties.Images.LayoutSidebarTopRight,
            _ => throw new NotSupportedException(),
        };
    }

    private void LayoutRevisionInfo()
        => ApplyRevisionInfoLayout();

    private void RefreshCommitInfoPositionToolTip()
    {
        MenuItem selectedItem = AppSettings.CommitInfoPosition.Value switch
        {
            CommitInfoPosition.BelowList => commitInfoBelowMenuItem,
            CommitInfoPosition.LeftwardFromList => commitInfoLeftwardMenuItem,
            CommitInfoPosition.RightwardFromList => commitInfoRightwardMenuItem,
            _ => throw new NotSupportedException(),
        };
        if (selectedItem.Header is string header)
        {
            ToolTip.SetTip(menuCommitInfoPosition, header.Replace("_", string.Empty));
        }
    }

    private void FocusNextWorkspaceTab(bool forward)
        => CommitInfoTabControl.SelectAdjacentTab(forward);

    private void manageWorktreeToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        using FormManageWorktree form = new(UICommands);
        form.ShowDialog(this);
        if (form.ShouldRefreshRevisionGrid)
        {
            RefreshToolStripMenuItemClick(this, EventArgs.Empty);
        }
    }

    protected override bool CloseOnEscape => false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Avalonia does not execute a closed submenu item's InputGesture, so route the
        // original static F12 accelerator through the owning form.
        MenuItem gitCommandLog = toolsToolStripMenuItem.GitCommandLogMenuItem;
        if (gitCommandLog.InputGesture?.Matches(e) == true)
        {
            gitCommandLog.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, gitCommandLog));
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);

        // WinForms executes the original F5 ShortcutKeys; Avalonia's InputGesture only displays them.
        if (!e.Handled && (RefreshIfMatched(refreshToolStripMenuItem) || RefreshIfMatched(refreshDashboardToolStripMenuItem)))
        {
            e.Handled = true;
        }

        bool RefreshIfMatched(MenuItem item)
        {
            if (!item.IsEffectivelyEnabled || item.InputGesture?.Matches(e) != true)
            {
                return false;
            }

            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            return true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ((IDisposable)fileToolStripMenuItem).Dispose();
        ToolStripMain.Dispose();
        ((IDisposable)ToolStripFilters).Dispose();
        ToolStripScripts.Dispose();
        base.OnClosed(e);
    }

    private void toolStripWorktrees_ButtonClick(object? sender, EventArgs e)
    {
        manageWorktreeToolStripMenuItem_Click(sender, e);
    }

    private void toolStripWorktrees_DropDownOpening(object? sender, EventArgs e)
    {
        // Show the last completed worktree fetch right away instead of running
        // `git worktree list` (and its existence probes) on the UI thread, then update the open
        // menu from a background refresh. External worktree changes (e.g. `git worktree add` in
        // a terminal) do not trigger a revision refresh, so the cached list alone can be stale.
        // The refresh joins a fetch already in flight, so repeated openings never start
        // concurrent probes behind a slow (e.g. disconnected UNC) path.
        WorktreeListProvider provider = _workTreeListProvider.Value;
        IReadOnlyList<GitWorktree> shownWorktrees = provider.Worktrees;
        PopulateWorktreesDropDown(shownWorktrees);

        IGitModule module = Module;
        CancellationToken cancellationToken = _worktreesDropDownSequence.Next();
        Task<IReadOnlyList<GitWorktree>> refresh = provider.RefreshWorktreesAsync();
        this.InvokeAndForget(
            async () =>
            {
                // Also waits for a fetch queued by a refresh meanwhile, so the open menu does not
                // stay on the older list; the wait is abandoned when the dropdown is reopened.
                // The fetch runs on the thread pool and does not need the UI thread to complete.
#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
                await provider.WaitForNewestFetchAsync(refresh, cancellationToken);
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks

                await this.SwitchToMainThreadAsync(cancellationToken);

                // Read the published list: it is never a previous repository's list.
                IReadOnlyList<GitWorktree> worktrees = provider.Worktrees;
                if (WorktreeFlyout.IsOpen
                    && ReferenceEquals(Module, module)
                    && !worktrees.SequenceEqual(shownWorktrees))
                {
                    PopulateWorktreesDropDown(worktrees);
                }
            },
            cancellationToken: cancellationToken);
    }

    private void PopulateWorktreesDropDown(IReadOnlyList<GitWorktree> worktrees)
    {
        WorktreeFlyout.Items.Clear();
        string currentWorkingDirectory = Module.WorkingDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (GitWorktree worktree in worktrees)
        {
            bool isCurrent = string.Equals(
                worktree.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                currentWorkingDirectory,
                FileSystemPath.Comparison);
            string displayName = worktree.GetDisplayName(
                Path.GetFileName(worktree.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            MenuItem item = new()
            {
                Header = displayName,
                Tag = worktree.Path,
                Icon = new Image { Width = 16, Height = 16, Source = Properties.Images.WorkTree },
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = isCurrent,
                IsEnabled = !isCurrent && !worktree.IsDeleted,
            };
            if (worktree.IsDeleted)
            {
                item.Classes.Add("worktree-deleted");
            }

            item.Click += WorktreeToolStripMenuItem_Click;
            WorktreeFlyout.Items.Add(item);
        }

        WorktreeFlyout.Items.Add(new Separator());
        MenuItem createItem = CreateWorktreeFlyoutItem(TranslatedStrings.CreateWorktree, Properties.Images.WorkTree);
        createItem.Click += (_, _) =>
        {
            string mainPath = worktrees.Count > 0 ? worktrees[0].Path : Module.WorkingDir;
            if (UICommands.WorktreeCreate(this, mainPath))
            {
                RefreshRevisions();
            }
        };
        WorktreeFlyout.Items.Add(createItem);

        MenuItem pruneItem = CreateWorktreeFlyoutItem(TranslatedStrings.PruneWorktrees);
        pruneItem.Click += (_, _) =>
        {
            if (UICommands.StartCommandLineProcessDialog(this, command: null, "worktree prune"))
            {
                UICommands.RepoChangedNotifier.Notify();
            }
        };
        WorktreeFlyout.Items.Add(pruneItem);

        MenuItem manageItem = CreateWorktreeFlyoutItem(TranslatedStrings.ManageWorktrees, Properties.Images.WorkTree);
        manageItem.Click += manageWorktreeToolStripMenuItem_Click;
        WorktreeFlyout.Items.Add(manageItem);
    }

    private void WorktreeToolStripMenuItem_Click(object? sender, EventArgs e)
    {
        if (sender is not MenuItem { Tag: string path })
        {
            return;
        }

        if (!Directory.Exists(path))
        {
            MessageBoxes.ShowError(this, string.Format(TranslatedStrings.WorktreeDirectoryNotFound, path), TranslatedStrings.Error);
            return;
        }

        SetWorkingDir(Path.GetFullPath(path));
    }

    private void undoLastCommitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        bool confirmed = MessageBoxes.ConfirmSuppressible(this, _undoLastCommitText.Text, _undoLastCommitCaption.Text, AppSettings.DontConfirmUndoLastCommit, icon: TaskDialogIcon.Warning);

        if (!confirmed)
        {
            return;
        }

        ArgumentString arguments = Commands.Reset(ResetMode.Soft, "HEAD~1");
        Module.GitExecutable.RunCommand(arguments);
        RefreshToolStripMenuItemClick(refreshToolStripMenuItem, EventArgs.Empty);
        RefreshGitStatusMonitor();
    }

    internal TestAccessor GetTestAccessor()
        => new(this);

    internal readonly struct TestAccessor
    {
        private readonly FormBrowse _form;

        public TestAccessor(FormBrowse form)
        {
            _form = form;
        }

        public FullBleedTabControl CommitInfoTabControl => _form.CommitInfoTabControl;
        public SourceControls.TabPage DiffTabPage => _form.DiffTabPage;
        public RepoObjectsTree RepoObjectsTree => _form.repoObjectsTree;
        public RevisionDiffControl RevisionDiffControl => _form.revisionDiff;
        public RevisionDiffControl RevisionFileTreeControl => _form.fileTree;
        public RevisionGridControl RevisionGrid => _form.RevisionGridControl;
        public SourceControls.SplitContainer RevisionsSplitContainer => _form.RevisionsSplitContainer;
        public SourceControls.SplitContainer RightSplitContainer => _form.RightSplitContainer;
        public SplitterManager SplitterManager => _form._splitterManager
            ?? throw new InvalidOperationException("The splitter manager is not initialized.");
        public SourceControls.TabPage TreeTabPage => _form.TreeTabPage;
        public FilterToolBar ToolStripFilters => _form.ToolStripFilters;
        public CommitInfo.CommitInfo RevisionInfo => _form.RevisionInfo;
        public SourceControls.TabPage CommitInfoTabPage => _form.CommitInfoTabPage;
        public IconSplitButton ToolStripWorktrees => _form.toolStripWorktrees;

        public void RefreshRevisions() => _form.RefreshRevisions();
        public void SetWorkingDir(string? path) => _form.SetWorkingDir(path);
    }

    private void FormBrowse_DragDrop(object? sender, DragEventArgs e)
    {
        if (IsRevisionGridPatchDrop(e))
        {
            return;
        }

        HandleDrop(e.DataTransfer);
    }

    private void HandleDrop(IDataTransfer dataTransfer)
    {
        if (TreeTabPage.Parent is null)
        {
            return;
        }

        if (GetRelativePathExistingInRepo(dataTransfer.TryGetText(), Module.WorkingDir) is RelativePath textPath)
        {
            fileTree.SelectFileOrFolder(FocusView, textPath);
            return;
        }

        foreach (string path in (dataTransfer.TryGetFiles() ?? [])
                     .Select(file => file.TryGetLocalPath()).OfType<string>())
        {
            if (GetRelativePathExistingInRepo(path, Module.WorkingDir) is not RelativePath relativePath)
            {
                continue;
            }

            fileTree.SelectFileOrFolder(FocusView, relativePath);
            return;
        }

        void FocusView() => CommitInfoTabControl.SelectedItem = TreeTabPage;
    }

    private void FormBrowse_DragEnter(object? sender, DragEventArgs e)
    {
        if (IsRevisionGridPatchDrop(e))
        {
            return;
        }

        e.DragEffects = e.DataTransfer.Formats.Contains(DataFormat.File)
            || e.DataTransfer.Formats.Contains(DataFormat.Text)
                ? DragDropEffects.Move
                : DragDropEffects.None;
    }

    private bool IsRevisionGridPatchDrop(DragEventArgs e)
        => e.Source is Visual source
            && (ReferenceEquals(source, RevisionGrid) || source.GetVisualAncestors().Contains(RevisionGrid))
            && RevisionGridControl.CanDropPatchFiles([.. (e.DataTransfer.TryGetFiles() ?? [])
                .Select(file => file.TryGetLocalPath()).OfType<string>()]);

    // The original compares a path prefix without a directory boundary. Use the same
    // repository-relative selection contract without accepting a sibling path on any OS.
    internal static RelativePath? GetRelativePathExistingInRepo(string? path, string workingDir)
    {
        if (string.IsNullOrWhiteSpace(path) || !(File.Exists(path) || Directory.Exists(path)))
        {
            return null;
        }

        string relativePath;
        try
        {
            relativePath = Path.GetRelativePath(Path.GetFullPath(workingDir), Path.GetFullPath(path));
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (relativePath == "."
            || relativePath == ".."
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        return RelativePath.From(relativePath.ToPosixPath());
    }

    internal void UpdateRepositoryHostsMenuForTest() => UpdateRepositoryHostsMenu();
    internal Task JoinLoadOperationsForTestAsync(CancellationToken cancellationToken = default)
        => _loadOperations.JoinPendingOperationsAsync(cancellationToken);

    internal FileStatusList fileStatusList => revisionDiff.FileStatusList;
    internal Editor.FileViewer fileViewer => revisionDiff.FileViewer;

    private void fileToolStripMenuItem_RecentRepositoriesCleared(object sender, EventArgs e)
    {
        _dashboard?.RefreshContent();
    }
}
