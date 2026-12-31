using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform.Host;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public sealed partial class GeneralSettingsPage : SettingsPageWithHeader
{
    private readonly TranslationString _openPullDialog = new("Open pull dialog");
    private readonly TranslationString _pullMerge = new("Pull - merge");
    private readonly TranslationString _pullRebase = new("Pull - rebase");
    private readonly TranslationString _fetch = new("Fetch");
    private readonly TranslationString _fetchAll = new("Fetch all");
    private readonly TranslationString _fetchAndPruneAll = new("Fetch and prune all");
    public GeneralSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public GeneralSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        WireEvents();
        Loaded += (_, _) => OnRuntimeLoad();
        InitializeComplete();

        // The native selector stores each action alongside its source caption.
        AddPullAction(_openPullDialog, GitPullAction.None);
        AddPullAction(_pullMerge, GitPullAction.Merge);
        AddPullAction(_pullRebase, GitPullAction.Rebase);
        AddPullAction(_fetch, GitPullAction.Fetch);
        AddPullAction(_fetchAll, GitPullAction.FetchAll);
        AddPullAction(_fetchAndPruneAll, GitPullAction.FetchPruneAll);
        cboDefaultPullAction.SelectedIndex = 0;

        if (serviceProvider is IGitUICommands)
        {
            IList<Repository> repositoryHistory = ThreadHelper.JoinableTaskFactory.Run(
                RepositoryHistoryManager.Locals.LoadRecentHistoryAsync);

            // Parent directories that differ only by case are distinct on Unix.
            cbDefaultCloneDestination.ItemsSource = repositoryHistory
                .Select(repository => repository.GetParentPath())
                .Where(path => !string.IsNullOrEmpty(path))
                .Distinct(LocalRepositoryHistory.PathComparer)
                .ToArray();
        }

        void AddPullAction(TranslationString caption, GitPullAction action)
        {
            ComboBoxItem item = new() { Content = caption, Tag = action };
            AutomationProperties.SetName(item, caption.Text);
            cboDefaultPullAction.Items.Add(item);
        }
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(GeneralSettingsPage));

    protected override void OnRuntimeLoad()
    {
        base.OnRuntimeLoad();

        // align 1st columns across all tables
        tlpnlBehaviour.AdjustWidthToSize(0, lblDefaultCloneDestination);
        tlpnlTelemetry.AdjustWidthToSize(0, lblDefaultCloneDestination);
    }

    private void SetSubmoduleStatus()
    {
        chkShowSubmoduleStatusInBrowse.IsEnabled =
            chkShowGitStatusInToolbar.IsChecked == true || chkShowGitStatusForArtificialCommits.IsChecked == true;
        if (!chkShowSubmoduleStatusInBrowse.IsEnabled)
        {
            chkShowSubmoduleStatusInBrowse.IsChecked = false;
        }
    }

    protected override void SettingsToPage()
    {
        chkCheckForUncommittedChangesInCheckoutBranch.IsChecked = AppSettings.CheckForUncommittedChangesInCheckoutBranch;
        chkStartWithRecentWorkingDir.IsChecked = AppSettings.StartWithRecentWorkingDir;
        chkUseHistogramDiffAlgorithm.IsChecked = AppSettings.UseHistogramDiffAlgorithm;
        RevisionGridQuickSearchTimeout.Value = AppSettings.RevisionGridQuickSearchTimeout;
        chkFollowRenamesInFileHistory.IsChecked = AppSettings.FollowRenamesInFileHistory;
        chkStashUntrackedFiles.IsChecked = AppSettings.IncludeUntrackedFilesInAutoStash;
        chkUpdateModules.IsChecked = AppSettings.UpdateSubmodulesOnCheckout;
        chkShowStashCountInBrowseWindow.IsChecked = AppSettings.ShowStashCount;
        chkShowAheadBehindDataInBrowseWindow.IsChecked = AppSettings.ShowAheadBehindData;
        chkShowGitStatusInToolbar.IsChecked = AppSettings.ShowGitStatusInBrowseToolbar;
        chkShowGitStatusForArtificialCommits.IsChecked = AppSettings.ShowGitStatusForArtificialCommits;
        chkShowSubmoduleStatusInBrowse.IsChecked = AppSettings.ShowSubmoduleStatus;
        lblCommitsLimit.IsChecked = AppSettings.MaxRevisionGraphCommits != 0;
        _NO_TRANSLATE_MaxCommits.Value = AppSettings.MaxRevisionGraphCommits;
        _NO_TRANSLATE_MaxCommits.IsEnabled = AppSettings.MaxRevisionGraphCommits != 0;
        chkCloseProcessDialog.IsChecked = AppSettings.CloseProcessDialog;
        chkShowGitCommandLine.IsChecked = AppSettings.ShowGitCommandLine;
        cbDefaultCloneDestination.Text = AppSettings.DefaultCloneDestinationPath;
        GitPullAction pullAction = AppSettings.DefaultPullAction == GitPullAction.Default
            ? GitPullAction.None
            : AppSettings.DefaultPullAction;
        cboDefaultPullAction.SelectedItem = cboDefaultPullAction.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is GitPullAction action && action == pullAction)
            ?? cboDefaultPullAction.Items[0];
        chkFollowRenamesInFileHistoryExact.IsChecked = AppSettings.FollowRenamesInFileHistoryExactOnly;
        chkTelemetry.IsChecked = AppSettings.TelemetryEnabled.Value ?? false;
        SetSubmoduleStatus();

        base.SettingsToPage();
    }

    private void WireEvents()
    {
        chkShowGitStatusInToolbar.CheckedChanged += ShowGitStatus_CheckedChanged;
        chkShowGitStatusForArtificialCommits.CheckedChanged += ShowGitStatus_CheckedChanged;
        lblCommitsLimit.CheckedChanged += lblCommitsLimit_CheckedChanged;
        btnDefaultDestinationBrowse.Click += DefaultCloneDestinationBrowseClick;
        llblTelemetryPrivacyLink.Click += LlblTelemetryPrivacyLink_LinkClicked;
    }

    protected override void PageToSettings()
    {
        AppSettings.CheckForUncommittedChangesInCheckoutBranch.Value = chkCheckForUncommittedChangesInCheckoutBranch.IsChecked == true;
        AppSettings.StartWithRecentWorkingDir.Value = chkStartWithRecentWorkingDir.IsChecked == true;
        AppSettings.UseHistogramDiffAlgorithm.Value = chkUseHistogramDiffAlgorithm.IsChecked == true;
        AppSettings.IncludeUntrackedFilesInAutoStash.Value = chkStashUntrackedFiles.IsChecked == true;
        AppSettings.UpdateSubmodulesOnCheckout.Value = chkUpdateModules.IsChecked;
        AppSettings.FollowRenamesInFileHistory.Value = chkFollowRenamesInFileHistory.IsChecked == true;
        AppSettings.ShowGitStatusInBrowseToolbar.Value = chkShowGitStatusInToolbar.IsChecked == true;
        AppSettings.ShowGitStatusForArtificialCommits.Value = chkShowGitStatusForArtificialCommits.IsChecked == true;
        AppSettings.CloseProcessDialog.Value = chkCloseProcessDialog.IsChecked == true;
        AppSettings.ShowGitCommandLine.Value = chkShowGitCommandLine.IsChecked == true;
        AppSettings.MaxRevisionGraphCommits.Value = lblCommitsLimit.IsChecked == true ? (int)(_NO_TRANSLATE_MaxCommits.Value ?? 0) : 0;
        AppSettings.RevisionGridQuickSearchTimeout.Value = (int)(RevisionGridQuickSearchTimeout.Value ?? 100);
        AppSettings.ShowStashCount.Value = chkShowStashCountInBrowseWindow.IsChecked == true;
        AppSettings.ShowAheadBehindData.Value = chkShowAheadBehindDataInBrowseWindow.IsChecked == true;
        AppSettings.ShowSubmoduleStatus.Value = chkShowSubmoduleStatusInBrowse.IsChecked == true;
        AppSettings.DefaultCloneDestinationPath.Value = cbDefaultCloneDestination.Text ?? string.Empty;

        // Avalonia clears the selection on unmatched edits. Only a selected value can replace the saved action.
        if (cboDefaultPullAction.SelectedItem is ComboBoxItem { Tag: GitPullAction action })
        {
            AppSettings.DefaultPullAction.Value = action;
        }

        AppSettings.FollowRenamesInFileHistoryExactOnly.Value = chkFollowRenamesInFileHistoryExact.IsChecked == true;
        AppSettings.TelemetryEnabled.Value = chkTelemetry.IsChecked == true;

        base.PageToSettings();
    }

    private void DefaultCloneDestinationBrowseClick(object? sender, RoutedEventArgs e)
    {
        WinFormsShims.IWin32Window owner = (ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window)!;
        string? userSelectedPath = OsShellUtil.PickFolder(owner, cbDefaultCloneDestination.Text);
        if (userSelectedPath is not null)
        {
            cbDefaultCloneDestination.Text = userSelectedPath;
        }
    }

    private void ShowGitStatus_CheckedChanged(object? sender, EventArgs e)
    {
        SetSubmoduleStatus();
    }

    private void LlblTelemetryPrivacyLink_LinkClicked(object? sender, RoutedEventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(@"https://github.com/gitextensions/gitextensions/blob/master/setup/assets/PrivacyPolicy.md");
    }

    private void lblCommitsLimit_CheckedChanged(object? sender, EventArgs e)
    {
        _NO_TRANSLATE_MaxCommits.IsEnabled = lblCommitsLimit.IsChecked == true;
    }
}
