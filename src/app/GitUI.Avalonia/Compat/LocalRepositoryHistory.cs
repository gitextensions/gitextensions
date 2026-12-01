using GitCommands;
using GitCommands.UserRepositoryHistory;

namespace GitUI.Compat;

internal static class LocalRepositoryHistory
{
    internal static ILocalRepositoryManager Manager { get; } = OperatingSystem.IsWindows()
        ? RepositoryHistoryManager.Locals
        : new UnixLocalRepositoryManager(RepositoryHistoryManager.Locals);

    // The shared manager compares paths case-insensitively for WinForms. Keep its storage and
    // history limits while letting separate Unix repository names keep their own entries.
    private sealed class UnixLocalRepositoryManager(ILocalRepositoryManager manager) : ILocalRepositoryManager
    {
        private static readonly SemaphoreSlim _mutation = new(initialCount: 1, maxCount: 1);

        public Task<IList<Repository>> AddAsMostRecentAsync(string repositoryPath)
        {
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
            ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
            return UpdateHistoryAsync(manager.LoadFavouriteHistoryAsync, manager.SaveFavouriteHistoryAsync,
                history => Find(history, repositoryPath) is { } selected && history.Remove(selected));
        }

        public Task<IList<Repository>> RemoveRecentAsync(string repositoryPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
            return UpdateHistoryAsync(manager.LoadRecentHistoryAsync, manager.SaveRecentHistoryAsync,
                history => Find(history, repositoryPath) is { } selected && history.Remove(selected));
        }

        public Task SaveFavouriteHistoryAsync(IEnumerable<Repository> history)
            => WriteAsync(() => manager.SaveFavouriteHistoryAsync(history));

        public Task SaveRecentHistoryAsync(IEnumerable<Repository> history)
            => WriteAsync(() => manager.SaveRecentHistoryAsync(history));

        public Task RemoveInvalidRepositoriesAsync(Func<string, bool> predicate)
            => WriteAsync(() => manager.RemoveInvalidRepositoriesAsync(predicate));

        private static Repository? Find(IEnumerable<Repository> history, string path)
            => history.FirstOrDefault(repository => string.Equals(repository.Path, path, StringComparison.Ordinal));

        private async Task<IList<Repository>> UpdateHistoryAsync(
            Func<Task<IList<Repository>>> load,
            Func<IEnumerable<Repository>, Task> save,
            Func<IList<Repository>, bool> update)
        {
            await _mutation.WaitAsync();
            try
            {
                IList<Repository> history = await load();
                if (update(history))
                {
                    await save(history);
                }

                return history;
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
