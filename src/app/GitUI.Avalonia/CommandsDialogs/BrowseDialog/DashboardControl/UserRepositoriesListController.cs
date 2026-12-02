using GitCommands;
using GitCommands.UserRepositoryHistory;

namespace GitUI.CommandsDialogs.BrowseDialog.DashboardControl;

public interface IUserRepositoriesListController
{
    Task AssignCategoryAsync(Repository repository, string? category);
    string GetCurrentBranchName(string path);
    bool IsValidGitWorkingDir(string path);
    (IReadOnlyList<RecentRepoInfo> recentRepositories, IReadOnlyList<RecentRepoInfo> favouriteRepositories) PreRenderRepositories(string filter);
    bool RemoveInvalidRepository(string path);
    void ClearCache();
}

public sealed class UserRepositoriesListController : IUserRepositoriesListController
{
    private readonly ILocalRepositoryManager _localRepositoryManager;
    private readonly IInvalidRepositoryRemover _invalidRepositoryRemover;
    private readonly IRepositoryCurrentBranchNameCache _branchNameCache;

    // Holds the raw, unfiltered list of repositories.
    // This is done to allow fast filtering of all known repos.
    private IList<Repository>? _allRecentRepositories;
    private IList<Repository>? _allFavoriteRepositories;

    public UserRepositoriesListController(ILocalRepositoryManager localRepositoryManager, IInvalidRepositoryRemover invalidRepositoryRemover, IRepositoryCurrentBranchNameCache branchNameCache)
    {
        _localRepositoryManager = localRepositoryManager;
        _invalidRepositoryRemover = invalidRepositoryRemover;
        _branchNameCache = branchNameCache;
    }

    public async Task AssignCategoryAsync(Repository repository, string? category)
    {
        ArgumentNullException.ThrowIfNull(repository);

        await _localRepositoryManager.AssignCategoryAsync(repository, category);
    }

    /// <summary>
    /// Clears the repository cache. After this call the repository list will be loaded from disk.
    /// Note: The info in _branchNameCache is updated by Dashboard (but not read), the data is shared
    /// with the repo menus in both Dashboard and Browse.
    /// </summary>
    public void ClearCache()
    {
        _allRecentRepositories = null;
        _allFavoriteRepositories = null;
        _branchNameCache.InvalidateAll();
    }

    public string GetCurrentBranchName(string path)
    {
        if (!AppSettings.ShowRepoCurrentBranch || GitModule.IsBareRepository(path))
        {
            return string.Empty;
        }

        return _branchNameCache.GetCurrentBranchName(path);
    }

    public bool IsValidGitWorkingDir(string path)
    {
        return GitModule.IsValidGitWorkingDir(path);
    }

    public (IReadOnlyList<RecentRepoInfo> recentRepositories, IReadOnlyList<RecentRepoInfo> favouriteRepositories) PreRenderRepositories(string pattern)
    {
        List<RecentRepoInfo> topRepos = [];
        List<RecentRepoInfo> recentRepos = [];

        RecentRepoSplitter splitter = new()
        {
            MeasureFont = AppSettings.Font,

            MaxTopRepositories = AppSettings.MaxTopRepositories,
            RecentReposComboMinWidth = AppSettings.RecentReposComboMinWidth,
            ShorteningStrategy = AppSettings.ShorteningRecentRepoPathStrategy,
            SortRecentRepos = AppSettings.SortRecentRepos,
            SortTopRepos = AppSettings.SortTopRepos
        };

        // Read from the same history manager that handles the portable category writes.
        _allRecentRepositories ??= ThreadHelper.JoinableTaskFactory.Run(_localRepositoryManager.LoadRecentHistoryAsync);
        IList<Repository> repositories = Filter(_allRecentRepositories, pattern);
        splitter.SplitRecentRepos(repositories, topRepos, recentRepos);
        List<RecentRepoInfo> recentRepositories = [.. topRepos.Union(recentRepos)];

        _allFavoriteRepositories ??= ThreadHelper.JoinableTaskFactory.Run(_localRepositoryManager.LoadFavouriteHistoryAsync);
        repositories = Filter(_allFavoriteRepositories, pattern);
        topRepos.Clear();
        recentRepos.Clear();
        splitter.SplitRecentRepos(repositories, topRepos, recentRepos);
        List<RecentRepoInfo> favouriteRepositories = [.. topRepos.Union(recentRepos)];

        return (recentRepositories, favouriteRepositories);
    }

    public bool RemoveInvalidRepository(string path)
       => _invalidRepositoryRemover.ShowDeleteInvalidRepositoryDialog(path);

    private static IList<Repository> Filter(IList<Repository> repositories, string pattern)
    {
        if (pattern.Length == 0)
        {
            return repositories;
        }

        return [.. repositories.Where(r => r.Path.Contains(pattern, StringComparison.CurrentCultureIgnoreCase))];
    }
}
