using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Platform;

namespace GitUI.Compat;

internal static class LocalRepositoryHistory
{
    private static readonly PortableLocalRepositoryManager _manager = new(RepositoryHistoryManager.Locals);

    internal static ILocalRepositoryManager Manager => _manager;

    internal static StringComparer PathComparer => AppPlatform.IsWindows
        ? StringComparer.CurrentCultureIgnoreCase
        : StringComparer.Ordinal;

    internal static Task SaveRecentAnchorsAsync(IReadOnlyDictionary<string, Repository.RepositoryAnchor> anchors)
        => _manager.SaveRecentAnchorsAsync(anchors);

    // Serialize the portable application's history changes. Keep the shared manager's Windows
    // path rules and the same storage limits while preserving separate Unix paths.
    private sealed class PortableLocalRepositoryManager(ILocalRepositoryManager manager) : ILocalRepositoryManager
    {
        private static readonly SemaphoreSlim _mutation = new(initialCount: 1, maxCount: 1);

        public Task<IList<Repository>> AddAsMostRecentAsync(string repositoryPath)
        {
            if (AppPlatform.IsWindows)
            {
                return WriteAsync(() => manager.AddAsMostRecentAsync(repositoryPath));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
            if (Uri.IsWellFormedUriString(repositoryPath, UriKind.Absolute))
            {
                throw new NotSupportedException();
            }

            string path = repositoryPath.EnsureTrailingPathSeparator();
            return UpdateHistoryAsync(manager.LoadRecentHistoryAsync, manager.SaveRecentHistoryAsync, history =>
            {
                Repository? repository = Find(history, path);
                if (repository is not null)
                {
                    if (ReferenceEquals(history[0], repository))
                    {
                        return false;
                    }

                    history.Remove(repository);
                }

                history.Insert(0, repository ?? new Repository(path));
                return true;
            });
        }

        public Task<IList<Repository>> AssignCategoryAsync(Repository repository, string? category)
        {
            if (AppPlatform.IsWindows)
            {
                return WriteAsync(() => manager.AssignCategoryAsync(repository, category));
            }

            ArgumentNullException.ThrowIfNull(repository);
            return UpdateHistoryAsync(manager.LoadFavouriteHistoryAsync, manager.SaveFavouriteHistoryAsync, history =>
            {
                Repository? favourite = Find(history, repository.Path);
                if (string.IsNullOrWhiteSpace(category))
                {
                    return favourite is not null && history.Remove(favourite);
                }

                if (favourite is null)
                {
                    favourite = repository;
                    history.Add(favourite);
                }

                favourite.Category = category;
                return true;
            });
        }

        public Task<IList<Repository>> LoadFavouriteHistoryAsync() => manager.LoadFavouriteHistoryAsync();

        public Task<IList<Repository>> LoadRecentHistoryAsync() => manager.LoadRecentHistoryAsync();

        public Task<IList<Repository>> RemoveFavouriteAsync(string repositoryPath)
        {
            if (AppPlatform.IsWindows)
            {
                return WriteAsync(() => manager.RemoveFavouriteAsync(repositoryPath));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
            return UpdateHistoryAsync(manager.LoadFavouriteHistoryAsync, manager.SaveFavouriteHistoryAsync,
                history => Find(history, repositoryPath) is { } selected && history.Remove(selected));
        }

        public Task<IList<Repository>> RemoveRecentAsync(string repositoryPath)
        {
            if (AppPlatform.IsWindows)
            {
                return WriteAsync(() => manager.RemoveRecentAsync(repositoryPath));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
            return UpdateHistoryAsync(manager.LoadRecentHistoryAsync, manager.SaveRecentHistoryAsync,
                history => Find(history, repositoryPath) is { } selected && history.Remove(selected));
        }

        public Task SaveFavouriteHistoryAsync(IEnumerable<Repository> history)
            => WriteAsync(() => manager.SaveFavouriteHistoryAsync(history));

        public Task SaveRecentHistoryAsync(IEnumerable<Repository> history)
            => WriteAsync(() => manager.SaveRecentHistoryAsync(history));

        public Task SaveRecentAnchorsAsync(IReadOnlyDictionary<string, Repository.RepositoryAnchor> anchors)
            => WriteAsync(async () =>
            {
                IList<Repository> history = await manager.LoadRecentHistoryAsync();
                foreach (Repository repository in history)
                {
                    if (anchors.TryGetValue(repository.Path, out Repository.RepositoryAnchor anchor))
                    {
                        repository.Anchor = anchor;
                    }
                }

                await manager.SaveRecentHistoryAsync(history);
            });

        public Task RemoveInvalidRepositoriesAsync(Func<string, bool> predicate)
            => WriteAsync(() => manager.RemoveInvalidRepositoriesAsync(predicate));

        private static Repository? Find(IEnumerable<Repository> history, string path)
            => history.FirstOrDefault(repository => string.Equals(repository.Path, path, StringComparison.Ordinal));

        private Task<IList<Repository>> UpdateHistoryAsync(
            Func<Task<IList<Repository>>> load,
            Func<IEnumerable<Repository>, Task> save,
            Func<IList<Repository>, bool> update)
            => WriteAsync(async () =>
            {
                IList<Repository> history = await load();
                if (update(history))
                {
                    await save(history);
                }

                return history;
            });

        private async Task<T> WriteAsync<T>(Func<Task<T>> write)
        {
            await _mutation.WaitAsync();
            try
            {
                return await write();
            }
            finally
            {
                _mutation.Release();
            }
        }

        private async Task WriteAsync(Func<Task> write)
        {
            await _mutation.WaitAsync();
            try
            {
                await write();
            }
            finally
            {
                _mutation.Release();
            }
        }
    }
}
