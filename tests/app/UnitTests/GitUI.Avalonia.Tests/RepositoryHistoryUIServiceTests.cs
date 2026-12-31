using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Host;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.Menus;
using GitUI.Compat;
using NSubstitute;
using MenuStripEx = GitUI.Compat.WinFormsControls.MenuStripEx;
using ToolStripDropDownItem = GitUI.Compat.WinFormsControls.ToolStripDropDownItem;
using ToolStripMenuItem = GitUI.Compat.WinFormsControls.ToolStripMenuItem;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
[Category("P8.6i")]
[Category("P8.6i.126")]
public sealed class RepositoryHistoryUIServiceTests
{
    private IGitExecutorProvider _executorProvider = null!;
    private IRepositoryCurrentBranchNameCache _branchNameCache = null!;
    private IInvalidRepositoryRemover _invalidRepositoryRemover = null!;
    private RepositoryHistoryUIService _service = null!;

    [Test]
    public void LaunchBrowse_should_preserve_working_directory_and_selection_after_the_entry_prefix()
    {
        ObjectId selected = ObjectId.Parse(new string('a', 40));
        ObjectId first = ObjectId.Parse(new string('b', 40));
        string directory = TestContext.CurrentContext.WorkDirectory;
        Func<string, string, IProcess>? previous = GitExtensionsProcess.StartForTesting;
        List<(string Arguments, string Directory)> starts = [];
        try
        {
            GitExtensionsProcess.StartForTesting = (arguments, workDir) =>
            {
                starts.Add((arguments, workDir));
                return Substitute.For<IProcess>();
            };
            GitUICommands.LaunchBrowse(directory, selected, first);
            string prefix = ApplicationProcess.Current.EntryAssembly is { } entry ? entry.Quote() + " " : string.Empty;
            starts.Should().Equal(($"{prefix}browse -commit={selected},{first}", directory));
        }
        finally
        {
            GitExtensionsProcess.StartForTesting = previous;
        }
    }

    [SetUp]
    public void Setup()
    {
        _executorProvider = Substitute.For<IGitExecutorProvider>();
        _branchNameCache = Substitute.For<IRepositoryCurrentBranchNameCache>();
        _invalidRepositoryRemover = Substitute.For<IInvalidRepositoryRemover>();
        _service = new RepositoryHistoryUIService(_executorProvider, _branchNameCache, _invalidRepositoryRemover);
    }

    [AvaloniaTest]
    public async Task TriggerBranchNameCacheUpdate_should_release_the_UI_thread_before_reading_branches()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using SplitSettingsScope splitSettings = new();
        string path = Path.Join(Path.GetTempPath(), "repository-menu-branch");
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(path)]);
        await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync([new Repository(path)]);
        _branchNameCache.IsEmpty.Returns(true);

        TaskCompletionSource<bool> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim returned = new();
        _branchNameCache.GetUpdatedBranchName(path).Returns(_ =>
        {
            read.TrySetResult(!ThreadHelper.JoinableTaskContext.IsOnMainThread && returned.Wait(TimeSpan.FromSeconds(5)));
            return "main";
        });

        _service.TriggerBranchNameCacheUpdate();
        returned.Set();
        (await read.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        _branchNameCache.Received(1).GetUpdatedBranchName(path);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task PopulateRecentRepositoriesMenu_should_append_without_removing_existing_items(bool hasHistory)
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        string path = Path.Join(Path.GetTempPath(), "repository-menu-append");
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync(hasHistory ? [new Repository(path)] : []);
        ToolStripMenuItem existing = new() { Header = "Existing" };
        ToolStripDropDownItem container = new();
        container.Items.Add(existing);

        _service.PopulateRecentRepositoriesMenu(container);

        container.Items.Should().HaveCount(hasHistory ? 2 : 1);
        container.Items[0].Should().BeSameAs(existing);
        if (hasHistory)
        {
            container.Items.OfType<ToolStripMenuItem>().Last().Tag
                .Should().BeOfType<Repository>().Which.Path.Should().Be(path);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Start_menu_should_rebuild_recent_items_before_each_population(bool hasHistory)
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        string path = Path.Join(Path.GetTempPath(), "repository-menu-repeat");
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync(hasHistory ? [new Repository(path)] : []);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IRepositoryHistoryUIService)).Returns(_service);
        using StartToolStripMenuItem menu = new();
        menu.Initialize(() => commands);
        MenuItem recent = menu.GetTestAccessor().RecentRepositoriesMenuItem;
        MenuItem clear = menu.FindControl<MenuItem>("tsmiRecentRepositoriesClear")!;

        for (int opening = 0; opening < 2; opening++)
        {
            recent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

            recent.Items.Should().HaveCount(hasHistory ? 3 : 0);
            if (hasHistory)
            {
                recent.Items.OfType<ToolStripMenuItem>().Should().ContainSingle()
                    .Which.Tag.Should().BeOfType<Repository>().Which.Path.Should().Be(path);
                recent.Items.OfType<Separator>().Should().ContainSingle();
                recent.Items.Last().Should().BeSameAs(clear);
            }
        }
    }

    [AvaloniaTest]
    public async Task Start_menu_should_read_current_history_on_each_opening()
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IRepositoryHistoryUIService)).Returns(_service);
        using StartToolStripMenuItem menu = new();
        menu.Initialize(() => commands);
        MenuItem recent = menu.GetTestAccessor().RecentRepositoriesMenuItem;

        foreach (string name in new[] { "first", "second" })
        {
            string path = Path.Join(Path.GetTempPath(), "repository-menu-" + name);
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(path)]);

            recent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

            recent.Items.OfType<ToolStripMenuItem>().Should().ContainSingle()
                .Which.Tag.Should().BeOfType<Repository>().Which.Path.Should().Be(path);
        }
    }

    [AvaloniaTest]
    public void AddRecentRepositories_should_preserve_number_caption_branch_pin_and_tooltip()
    {
        const string path = "/repos/project";
        const string caption = "Project";
        _branchNameCache.GetCachedBranchName(path).Returns("feature/native-menu");
        ToolStripDropDownItem container = new();

        _service.GetTestAccessor().AddRecentRepositories(container, new Repository(path), caption, number: 10);

        ToolStripMenuItem item = container.Items.OfType<ToolStripMenuItem>().Single();
        item.Header.Should().Be("1_0: Project");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(item).Should().Be("feature/native-menu");
        ToolTip.GetTip(item).Should().Be(path);
    }

    [AvaloniaTest]
    public void Repository_item_should_change_to_a_valid_working_directory()
    {
        string path = Path.Join(Path.GetTempPath(), $"GitExtensions.RepositoryHistory-{Guid.NewGuid():N}");
        string gitDirectory = Path.Join(path, ".git");
        Directory.CreateDirectory(gitDirectory);
        File.WriteAllText(Path.Join(gitDirectory, "HEAD"), "ref: refs/heads/main\n");
        IGitExecutor executor = Substitute.For<IGitExecutor>();
        executor.WorkingDir.Returns(path);
        executor.GetGitDirectory().Returns(gitDirectory);
        _executorProvider.GetExecutor(path).Returns(executor);
        ToolStripDropDownItem container = new();
        GitModuleEventArgs? transition = null;
        _service.GitModuleChanged += (_, e) => transition = e;
        _service.GetTestAccessor().AddRecentRepositories(container, new Repository(path), "Valid", number: 1);

        try
        {
            container.Items.OfType<ToolStripMenuItem>().Single()
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            transition.Should().NotBeNull();
            transition!.GitModule.WorkingDir.Should().Be(path);
            _invalidRepositoryRemover.DidNotReceiveWithAnyArgs().ShowDeleteInvalidRepositoryDialog(default!);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [AvaloniaTest]
    [TestCase("cancel", false)]
    [TestCase("cancel", true)]
    [TestCase("selected", true)]
    [TestCase("all", true)]
    public async Task Invalid_repository_removal_should_follow_the_selected_command(string choice, bool hasAnotherInvalidRepository)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(RepositoryHistoryUIServiceTests));
        string validPath = repository.Module.WorkingDir;
        string missingPath = Path.Join(validPath, "missing-repository");
        string otherMissingPath = Path.Join(validPath, "other-missing-repository");
        Repository[] history = hasAnotherInvalidRepository
            ? [new Repository(missingPath), new Repository(validPath), new Repository(otherMissingPath)]
            : [new Repository(missingPath), new Repository(validPath)];
        await LocalRepositoryHistory.Manager.SaveRecentHistoryAsync(history);
        string removeSelected = TranslatedStrings.RemoveSelectedInvalidRepository;
        string removeAll = string.Format(TranslatedStrings.RemoveAllInvalidRepositories, 2);
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Content is AccessText text && text.Text == removeAll)
                .Should().Be(hasAnotherInvalidRepository);
            UpstreamTaskDialogObserver.Click(window, choice switch
            {
                "selected" => removeSelected,
                "all" => removeAll,
                _ => "Cancel",
            });
        });

        new InvalidRepositoryRemover().ShowDeleteInvalidRepositoryDialog(missingPath).Should().Be(choice != "cancel");

        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        IEnumerable<string> expected = history.Select(item => item.Path).Where(path => choice switch
        {
            "selected" => path != missingPath,
            "all" => path == validPath,
            _ => true,
        });
        (await LocalRepositoryHistory.Manager.LoadRecentHistoryAsync()).Select(item => item.Path).Should().Equal(expected);
    }

    [AvaloniaTest]
    public void Repository_item_should_offer_to_remove_an_invalid_working_directory()
    {
        const string path = "/repos/missing";
        ToolStripDropDownItem container = new();
        _service.GetTestAccessor().AddRecentRepositories(container, new Repository(path), "Missing", number: 1);

        container.Items.OfType<ToolStripMenuItem>().Single()
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        _invalidRepositoryRemover.Received(1).ShowDeleteInvalidRepositoryDialog(path);
    }

    [AvaloniaTest]
    public async Task PopulateFavouriteRepositoriesMenu_should_order_categories_and_number_each_category()
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        ToolStripDropDownItem container = new();
        Repository[] repositories =
        [
            new("D repo") { Category = "D" },
            new("A second") { Category = "A" },
            new("C repo") { Category = "C" },
            new("A first") { Category = "A" },
        ];
        await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync(repositories);

        _service.PopulateFavouriteRepositoriesMenu(container);

        ToolStripMenuItem[] categories = [.. container.Items.OfType<ToolStripMenuItem>()];
        categories.Select(item => item.Header).Should().Equal("A", "C", "D");
        categories[0].Items.OfType<ToolStripMenuItem>()
            .Select(item => item.Header)
            .Should().Equal("_1: A second", "_2: A first");
    }

    [AvaloniaTest]
    [TestCase(1, "work_tree&&name", "_1: work__tree&name")]
    [TestCase(9, "A&B", "_9: A_B")]
    [TestCase(10, "Project", "1_0: Project")]
    [TestCase(11, "Project", "11: Project")]
    public void AddRecentRepositories_should_convert_the_complete_source_mnemonic_caption(
        int number, string caption, string expectedHeader)
    {
        ToolStripDropDownItem container = new();
        _service.GetTestAccessor().AddRecentRepositories(container, new Repository("/repos/project"), caption, number);

        ToolStripMenuItem item = container.Items.OfType<ToolStripMenuItem>().Single();
        item.Header.Should().BeOfType<string>().Which.Should().Be(expectedHeader);
        item.Tag.Should().BeOfType<Repository>();
    }

    [AvaloniaTest]
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    [TestCase("main")]
    [TestCase("(no branch)")]
    public void AddRecentRepositories_should_keep_the_cached_branch_in_the_source_shortcut_column(string? branch)
    {
        const string path = "/repos/branch-caption";
        _branchNameCache.GetCachedBranchName(path).Returns(branch);
        ToolStripDropDownItem container = new();
        _service.GetTestAccessor().AddRecentRepositories(container, new Repository(path), "Caption", number: 1);

        ToolStripMenuItem item = container.Items.OfType<ToolStripMenuItem>().Single();
        item.Header.Should().Be("_1: Caption");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(item)
            .Should().Be(string.IsNullOrEmpty(branch) ? null : branch);
        item.InputGesture.Should().BeNull("a cached branch is display text, not a keyboard command");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task AddRecentRepositories_should_show_a_pin_only_for_an_anchored_recent_entry(bool anchored)
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        Repository repository = new(Path.Join(Path.GetTempPath(), "source-anchor"))
        {
            Anchor = anchored ? Repository.RepositoryAnchor.AnchoredInRecent : Repository.RepositoryAnchor.None,
        };
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([repository]);
        ToolStripDropDownItem container = new();
        _service.PopulateRecentRepositoriesMenu(container);
        ToolStripMenuItem item = container.Items.OfType<ToolStripMenuItem>().Single();
        if (anchored)
        {
            item.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.Pin);
        }
        else
        {
            item.Icon.Should().BeNull();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Menu_population_should_retain_the_source_top_count_and_recent_Concat_but_favourite_Union(bool hideTop)
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        using WorkingDirectoryTestSupport.HistoryStorageScope storage = new();
        AppSettings.HideTopRepositoriesFromRecentList.Value = hideTop;
        Repository top = new(Path.Join(Path.GetTempPath(), "source-top"));
        Repository anchoredRecent = new(Path.Join(Path.GetTempPath(), "source-pinned-recent"))
        {
            Anchor = Repository.RepositoryAnchor.AnchoredInRecent,
        };
        Repository tail = new(Path.Join(Path.GetTempPath(), "source-tail"));
        Repository[] repositories = [top, anchoredRecent, tail];
        storage.Storage.Load(Arg.Any<string>()).Returns(repositories);
        ToolStripDropDownItem recent = new();
        ToolStripDropDownItem favourites = new();
        _service.PopulateRecentRepositoriesMenu(recent);
        _service.GetTestAccessor().PopulateFavouriteRepositoriesMenu(favourites, repositories);
        Repository[] expectedRecent = hideTop ? [top, anchoredRecent, tail] : [top, top, anchoredRecent, tail];
        ToolStripMenuItem[] recentItems = [.. recent.Items.OfType<ToolStripMenuItem>()];
        ToolStripMenuItem[] favouriteItems = [.. favourites.Items.OfType<ToolStripMenuItem>()
            .SelectMany(category => category.Items.OfType<ToolStripMenuItem>())];

        recent.Items.OfType<Separator>().Should().ContainSingle();
        recent.Items[1].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripSeparator>();
        recentItems.Select(item => item.Tag).Should().Equal(expectedRecent);
        favouriteItems.Select(item => item.Tag).Should().Equal(top, anchoredRecent, tail);
        recentItems[0].Icon.Should().BeNull("the source top group is not synonymous with pinned repositories");
        recentItems.Should().Contain(item => ReferenceEquals(item.Tag, anchoredRecent) && typeof(Image).IsInstanceOfType(item.Icon));
        recentItems.Should().OnlyContain(item => item.Items.Count == 0);
        favourites.Items.OfType<ToolStripMenuItem>().Should().OnlyContain(category => ReferenceEquals(category.Tag, null) && category.Items.Count > 0);
    }

    [AvaloniaTest]
    public void Menu_population_should_Union_source_info_identity_without_deduplicating_equal_payloads()
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        using WorkingDirectoryTestSupport.HistoryStorageScope storage = new();
        AppSettings.HideTopRepositoriesFromRecentList.Value = false;
        string root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))
            ?? throw new InvalidOperationException("The portable fixture path has no filesystem root.");
        Repository repository = new(root) { Category = "Team" };
        Repository[] repositories = [repository, repository];
        storage.Storage.Load(Arg.Any<string>()).Returns(repositories);
        ToolStripDropDownItem recent = new();
        ToolStripDropDownItem favourites = new();
        _service.PopulateRecentRepositoriesMenu(recent);
        _service.GetTestAccessor().PopulateFavouriteRepositoriesMenu(favourites, repositories);
        ToolStripMenuItem[] favouriteItems = [.. favourites.Items.OfType<ToolStripMenuItem>()
            .SelectMany(category => category.Items.OfType<ToolStripMenuItem>())];

        recent.Items[1].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripSeparator>();
        recent.Items.OfType<ToolStripMenuItem>().Should().HaveCount(3);
        favouriteItems.Should().HaveCount(2,
            "Union removes only a shared RecentRepoInfo across top/recent, not separate source info instances with equal values");
        favouriteItems.Should().OnlyContain(item => ReferenceEquals(item.Tag, repository));
        favouriteItems[0].Should().NotBeSameAs(favouriteItems[1]);
        favouriteItems[0].Tag.Should().BeSameAs(favouriteItems[1].Tag,
            "equal payloads must not retroactively alter source reference-based Union");
    }

    [AvaloniaTest]
    [TestCase(0, 0)]
    [TestCase(0, 3)]
    [TestCase(1, 3)]
    [TestCase(3, 3)]
    public void PopulateRecentRepositoriesMenu_should_insert_one_separator_only_at_the_exact_source_group_boundary(
        int topCount, int count)
    {
        using AppSettingsTestScope settings = new();
        using SplitSettingsScope splitSettings = new();
        using WorkingDirectoryTestSupport.HistoryStorageScope storage = new();
        AppSettings.MaxTopRepositories.Value = topCount;
        Repository[] repositories = [.. Enumerable.Range(0, count).Select(index => new Repository($"Group {index}"))];
        storage.Storage.Load(Arg.Any<string>()).Returns(repositories);
        ToolStripDropDownItem container = new();

        _service.PopulateRecentRepositoriesMenu(container);

        ToolStripMenuItem[] items = [.. container.Items.OfType<ToolStripMenuItem>()];
        items.Select(item => item.Header)
            .Should().Equal(Enumerable.Range(0, count).Select(index => $"_{index + 1}: Group {index}"));
        int expectedSeparators = topCount > 0 && topCount < count ? 1 : 0;
        container.Items.OfType<Separator>().Should().HaveCount(expectedSeparators);
        if (expectedSeparators > 0)
        {
            container.Items[topCount].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripSeparator>();
        }
    }

    [AvaloniaTest]
    public void Repository_history_input_fixture_should_not_infer_a_group_from_an_anchor()
    {
        RepositoryHistoryEntry anchored = new(new Repository("/repos/legacy-pinned"), "Pinned", null,
            IsFavourite: false, IsAnchored: true);
        RepositoryHistoryEntry[] entries = [anchored];
        RepositoryHistorySnapshot snapshot = new(entries, []);
        (IReadOnlyList<RepositoryHistoryEntry> recent, IReadOnlyList<RepositoryHistoryEntry> favourites) = snapshot;
        ToolStripDropDownItem container = new();

        RepositoryHistoryTestHelper.PopulateRecentFixture(_service, container, snapshot);

        snapshot.TopCount.Should().Be(0);
        recent.Should().BeSameAs(entries);
        favourites.Should().BeEmpty();
        container.Items.OfType<Separator>().Should().BeEmpty(
            "existing snapshot constructors supplied no splitter boundary, so pin state must not invent one");
    }

    [AvaloniaTest]
    [TestCase(RawInputModifiers.None, RawInputModifiers.None, false)]
    [TestCase(RawInputModifiers.Control, RawInputModifiers.Control, true)]
    [TestCase(RawInputModifiers.Control, RawInputModifiers.Control | RawInputModifiers.Shift, false)]
    [TestCase(RawInputModifiers.Control, RawInputModifiers.Control | RawInputModifiers.Alt, false)]
    [TestCase(RawInputModifiers.Control, RawInputModifiers.Control | RawInputModifiers.Meta, false)]
    [TestCase(RawInputModifiers.None, RawInputModifiers.Shift, false)]
    [TestCase(RawInputModifiers.None, RawInputModifiers.Alt, false)]
    [TestCase(RawInputModifiers.None, RawInputModifiers.Meta, false)]
    [TestCase(RawInputModifiers.None, RawInputModifiers.Control, true)]
    [TestCase(RawInputModifiers.Control, RawInputModifiers.None, false)]
    public async Task Repository_item_should_capture_new_instance_routing_only_for_the_exact_source_Control_modifier(
        RawInputModifiers down, RawInputModifiers up, bool expected)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using SplitSettingsScope splitSettings = new();
        string path = Path.Join(Path.GetTempPath(), $"GitExtensions.RepositoryModifiers-{Guid.NewGuid():N}");
        string gitDirectory = Path.Join(path, ".git");
        Directory.CreateDirectory(gitDirectory);
        File.WriteAllText(Path.Join(gitDirectory, "HEAD"), "ref: refs/heads/main\n");
        IGitExecutor executor = Substitute.For<IGitExecutor>();
        executor.WorkingDir.Returns(path);
        executor.GetGitDirectory().Returns(gitDirectory);
        _executorProvider.GetExecutor(path).Returns(executor);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IRepositoryHistoryUIService)).Returns(_service);
        using StartToolStripMenuItem start = new();
        start.Initialize(() => commands);
        Window window = new()
        {
            Width = 600,
            Height = 180,
            Content = new MenuStripEx { Items = { start }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top },
        };
        GitModuleEventArgs? transition = null;
        _service.GitModuleChanged += (_, e) => transition = e;
        string? launchedPath = null;
        Func<string, string, IProcess>? previousStart = GitExtensionsProcess.StartForTesting;
        GitExtensionsProcess.StartForTesting = (_, workingDirectory) =>
        {
            launchedPath = workingDirectory;
            return Substitute.For<IProcess>();
        };
        try
        {
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new Repository(path)]);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            start.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem recent = start.GetTestAccessor().RecentRepositoriesMenuItem;
            recent.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            ToolStripMenuItem item = recent.Items.OfType<ToolStripMenuItem>().Single();
            TopLevel popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing recent repository popup.");
            Point center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(center, MouseButton.Left, down);
            transition.Should().BeNull();
            launchedPath.Should().BeNull();
            popup.MouseUp(center, MouseButton.Left, up);
            Dispatcher.UIThread.RunJobs();

            (launchedPath is not null).Should().Be(expected,
                "source Control.ModifierKeys == Keys.Control excludes every additional modifier");
            if (expected)
            {
                launchedPath.Should().Be(path);
                transition.Should().BeNull();
            }
            else
            {
                transition.Should().NotBeNull();
                transition!.GitModule.WorkingDir.Should().Be(path);
            }

            transition = null;
            launchedPath = null;
            item.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.A,
                KeyModifiers = KeyModifiers.Control,
            });
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            launchedPath.Should().BeNull("an unrelated key must not supply the modifiers for a later programmatic click");
            transition.Should().NotBeNull();
            transition!.GitModule.WorkingDir.Should().Be(path);
        }
        finally
        {
            window.Close();
            GitExtensionsProcess.StartForTesting = previousStart;
            Directory.Delete(path, recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task Start_favourite_should_ignore_modified_Enter_and_open_on_plain_Enter()
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope context = new();
        using SplitSettingsScope splitSettings = new();
        string path = Path.Join(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}");
        await RepositoryHistoryManager.Locals.SaveFavouriteHistoryAsync([new Repository(path) { Category = "Projects" }]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IRepositoryHistoryUIService)).Returns(_service);
        using StartToolStripMenuItem start = new();
        start.Initialize(() => commands);
        Window window = new()
        {
            Width = 600,
            Height = 180,
            Content = new MenuStripEx { Items = { start }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top },
        };
        Func<string, string, IProcess>? previousStart = GitExtensionsProcess.StartForTesting;
        GitExtensionsProcess.StartForTesting = (_, _) => throw new AssertionException("Enter must not launch a second instance.");
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            start.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem favourites = start.FavouriteRepositoriesMenuItem;
            favourites.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem category = favourites.Items.OfType<MenuItem>().Single();
            category.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            MenuItem item = category.Items.OfType<MenuItem>().Single();
            item.Focus(NavigationMethod.Directional).Should().BeTrue();
            TopLevel popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing favourite repository popup.");

            popup.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, keySymbol: null);
            popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            category.IsSubMenuOpen.Should().BeTrue();
            _invalidRepositoryRemover.DidNotReceiveWithAnyArgs().ShowDeleteInvalidRepositoryDialog(default!);

            popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            _invalidRepositoryRemover.Received(1).ShowDeleteInvalidRepositoryDialog(path);
            category.IsSubMenuOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
            GitExtensionsProcess.StartForTesting = previousStart;
        }
    }

    private sealed class SplitSettingsScope : IDisposable
    {
        private readonly int _maximum = AppSettings.MaxTopRepositories;
        private readonly bool _hideTop = AppSettings.HideTopRepositoriesFromRecentList.Value;
        private readonly bool _sortTop = AppSettings.SortTopRepos;
        private readonly bool _sortRecent = AppSettings.SortRecentRepos;
        private readonly ShorteningRecentRepoPathStrategy _shortening = AppSettings.ShorteningRecentRepoPathStrategy;

        public SplitSettingsScope()
        {
            AppSettings.MaxTopRepositories.Value = 1;
            AppSettings.HideTopRepositoriesFromRecentList.Value = true;
            AppSettings.SortTopRepos.Value = false;
            AppSettings.SortRecentRepos.Value = false;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
        }

        public void Dispose()
        {
            AppSettings.MaxTopRepositories.Value = _maximum;
            AppSettings.HideTopRepositoriesFromRecentList.Value = _hideTop;
            AppSettings.SortTopRepos.Value = _sortTop;
            AppSettings.SortRecentRepos.Value = _sortRecent;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = _shortening;
        }
    }
}
