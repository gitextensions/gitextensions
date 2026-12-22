using System.Collections.Concurrent;
using System.ComponentModel.Composition;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Plugins.GitlabIntegration.ApiClient;
using GitExtensions.Plugins.GitlabIntegration.ApiClient.Models;
using GitUIPluginInterfaces.BuildServerIntegration;
using Microsoft;

namespace GitExtensions.Plugins.GitlabIntegration;

[Export(typeof(IBuildServerAdapter))]
[GitlabIntegrationMetadata(PluginName)]
[PartCreationPolicy(CreationPolicy.NonShared)]
public sealed class GitlabAdapter : IBuildServerAdapter
{
    public const string PluginName = "Gitlab";
    private readonly ConcurrentDictionary<string, DateTime> _loadedItems = new();

    private readonly IGitlabApiClientFactory _apiClientFactory;
    private IGitlabApiClient? _apiClient;
    private int? _pagesLimit;

    public GitlabAdapter()
        : this(new GitlabApiClientFactory())
    {
    }

    public GitlabAdapter(IGitlabApiClientFactory apiClientFactory)
    {
        _apiClientFactory = apiClientFactory;
    }

    public void Initialize(IBuildServerWatcher buildServerWatcher, SettingsSource config, Action openSettings, Func<ObjectId, bool>? isCommitInRevisionGrid = null)
    {
        _loadedItems.Clear();

        string instanceUrl = config.GetString("InstanceUrl", string.Empty);

        // The API client requires an absolute base URI; incomplete or malformed settings
        // must not break the revision grid.
        if (!Uri.IsWellFormedUriString(instanceUrl, UriKind.Absolute))
        {
            return;
        }

        _apiClient = _apiClientFactory.CreateGitlabApiClient(
            instanceUrl,
            config.GetString("ApiToken", string.Empty),
            config.GetInt("ProjectId", 0));

        _pagesLimit = config.GetInt("PagesLimit");
        if (_pagesLimit is 0)
        {
            _pagesLimit = null;
        }
    }

    public string UniqueKey
    {
        get
        {
            Validates.NotNull(_apiClient);
            return _apiClient.InstanceUrl;
        }
    }

    public IObservable<BuildInfo> GetFinishedBuildsSince(IScheduler scheduler, DateTime? sinceDate = null)
    {
        return GetBuilds(sinceDate, false);
    }

    public IObservable<BuildInfo> GetRunningBuilds(IScheduler scheduler)
    {
        return GetBuilds(null, true);
    }

    private IObservable<BuildInfo> GetBuilds(DateTime? sinceDate = null, bool running = false)
    {
        return Observable.Create<BuildInfo>((observer, cancellationToken) => ObserveBuildsAsync(sinceDate, running, observer, cancellationToken));
    }

    private async Task ObserveBuildsAsync(DateTime? sinceDate, bool running, IObserver<BuildInfo> observer, CancellationToken cancellationToken)
    {
        if (_apiClient is null)
        {
            observer.OnCompleted();
            return;
        }

        try
        {
            PagedResponse<GitlabPipeline> firstPage = await _apiClient.GetPipelinesAsync(sinceDate, running, 1, cancellationToken);
            ProcessLoadedBuilds(firstPage.Items, observer);

            if (firstPage.TotalPages is > 1)
            {
                int totalPages = firstPage.TotalPages.Value;
                if (_pagesLimit < totalPages)
                {
                    totalPages = _pagesLimit.Value;
                }

                Task<PagedResponse<GitlabPipeline>>[] pagesTasks = new Task<PagedResponse<GitlabPipeline>>[totalPages - 1];
                for (int i = 2; i <= totalPages; i++)
                {
                    pagesTasks[i - 2] = _apiClient.GetPipelinesAsync(sinceDate, running, i, cancellationToken);
                }

                PagedResponse<GitlabPipeline>[] pages = await Task.WhenAll(pagesTasks);
                foreach (PagedResponse<GitlabPipeline> page in pages)
                {
                    ProcessLoadedBuilds(page.Items, observer);
                }
            }
            else
            {
                PagedResponse<GitlabPipeline> currentPage = firstPage;

                while (currentPage.NextPage.HasValue
                       && (_pagesLimit.HasValue == false || currentPage.NextPage.Value <= _pagesLimit.Value)
                       && cancellationToken.IsCancellationRequested == false)
                {
                    currentPage = await _apiClient.GetPipelinesAsync(sinceDate, running, currentPage.NextPage.Value, cancellationToken);
                    ProcessLoadedBuilds(currentPage.Items, observer);
                }
            }

            observer.OnCompleted();
        }
        catch (OperationCanceledException)
        {
            observer.OnCompleted();
        }
    }

    private void ProcessLoadedBuilds(IEnumerable<GitlabPipeline> items, IObserver<BuildInfo> observer)
    {
        foreach (GitlabPipeline item in items)
        {
            if (!_loadedItems.TryGetValue(item.Sha, out DateTime dateTime) || dateTime < item.UpdatedAt)
            {
                _loadedItems[item.Sha] = item.UpdatedAt;
                observer.OnNext(item.ToBuildInfo());
            }
        }
    }

    public void Dispose()
    {
        _apiClient?.Dispose();
    }
}
