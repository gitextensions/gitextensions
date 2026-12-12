using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitCommands.UserRepositoryHistory.Legacy;
using NSubstitute;
using IRepositoryStorage = GitCommands.UserRepositoryHistory.IRepositoryStorage;
using Repository = GitCommands.UserRepositoryHistory.Repository;

namespace GitCommandsTests.UserRepositoryHistory;
public class LocalRepositoryManagerTests
{
    private const string KeyRecentHistory = "history";
    private const string KeyFavouriteHistory = "history-favourite";
    private IRepositoryStorage _repositoryStorage = null!;
    private IRepositoryHistoryMigrator _repositoryHistoryMigrator = null!;
    private LocalRepositoryManager _manager = null!;
    private int _userSetting;

    [SetUp]
    public void Setup()
    {
        // backup the user setting, will restore it at the end of the test run
        _userSetting = AppSettings.RecentRepositoriesHistorySize;
        AppSettings.RecentRepositoriesHistorySize.Value = 30;

        _repositoryStorage = Substitute.For<IRepositoryStorage>();
        _repositoryHistoryMigrator = Substitute.For<IRepositoryHistoryMigrator>();
        _manager = new LocalRepositoryManager(_repositoryStorage, _repositoryHistoryMigrator);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.RecentRepositoriesHistorySize.Value = _userSetting;
    }

    [Test]
    public async Task AddAsMostRecentAsync_should_add_new_path_as_top_entry()
    {
        string repoToAdd = $"path to add{Path.DirectorySeparatorChar}";
        List<Repository> history =
        [
            new Repository($"path1{Path.DirectorySeparatorChar}"),
            new Repository($"path3{Path.DirectorySeparatorChar}"),
            new Repository($"path4{Path.DirectorySeparatorChar}"),
            new Repository($"path5{Path.DirectorySeparatorChar}"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.AddAsMostRecentAsync(repoToAdd);

        newHistory.Should().HaveCount(5);
        newHistory[0].Path.Should().Be(repoToAdd);
    }

    [Test]
    public async Task AddAsMostRecentAsync_should_move_existing_path_as_top_entry()
    {
        string repoToAdd = $"path to add{Path.DirectorySeparatorChar}";
        List<Repository> history =
        [
            new Repository($"path1{Path.DirectorySeparatorChar}"),
            new Repository($"path3{Path.DirectorySeparatorChar}"),
            new Repository($"path4{Path.DirectorySeparatorChar}"),
            new Repository(repoToAdd),
            new Repository($"path5{Path.DirectorySeparatorChar}"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.AddAsMostRecentAsync(repoToAdd);

        newHistory.Should().HaveCount(5);
        newHistory[0].Path.Should().Be(repoToAdd);
    }

    [Test]
    public async Task AddAsMostRecentAsync_should_move_only_first_existing_path_as_top_entry()
    {
        string repoToAdd = $"path to add{Path.DirectorySeparatorChar}";
        List<Repository> history =
        [
            new Repository($"path1{Path.DirectorySeparatorChar}"),
            new Repository($"path3{Path.DirectorySeparatorChar}"),
            new Repository(repoToAdd),
            new Repository($"path4{Path.DirectorySeparatorChar}"),
            new Repository(repoToAdd),
            new Repository($"path5{Path.DirectorySeparatorChar}"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.AddAsMostRecentAsync(repoToAdd);

        newHistory.Should().HaveCount(6);
        newHistory[0].Path.Should().Be(repoToAdd);
        newHistory[4].Path.Should().Be(repoToAdd);
    }

    [Test]
    public async Task AddAsMostRecentAsync_should_not_move_if_path_already_as_top_entry()
    {
        string repoToAdd = $"path to add{Path.DirectorySeparatorChar}";
        List<Repository> history =
        [
            new Repository(repoToAdd),
            new Repository($"path1{Path.DirectorySeparatorChar}"),
            new Repository($"path3{Path.DirectorySeparatorChar}"),
            new Repository($"path4{Path.DirectorySeparatorChar}"),
            new Repository($"path5{Path.DirectorySeparatorChar}"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.AddAsMostRecentAsync(repoToAdd);

        newHistory.Should().HaveCount(5);
        newHistory[0].Path.Should().Be(repoToAdd);
        _repositoryStorage.DidNotReceive().Save(KeyRecentHistory, Arg.Any<IList<Repository>>());
    }

    [Test]
    public void AssignCategoryAsync_should_throw_if_key_null()
    {
        Func<Task> f = async () => { await _manager.AssignCategoryAsync(null!, null); };
        f.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public async Task LoadFavouriteHistoryAsync_should_return_empty_list_if_nothing_loaded()
    {
        _repositoryStorage.Load(KeyFavouriteHistory).Returns(x => null!);

        IList<Repository> history = await _manager.LoadFavouriteHistoryAsync();

        history.Should().BeEmpty();
    }

    [Test]
    public async Task LoadFavouriteHistoryAsync_should_migrate_old_categorised_repositories()
    {
        _repositoryStorage.Load(KeyFavouriteHistory).Returns(x => new List<Repository>());

        await _manager.LoadFavouriteHistoryAsync();

#pragma warning disable 4014
        _repositoryHistoryMigrator.Received(1).MigrateAsync(Arg.Any<IList<Repository>>());
#pragma warning restore 4014
    }

    [Test]
    public async Task LoadRecentHistoryAsync_should_return_empty_list_if_nothing_loaded()
    {
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => null!);

        IList<Repository> history = await _manager.LoadRecentHistoryAsync();

        history.Should().BeEmpty();
    }

    [Test]
    public async Task LoadRecentHistoryAsync_should_trim_history_per_settings()
    {
        const int size = 3;
        AppSettings.RecentRepositoriesHistorySize.Value = size;
        List<Repository> history =
        [
            new Repository("path1") { Category = "my" },
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4") { Category = "another" },
            new Repository("path5"),
            new Repository("path6"),
            new Repository("path7"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> repositories = await _manager.LoadRecentHistoryAsync();

        repositories.Should().HaveCount(size);
        repositories.Select(r => r.Path).Should().ContainInOrder("path1", "path2", "path3");
    }

    [Test]
    public async Task LoadRecentHistoryAsync_should_keep_anchored_repositories_when_trimming()
    {
        const int size = 3;
        AppSettings.RecentRepositoriesHistorySize.Value = size;
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5") { Anchor = Repository.RepositoryAnchor.AnchoredInTop },
            new Repository("path6") { Anchor = Repository.RepositoryAnchor.AnchoredInRecent },
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> repositories = await _manager.LoadRecentHistoryAsync();

        repositories.Should().HaveCount(size);
        repositories.Select(r => r.Path).Should().ContainInOrder("path1", "path5", "path6");
        repositories.Select(r => r.Path).Should().NotContain(["path2", "path3", "path4"]);
    }

    [Test]
    public async Task LoadRecentHistoryAsync_should_keep_all_anchored_repositories_when_they_exceed_size()
    {
        const int size = 2;
        AppSettings.RecentRepositoriesHistorySize.Value = size;
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2") { Anchor = Repository.RepositoryAnchor.AnchoredInTop },
            new Repository("path3") { Anchor = Repository.RepositoryAnchor.AnchoredInTop },
            new Repository("path4") { Anchor = Repository.RepositoryAnchor.AnchoredInTop },
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> repositories = await _manager.LoadRecentHistoryAsync();

        repositories.Select(r => r.Path).Should().ContainInOrder("path2", "path3", "path4");
        repositories.Select(r => r.Path).Should().NotContain("path1");
    }

    [Test]
    public async Task RemoveRecentAsync_should_remove_if_exists()
    {
        const string repoToDelete = "path to delete";
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository(repoToDelete),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.RemoveRecentAsync(repoToDelete);

        newHistory.Should().HaveCount(4);
        newHistory.Should().NotContain(r => r.Path == repoToDelete);

        _repositoryStorage.Received(1).Load(KeyRecentHistory);
        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.All(r => r.Path != repoToDelete)));
    }

    [Test]
    public async Task RemoveFavouriteAsync_should_not_crash_if_not_exists()
    {
        const string repoToDelete = "path to delete";
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];
        _repositoryStorage.Load(KeyFavouriteHistory).Returns(x => history);
        _repositoryHistoryMigrator.MigrateAsync(Arg.Any<List<Repository>>()).Returns(x => (history, false));

        IList<Repository> newHistory = await _manager.RemoveFavouriteAsync(repoToDelete);

        newHistory.Should().HaveCount(5);
        newHistory.Should().NotContain(r => r.Path == repoToDelete);

        _repositoryStorage.Received(1).Load(KeyFavouriteHistory);
        _repositoryStorage.DidNotReceive().Save(KeyFavouriteHistory, Arg.Any<IEnumerable<Repository>>());
#pragma warning disable 4014
        _repositoryHistoryMigrator.Received(1).MigrateAsync(history);
#pragma warning restore 4014
    }

    [Test]
    public async Task RemoveFavouriteAsync_should_remove_if_exists()
    {
        const string repoToDelete = "path to delete";
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository(repoToDelete),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];
        _repositoryStorage.Load(KeyFavouriteHistory).Returns(x => history);
        _repositoryHistoryMigrator.MigrateAsync(Arg.Any<List<Repository>>()).Returns(x => (history, false));

        IList<Repository> newHistory = await _manager.RemoveFavouriteAsync(repoToDelete);

        newHistory.Should().HaveCount(4);
        newHistory.Should().NotContain(r => r.Path == repoToDelete);

        _repositoryStorage.Received(1).Load(KeyFavouriteHistory);
        _repositoryStorage.Received(1).Save(KeyFavouriteHistory, Arg.Is<IEnumerable<Repository>>(h => h.All(r => r.Path != repoToDelete)));
#pragma warning disable 4014
        _repositoryHistoryMigrator.Received(1).MigrateAsync(history);
#pragma warning restore 4014
    }

    [Test]
    public async Task RemoveRecentAsync_should_not_crash_if_not_exists()
    {
        const string repoToDelete = "path to delete";
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];
        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        IList<Repository> newHistory = await _manager.RemoveRecentAsync(repoToDelete);

        newHistory.Should().HaveCount(5);
        newHistory.Should().NotContain(r => r.Path == repoToDelete);

        _repositoryStorage.Received(1).Load(KeyRecentHistory);
        _repositoryStorage.DidNotReceive().Save(KeyRecentHistory, Arg.Any<IEnumerable<Repository>>());
    }

    [Test]
    public void SaveFavouriteHistoryAsync_should_throw_if_repositories_null()
    {
        Func<Task> action = async () => await _manager.SaveFavouriteHistoryAsync(null!);
        action.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public async Task SaveFavouriteHistoryAsync_should_save()
    {
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];

        await _manager.SaveFavouriteHistoryAsync(history);

        _repositoryStorage.Received(1).Save(KeyFavouriteHistory, history);
    }

    [Test]
    public void SaveRecentHistoryAsync_should_throw_if_repositories_null()
    {
        Func<Task> action = async () => await _manager.SaveRecentHistoryAsync(null!);
        action.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public async Task SaveRecentHistoryAsync_should_trim_history_size()
    {
        const int size = 3;
        AppSettings.RecentRepositoriesHistorySize.Value = size;
        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository("path3"),
            new Repository("path4"),
            new Repository("path5"),
        ];

        await _manager.SaveRecentHistoryAsync(history);

        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.Count() == size));
    }

    [Test]
    public async Task RemoveInvalidRepositoriesAsync_should_apply_predicate()
    {
        List<Repository> history =
        [
            new Repository("Even"),
            new Repository("Odd"),
            new Repository("EvenEven"),
            new Repository("AlsoOdd"),
        ];

        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        await _manager.RemoveInvalidRepositoriesAsync(repoPath => repoPath.Length % 2 == 0);

        _repositoryStorage.Received(1).Load(KeyRecentHistory);
        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.All(r => r.Path.Length % 2 == 0)));
        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.Count() == 2));
    }

    [Test]
    public async Task RemoveInvalidRepositoriesAsync_should_not_apply_predicate()
    {
        List<Repository> history =
        [
            new Repository("Even"),
            new Repository("Odd"),
            new Repository("EvenEven"),
            new Repository("AlsoOdd"),
        ];

        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        await _manager.RemoveInvalidRepositoriesAsync(repoPath => repoPath.Length < 20);

        _repositoryStorage.Received(1).Load(KeyRecentHistory);
        _repositoryStorage.DidNotReceive().Save(KeyRecentHistory, Arg.Any<IEnumerable<Repository>>());
    }

    [Test]
    public async Task RemoveInvalidRepositoriesAsync_should_remove_recent_by_predicate()
    {
        const string repoToDelete = "different path";

        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository(repoToDelete),
        ];

        _repositoryStorage.Load(KeyRecentHistory).Returns(x => history);

        await _manager.RemoveInvalidRepositoriesAsync(repoPath => repoPath.StartsWith('p'));

        _repositoryStorage.Received(1).Load(KeyRecentHistory);
        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.Count() == 2));
        _repositoryStorage.Received(1).Save(KeyRecentHistory, Arg.Is<IEnumerable<Repository>>(h => h.All(r => r.Path != repoToDelete)));
    }

    [Test]
    public async Task RemoveInvalidRepositoriesAsync_should_remove_favourite_by_predicate()
    {
        const string repoToDelete = "different path";

        List<Repository> history =
        [
            new Repository("path1"),
            new Repository("path2"),
            new Repository(repoToDelete),
        ];

        _repositoryStorage.Load(KeyFavouriteHistory).Returns(x => history);
        _repositoryHistoryMigrator.MigrateAsync(Arg.Any<List<Repository>>()).Returns(x => (history, false));

        await _manager.RemoveInvalidRepositoriesAsync(repoPath => repoPath.StartsWith('p'));

        _repositoryStorage.Received(1).Load(KeyFavouriteHistory);
        _repositoryStorage.Received(1).Save(KeyFavouriteHistory, Arg.Is<IEnumerable<Repository>>(h => h.All(r => r.Path != repoToDelete)));
        _repositoryStorage.Received(1).Save(KeyFavouriteHistory, Arg.Is<IEnumerable<Repository>>(h => h.Count() == 2));
    }
}
