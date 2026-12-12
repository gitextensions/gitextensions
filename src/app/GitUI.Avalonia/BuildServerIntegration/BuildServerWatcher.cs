using System.Diagnostics;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using GitCommands;
using GitCommands.Config;
using GitCommands.Remotes;
using GitCommands.Settings;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtUtils.GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.BuildServerIntegration;
using Microsoft.VisualStudio.Threading;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.BuildServerIntegration;

public sealed class BuildServerWatcher : IBuildServerWatcher, IDisposable
{
    private static readonly TimeSpan ShortPollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongPollInterval = TimeSpan.FromSeconds(120);

    private readonly CancellationTokenSequence _launchCancellation = new();
    private readonly Lock _buildServerCredentialsLock = new();
    private readonly RevisionGridControl _revisionGrid;
    private readonly RevisionGridControl _revisionGridView;
    private readonly IRevisionGridInfo _revisionGridInfo;
    private readonly Func<IGitModule> _module;
    private readonly IRepoNameExtractor _repoNameExtractor;
    private IDisposable? _buildStatusCancellationToken;
    private IBuildServerAdapter? _buildServerAdapter;
    private readonly Lock _observerLock = new();
    private bool _disposed;

    internal BuildStatusColumnProvider ColumnProvider { get; }

    public BuildServerWatcher(RevisionGridControl revisionGrid, IRevisionGridInfo revisionGridInfo, Func<IGitModule> module)
    {
        _revisionGrid = revisionGrid;

        // The native revision grid owns both the view rows and the surrounding command surface.
        _revisionGridView = revisionGrid;
        _revisionGridInfo = revisionGridInfo;
        _module = module;

        _repoNameExtractor = new RepoNameExtractor(_module);
        ColumnProvider = new BuildStatusColumnProvider(
            revision => OsShellUtil.OpenUrlInDefaultBrowser(revision.BuildStatus?.Url),
            () => revisionGrid.TryGetUICommandsDirect(out IGitUICommands? commands) ? commands.Module : null);
    }

    public Task LaunchBuildServerInfoFetchOperationAsync()
        => LaunchBuildServerInfoFetchOperationAsync(initiatingWatcher: null);

    private async Task LaunchBuildServerInfoFetchOperationAsync(AdapterWatcher? initiatingWatcher)
    {
        IGitModule module;
        CancellationToken launchToken;
        IDisposable? previousSubscription;
        lock (_observerLock)
        {
            if (_disposed || initiatingWatcher is { IsCurrent: false })
            {
                return;
            }

            // Snapshot the owning repository and invalidate its predecessor before yielding to the new scheduler.
            module = _module();
            launchToken = _launchCancellation.Next();
            previousSubscription = _buildStatusCancellationToken;
            _buildStatusCancellationToken = null;
        }

        previousSubscription?.Dispose();
        AdapterWatcher watcher = new(this, module, launchToken);
        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
        IBuildServerAdapter? buildServerAdapter = await GetBuildServerAdapterAsync(watcher).ConfigureAwait(false);
        try
        {
            if (!watcher.IsCurrent)
            {
                return;
            }

            (IObservable<BuildInfo>? finished, IObservable<BuildInfo>? running) =
                buildServerAdapter is null ? (null, null) : CreateBuildStatusObservables(buildServerAdapter);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            CompositeDisposable? subscription;
            IBuildServerAdapter? previousAdapter;
            lock (_observerLock)
            {
                if (!watcher.IsCurrent)
                {
                    return;
                }

                subscription = buildServerAdapter is null ? null : new CompositeDisposable();
                previousAdapter = _buildServerAdapter;
                _buildServerAdapter = buildServerAdapter;
                _buildStatusCancellationToken = subscription;
                buildServerAdapter = null;
            }

            previousAdapter?.Dispose();

            // When a build server adapter is available (including auto-detected),
            // ensure the column visibility and width reflect the user's display preferences
            if (subscription is null || !watcher.IsCurrent)
            {
                return;
            }

            bool showIcon = AppSettings.ShowBuildStatusIconColumn;
            bool showText = AppSettings.ShowBuildStatusTextColumn;
            ColumnProvider.Column.IsVisible = showIcon || showText;

            if (showIcon && !showText)
            {
                ColumnProvider.Column.Width = new Avalonia.Controls.GridLength(16);
            }

            _revisionGrid.UpdateColumnLayouts();

            await TaskScheduler.Default.SwitchTo(alwaysYield: true);
            if (watcher.IsCurrent)
            {
                subscription.Add(finished!.Subscribe(UpdateAndReportExceptions));
            }

            if (watcher.IsCurrent)
            {
                subscription.Add(running!.Subscribe(UpdateAndReportExceptions));
            }
        }
        finally
        {
            // Cancelled discovery and observer setup still own their unpublished adapter.
            buildServerAdapter?.Dispose();
        }

        void UpdateAndReportExceptions(BuildInfo buildInfo)
        {
            if (watcher.IsCurrent)
            {
                TaskManager.HandleExceptions(() => OnBuildInfoUpdate(buildInfo), WinFormsShims.Application.OnThreadException);
            }
        }
    }

    // Retain the original poll order in observables owned by one native launch.
    private static (IObservable<BuildInfo> Finished, IObservable<BuildInfo> Running) CreateBuildStatusObservables(IBuildServerAdapter buildServerAdapter)
    {
        NewThreadScheduler scheduler = NewThreadScheduler.Default;

        // Run this first as it (may) force start queries
        IObservable<BuildInfo> runningBuildsObservable = buildServerAdapter.GetRunningBuilds(scheduler);
        IObservable<BuildInfo> fullDayObservable = buildServerAdapter.GetFinishedBuildsSince(scheduler, DateTime.Today - TimeSpan.FromDays(3));
        IObservable<BuildInfo> fullObservable = buildServerAdapter.GetFinishedBuildsSince(scheduler);

        bool anyRunningBuilds = false;
        IObservable<BuildInfo> delayObservable = Observable.Defer(() => Observable.Empty<BuildInfo>()
            .DelaySubscription(anyRunningBuilds ? ShortPollInterval : LongPollInterval));
        bool shouldLookForNewlyFinishedBuilds = false;
        DateTime nowFrozen = DateTime.Now;

        // All finished builds have already been retrieved,
        // so looking for new finished builds make sense only if running builds have been found previously
        IObservable<BuildInfo> fromNowObservable = Observable.If(
            () => shouldLookForNewlyFinishedBuilds,
            buildServerAdapter.GetFinishedBuildsSince(scheduler, nowFrozen)
                .Finally(() => shouldLookForNewlyFinishedBuilds = false));

        return (
            fullDayObservable.OnErrorResumeNext(fullObservable)
                .OnErrorResumeNext(Observable.Empty<BuildInfo>()
                    .DelaySubscription(LongPollInterval)
                    .OnErrorResumeNext(fromNowObservable)
                    .Retry()
                    .Repeat())
                .ObserveOn(MainThreadScheduler.Instance),
            runningBuildsObservable.Do(_ =>
                {
                    anyRunningBuilds = true;
                    shouldLookForNewlyFinishedBuilds = true;
                })
                .OnErrorResumeNext(delayObservable)
                .Retry()
                .Finally(() => anyRunningBuilds = false)
                .Repeat()
                .ObserveOn(MainThreadScheduler.Instance));
    }

    public void CancelBuildStatusFetchOperation()
        => CancelBuildStatusFetchOperation(initiatingWatcher: null);

    private void CancelBuildStatusFetchOperation(AdapterWatcher? initiatingWatcher)
    {
        IDisposable? subscription;
        lock (_observerLock)
        {
            if (_disposed || initiatingWatcher is { IsCurrent: false })
            {
                return;
            }

            _launchCancellation.CancelCurrent();
            subscription = _buildStatusCancellationToken;
            _buildStatusCancellationToken = null;
        }

        subscription?.Dispose();
    }

    public IBuildServerCredentials? GetBuildServerCredentials(IBuildServerAdapter buildServerAdapter, bool useStoredCredentialsIfExisting)
    {
        IGitModule module = _module();
        return GetBuildServerCredentials(buildServerAdapter, useStoredCredentialsIfExisting, module, () => ReferenceEquals(module, _module()));
    }

    // The native credential modal can return after the adapter's repository was replaced.
    private IBuildServerCredentials? GetBuildServerCredentials(
        IBuildServerAdapter buildServerAdapter, bool useStoredCredentialsIfExisting, IGitModule module, Func<bool> isCurrent)
    {
        lock (_buildServerCredentialsLock)
        {
            if (!isCurrent())
            {
                return null;
            }

            BuildServerCredentialStore credentialStore = new(() => module.WorkingDir);
            BuildServerCredentials? storedCredentials = credentialStore.Get(buildServerAdapter.UniqueKey);
            if (!isCurrent())
            {
                return null;
            }

            BuildServerCredentials credentials;
            if (storedCredentials is not null)
            {
                credentials = Clone(storedCredentials);
                if (useStoredCredentialsIfExisting)
                {
                    return credentials;
                }
            }
            else
            {
                credentials = new BuildServerCredentials { BuildServerCredentialsType = BuildServerCredentialsType.Guest };
            }

            IBuildServerCredentials? enteredCredentials = ThreadHelper.JoinableTaskFactory.Run(
                () => ShowBuildServerCredentialsFormAsync(buildServerAdapter.UniqueKey, credentials, isCurrent));
            if (enteredCredentials is null || !isCurrent())
            {
                return null;
            }

            credentials = Clone(enteredCredentials);
            credentialStore.Save(buildServerAdapter.UniqueKey, credentials);
            return Clone(credentials);
        }

        static BuildServerCredentials Clone(IBuildServerCredentials credentials)
            => new()
            {
                BuildServerCredentialsType = credentials.BuildServerCredentialsType,
                Username = credentials.Username,
                Password = credentials.Password,
                BearerToken = credentials.BearerToken,
            };
    }

    public string ReplaceVariables(string projectNames)
        => ReplaceVariables(projectNames, _repoNameExtractor);

    private static string ReplaceVariables(string projectNames, IRepoNameExtractor repoNameExtractor)
    {
        (string repoProject, string repoName) = repoNameExtractor.Get();

        if (!string.IsNullOrWhiteSpace(repoProject))
        {
            projectNames = projectNames.Replace("{cRepoProject}", repoProject);
        }

        if (!string.IsNullOrWhiteSpace(repoName))
        {
            projectNames = projectNames.Replace("{cRepoShortName}", repoName);
        }

        return projectNames;
    }

    private async Task<IBuildServerCredentials?> ShowBuildServerCredentialsFormAsync(
        string buildServerUniqueKey,
        IBuildServerCredentials buildServerCredentials,
        Func<bool> isCurrent)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (!isCurrent())
        {
            return null;
        }

        using FormBuildServerCredentials form = new(buildServerUniqueKey)
        {
            BuildServerCredentials = buildServerCredentials,
        };
        WinFormsShims.IWin32Window? owner = ApplicationForms.FindTopLevel(_revisionGrid) as WinFormsShims.IWin32Window;
        return form.ShowDialog(owner) == DialogResult.OK ? form.BuildServerCredentials : null;
    }

    private void OnBuildInfoUpdate(BuildInfo buildInfo)
    {
        lock (_observerLock)
        {
            if (_buildStatusCancellationToken is null)
            {
                return;
            }
        }

        bool changed = false;
        foreach (ObjectId commitHash in buildInfo.CommitHashList)
        {
            GitRevision? revision = _revisionGridView.GetRevision(commitHash);
            if (revision is null || (revision.BuildStatus is not null && buildInfo.StartDate < revision.BuildStatus.StartDate))
            {
                continue;
            }

            revision.BuildStatus = buildInfo;
            changed = true;
        }

        if (changed)
        {
            _revisionGridView.RefreshRealizedRows();
        }
    }

    private async Task<IBuildServerAdapter?> GetBuildServerAdapterAsync(AdapterWatcher watcher)
    {
        await TaskScheduler.Default;
        if (!watcher.IsCurrent)
        {
            return null;
        }

        SettingsSource effectiveSettings = watcher.Module.GetEffectiveSettings();
        string? buildServerName = BuildServerSettings.ServerName[effectiveSettings];
        if (!string.IsNullOrEmpty(buildServerName))
        {
            // A build server type is explicitly configured.
            // Only bail out if integration has been explicitly disabled.
            if (BuildServerSettings.IntegrationEnabled[effectiveSettings] is false)
            {
                return null;
            }
        }
        else
        {
            // Nothing configured. Auto-detect only when the user hasn't touched
            // integration settings at all (both ServerName and IntegrationEnabled are unset).
            if (BuildServerSettings.IntegrationEnabled[effectiveSettings] is not null)
            {
                return null;
            }

            buildServerName = TryAutoDetectBuildServerType(watcher.Module, BuildServerSettings.GetSettingsSource(effectiveSettings));
            if (string.IsNullOrEmpty(buildServerName))
            {
                return null;
            }
        }

        if (!watcher.IsCurrent)
        {
            return null;
        }

        // When explicitly configured, let the matching detector populate settings from remotes
        TryPopulateSettingsForBuildServer(buildServerName, watcher.Module, BuildServerSettings.GetSettingsSource(effectiveSettings));
        Lazy<IBuildServerAdapter, IBuildServerTypeMetadata>? export = ManagedExtensibility
            .GetExports<IBuildServerAdapter, IBuildServerTypeMetadata>()
            .SingleOrDefault(item => item.Metadata.BuildServerType == buildServerName);
        if (export is null || !watcher.IsCurrent)
        {
            return null;
        }

        IBuildServerAdapter? failedAdapter = null;
        try
        {
            if (!string.IsNullOrEmpty(export.Metadata.CanBeLoaded))
            {
                Debug.Write($"{export.Metadata.BuildServerType} adapter could not be loaded: {export.Metadata.CanBeLoaded}");
                return null;
            }

            IBuildServerAdapter adapter = failedAdapter = export.Value;

            // To run the `StartSettingsDialog()` in the UI Thread
            adapter.Initialize(
                watcher,
                BuildServerSettings.GetSettingsSource(effectiveSettings),
                () => ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (watcher.IsCurrent)
                    {
                        _revisionGrid.UICommands.StartPluginSettingsDialog(
                            ApplicationForms.FindTopLevel(_revisionGridView) as WinFormsShims.IWin32Window);
                    }
                }),
                objectId => watcher.IsCurrent && _revisionGridInfo.GetRevision(objectId) is not null);
            failedAdapter = null;
            return adapter;
        }
        catch (InvalidOperationException ex)
        {
            // Invalid arguments, do not return a build server adapter
            Debug.Write(ex);
            return null;
        }
        finally
        {
            failedAdapter?.Dispose();
        }
    }

    /// <summary>
    ///  Attempts to detect the build server type from the repository's remote URLs
    ///  by querying registered <see cref="IBuildServerAutoDetector"/> exports.
    ///  When detected, writes adapter-specific settings to <paramref name="settingsSource"/>
    ///  (if not already set) so the adapter can use them without re-parsing.
    ///  Respects <see cref="AppSettings.PrioritizedBuildServerRemoteNames"/> for remote ordering,
    ///  so that forks resolve to the upstream project's CI rather than the fork's.
    /// </summary>
    private string? TryAutoDetectBuildServerType(IGitModule module, GitExtensions.Extensibility.Settings.SettingsSource? settingsSource = null)
    {
        try
        {
            List<string> remoteUrls = GetOrderedRemoteUrls(module);
            foreach (Lazy<IBuildServerAutoDetector> export in ManagedExtensibility.GetExports<IBuildServerAutoDetector>())
            {
                if (export.Value.TryDetect(remoteUrls, settingsSource))
                {
                    return export.Value.BuildServerType;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.Write($"Auto-detect build server failed: {ex}");
        }

        return null;
    }

    /// <summary>
    ///  For an explicitly configured build server, runs the matching auto-detector
    ///  to populate adapter-specific settings from remote URLs.
    /// </summary>
    private void TryPopulateSettingsForBuildServer(string buildServerName, IGitModule module, GitExtensions.Extensibility.Settings.SettingsSource settingsSource)
    {
        try
        {
            List<string> remoteUrls = GetOrderedRemoteUrls(module);
            foreach (Lazy<IBuildServerAutoDetector> export in ManagedExtensibility.GetExports<IBuildServerAutoDetector>())
            {
                if (export.Value.BuildServerType == buildServerName)
                {
                    export.Value.TryDetect(remoteUrls, settingsSource);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.Write($"Populate build server settings failed: {ex}");
        }
    }

    /// <summary>
    ///  Collects remote URLs from the current module, ordered by
    ///  <see cref="AppSettings.PrioritizedBuildServerRemoteNames"/>.
    /// </summary>
    private static List<string> GetOrderedRemoteUrls(IGitModule module)
    {
        string[] prioritizedNames = AppSettings.PrioritizedBuildServerRemoteNames.Value
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<string> orderedRemotes = module.GetRemoteNames().OrderBy(remoteName =>
        {
            int index = Array.FindIndex(
                prioritizedNames,
                prioritizedName => string.Equals(prioritizedName, remoteName, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : prioritizedNames.Length;
        });

        List<string> remoteUrls = [];
        foreach (string remoteName in orderedRemotes)
        {
            string remoteUrl = module.GetSetting(string.Format(SettingKeyString.RemoteUrl, remoteName));
            if (!string.IsNullOrWhiteSpace(remoteUrl))
            {
                remoteUrls.Add(remoteUrl);
            }
        }

        return remoteUrls;
    }

    public void Dispose()
    {
        IDisposable? subscription;
        IBuildServerAdapter? adapter;
        lock (_observerLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _launchCancellation.Dispose();
            subscription = _buildStatusCancellationToken;
            _buildStatusCancellationToken = null;
            adapter = _buildServerAdapter;
            _buildServerAdapter = null;
        }

        subscription?.Dispose();
        adapter?.Dispose();
    }

    public void OnRepositoryChanged()
        => _buildServerAdapter?.OnRepositoryChanged();

    // Each portable adapter can address only the repository that supplied its settings.
    private sealed class AdapterWatcher(BuildServerWatcher owner, IGitModule module, CancellationToken cancellationToken) : IBuildServerWatcher
    {
        private readonly IRepoNameExtractor _repoNameExtractor = new RepoNameExtractor(() => module);

        public IGitModule Module => module;

        public bool IsCurrent => !cancellationToken.IsCancellationRequested && ReferenceEquals(module, owner._module());

        public IBuildServerCredentials? GetBuildServerCredentials(IBuildServerAdapter buildServerAdapter, bool useStoredCredentialsIfExisting)
            => owner.GetBuildServerCredentials(buildServerAdapter, useStoredCredentialsIfExisting, module, () => IsCurrent);

        public Task LaunchBuildServerInfoFetchOperationAsync()
            => owner.LaunchBuildServerInfoFetchOperationAsync(this);

        public void CancelBuildStatusFetchOperation()
            => owner.CancelBuildStatusFetchOperation(this);

        public string ReplaceVariables(string projectNames)
            => BuildServerWatcher.ReplaceVariables(projectNames, _repoNameExtractor);
    }
}
