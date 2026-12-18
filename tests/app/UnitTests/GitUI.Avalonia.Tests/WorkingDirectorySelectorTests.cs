using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Host;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.Menus;
using GitUI.Compat;
using GitUI.Hotkey;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class WorkingDirectorySelectorTests
{
    [SetUp]
    public void SetUp()
        => GitUI.ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

    [TearDown]
    public void TearDown() => WorkingDirectoryTestSupport.Reset();

    [AvaloniaTest]
    public void FormBrowse_should_construct_with_the_same_named_working_directory_split_button()
    {
        FormBrowse form = new();

        WorkingDirectoryToolStripSplitButton selector =
            form.FindControl<WorkingDirectoryToolStripSplitButton>("_NO_TRANSLATE_WorkingDir")
            ?? throw new InvalidOperationException("The working-directory selector was not created.");

        selector.Icon.Should().BeSameAs(GitUI.Properties.Images.RepoOpen);
        selector.Flyout.Should().BeOfType<NativeToolStripDropDownMenuFlyout>();
        selector.Height.Should().Be(22, "the original 96-DPI Designer specifies a 22-pixel toolbar item");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    public void WorkingDirectoryToolStripSplitButton_should_build_and_filter_favourites_and_recent_repositories()
    {
        int originalMaximum = AppSettings.MaxTopRepositories;
        bool originalHideTop = AppSettings.HideTopRepositoriesFromRecentList.Value;
        bool originalSortTop = AppSettings.SortTopRepos;
        bool originalSortRecent = AppSettings.SortRecentRepos;
        ShorteningRecentRepoPathStrategy originalShortening = AppSettings.ShorteningRecentRepoPathStrategy;
        try
        {
            AppSettings.MaxTopRepositories.Value = 1;
            AppSettings.HideTopRepositoriesFromRecentList.Value = true;
            AppSettings.SortTopRepos.Value = false;
            AppSettings.SortRecentRepos.Value = false;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
            Repository favourite = new(@"C:\repos\favourite")
            {
                Category = "Team",
                Anchor = Repository.RepositoryAnchor.AnchoredInTop,
            };
            Repository alpha = new(@"C:\repos\alpha");
            Repository beta = new(@"C:\repos\beta") { Anchor = Repository.RepositoryAnchor.AnchoredInRecent };
            WorkingDirectoryToolStripSplitButton selector = new();
            WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();

            accessor.FillDropDown([favourite], [alpha, beta]);

            MenuItem[] repositoryItems = Flatten(accessor.Menu.Items)
                .Where(item => item.Tag is RecentRepoInfo)
                .ToArray();
            repositoryItems.Should().HaveCount(3);
            repositoryItems.Select(item => ((RecentRepoInfo)item.Tag!).Repo.Path)
                .Should().BeEquivalentTo(favourite.Path, alpha.Path, beta.Path);
            accessor.Menu.Items.OfType<MenuItem>()
                .Should().Contain(item => item.Header as string == "_Favorite repositories");
            MenuItem favouriteMenu = accessor.Menu.Items.OfType<MenuItem>()
                .Single(item => item.Header as string == "_Favorite repositories");
            favouriteMenu.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.Star);
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == favourite.Path)
                .Icon.Should().BeNull("native favourite children call AddRecentRepositories without its anchored opt-in");
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == alpha.Path)
                .Icon.Should().BeNull("membership of the splitter's top group is not an anchor");
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == beta.Path)
                .Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.Pin);
            MenuItem[] sizedItems = accessor.Menu.Items.OfType<MenuItem>()
                .Where(item => item.Header != accessor.Filter)
                .ToArray();
            sizedItems.Select(item => item.Width).Distinct().Should().ContainSingle(
                "WinForms gives every ordinary ToolStrip row the width of the widest item");
            accessor.Filter.Width.Should().Be(sizedItems[0].Width - 60,
                "the source reserves sixty pixels after the popup's trailing layout border is excluded");

            accessor.Filter.Text = "beta";
            accessor.ApplyFilterForTesting();

            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == beta.Path)
                .IsVisible.Should().BeTrue();
            repositoryItems.Where(item => ((RecentRepoInfo)item.Tag!).Repo.Path == alpha.Path)
                .Should().OnlyContain(item => !item.IsVisible);
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == favourite.Path)
                .IsVisible.Should().BeTrue("the source excludes the favourite submenu and its children from filtering");
            accessor.Menu.Items.OfType<MenuItem>()
                .Where(item => item.Tag is not RecentRepoInfo)
                .Should().Contain(item => item.IsVisible && item.Header as string == "_Open...");
        }
        finally
        {
            AppSettings.MaxTopRepositories.Value = originalMaximum;
            AppSettings.HideTopRepositoriesFromRecentList.Value = originalHideTop;
            AppSettings.SortTopRepos.Value = originalSortTop;
            AppSettings.SortRecentRepos.Value = originalSortRecent;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = originalShortening;
        }
    }

    [AvaloniaTest]
    public void Working_directory_popup_should_fit_the_repository_caption_line()
    {
        WorkingDirectoryToolStripSplitButton selector = new() { FontSize = 26 };
        Initialize(selector);
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        accessor.FillDropDown([], [new Repository("packaging-gyp")]);
        MenuItem row = accessor.Menu.Items.OfType<MenuItem>().Single(item => item.Header is string caption && caption.Contains("packaging-gyp"));
        TextBlock label = new() { Text = (string)row.Header!, FontFamily = row.FontFamily, FontSize = row.FontSize };
        label.Measure(new Avalonia.Size(double.PositiveInfinity, double.PositiveInfinity));
        accessor.Layout.TextRectangle.Height.Should().BeGreaterThanOrEqualTo(label.DesiredSize.Height);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Working_directory_popup_should_use_source_alignment_insets_and_shortcut_spelling()
    {
        HotkeySettings browse = HotkeySettingsManager.CreateDefaultSettingsCore(scriptsManager: null)
            .Single(settings => settings.Name == FormBrowse.HotkeySettingsName);
        WorkingDirectoryToolStripSplitButton selector = new();
        Initialize(selector);
        selector.RefreshShortcutKeys(browse.Commands);
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        accessor.FillDropDown([], []);

        accessor.Menu.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
        accessor.Menu.FlyoutPresenterClasses.Should().Contain("gitextensions-branch-menu");
        accessor.FilterHost.Height.Should().Be(WinFormsGraphicsTextMeasurer.GetFontHeight(accessor.Filter) + 4 + 3
            + accessor.Filter.Margin.Top + accessor.Filter.Margin.Bottom,
            "the hosted TextBox uses its own resolved Font.Height and native border/margin algorithm");
        if (OperatingSystem.IsWindows())
        {
            accessor.FilterHost.Height.Should().Be(25, "the actual native 96-DPI Segoe UI 9pt probes retain this result");
        }

        MenuItem open = accessor.Menu.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == "_Open...");
        MenuItem close = accessor.Menu.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == "_Close (go to Dashboard)");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(open).Should().Be("Ctrl+O");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(close).Should().Be("Ctrl+W");
        close.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.DashboardFolderGit);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("")]
    [TestCase("English")]
    public void Initialized_working_directory_popup_should_keep_the_original_neutral_menu_captions(string translationName)
    {
        using TranslationTestScope translation = new(translationName);
        WorkingDirectoryToolStripSplitButton selector = new();
        Initialize(selector);
        Window window = new() { Width = 480, Height = 100, Content = selector };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Button primaryButton = selector.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "PART_PrimaryButton");

            Click(window, primaryButton, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            MenuFlyout menu = (MenuFlyout)selector.Flyout!;
            menu.IsOpen.Should().BeTrue();
            menu.Items.OfType<MenuItem>().Select(item => item.Header)
                .Should().ContainInOrder("_Open...", "_Close (go to Dashboard)");
        }
        finally
        {
            selector.Flyout!.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(0)]
    [TestCase(3)]
    [TestCase(12)]
    public void Working_directory_snapshot_should_keep_exact_top_group_boundary_numbers_and_source_icons(int topCount)
    {
        RepositoryHistoryEntry[] recent = Enumerable.Range(1, 12)
            .Select(number => new RepositoryHistoryEntry(
                new Repository($"/repos/repository-{number}"), $"repository-{number}", $"branch-{number}",
                IsFavourite: false, IsAnchored: number == 10))
            .ToArray();
        RepositoryHistoryEntry favourite = new(
            new Repository("/repos/favourite") { Category = "Team" }, "favourite", "main",
            IsFavourite: true, IsAnchored: true);
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();

        accessor.FillDropDown(new RepositoryHistorySnapshot(recent, [favourite]) { TopCount = topCount });

        MenuItem[] recentItems = accessor.Menu.Items.OfType<MenuItem>()
            .Where(item => item.Tag is RepositoryHistoryEntry)
            .ToArray();
        recentItems.Select(item => item.Tag).Should().Equal(recent);
        recentItems[0].Header.Should().Be("_1: repository-1");
        recentItems[9].Header.Should().Be("1_0: repository-10");
        recentItems[10].Header.Should().Be("11: repository-11");
        recentItems[0].Icon.Should().BeNull();
        recentItems[9].Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.Pin);
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(recentItems[9]).Should().Be("branch-10");
        accessor.Menu.Items.OfType<Separator>().Should().HaveCount(topCount is > 0 and < 12 ? 4 : 3);
        if (topCount is > 0 and < 12)
        {
            int boundary = accessor.Menu.Items.IndexOf(recentItems[topCount - 1]) + 1;
            accessor.Menu.Items[boundary].Should().BeOfType<NativeToolStripDropDownSeparator>();
            accessor.Menu.Items[boundary + 1].Should().BeSameAs(recentItems[topCount],
                "the service's source splitter boundary does not depend on recent-item anchor flags");
        }

        MenuItem favouriteMenu = accessor.Menu.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == "_Favorite repositories");
        favouriteMenu.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.Star);
        MenuItem favouriteItem = Flatten(favouriteMenu.Items).Single(item => item.Tag is RepositoryHistoryEntry);
        favouriteItem.Icon.Should().BeNull();
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(favouriteItem).Should().Be("main");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [NonParallelizable]
    [TestCase(false, "repo_main", "team_core", "repo__main", "team__core")]
    [TestCase(true, "repo_main", "team_core", "repo__main", "team__core")]
    [TestCase(false, "work_tree", "team_core", "work__tree", "team__core")]
    [TestCase(true, "work_tree", "team_core", "work__tree", "team__core")]
    [TestCase(false, "repo&main", "team&core", "repo_main", "team_core")]
    [TestCase(true, "repo&main", "team&core", "repo_main", "team_core")]
    [TestCase(false, "repo&&main", "team&&core", "repo&main", "team&core")]
    [TestCase(true, "repo&&main", "team&&core", "repo&main", "team&core")]
    public void Working_directory_raw_and_snapshot_captions_should_preserve_source_mnemonics_and_literal_underscores(
        bool snapshot, string caption, string category, string mappedCaption, string mappedCategory)
    {
        int originalMaximum = AppSettings.MaxTopRepositories;
        bool originalHideTop = AppSettings.HideTopRepositoriesFromRecentList.Value;
        bool originalSortTop = AppSettings.SortTopRepos;
        bool originalSortRecent = AppSettings.SortRecentRepos;
        ShorteningRecentRepoPathStrategy originalShortening = AppSettings.ShorteningRecentRepoPathStrategy;
        try
        {
            AppSettings.MaxTopRepositories.Value = 0;
            AppSettings.HideTopRepositoriesFromRecentList.Value = true;
            AppSettings.SortTopRepos.Value = false;
            AppSettings.SortRecentRepos.Value = false;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
            Repository[] recent = Enumerable.Range(1, 10).Select(number => new Repository($"repository-{number}"))
                .Append(new Repository(caption))
                .ToArray();
            Repository favourite = new("favourite") { Category = category };
            WorkingDirectoryToolStripSplitButton selector = new();
            WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
            if (snapshot)
            {
                accessor.FillDropDown(new RepositoryHistorySnapshot(
                    recent.Select(repository => new RepositoryHistoryEntry(
                        repository, repository.Path, null, IsFavourite: false, IsAnchored: false)).ToArray(),
                    [new RepositoryHistoryEntry(favourite, "favourite", null, IsFavourite: true, IsAnchored: false)]));
            }
            else
            {
                accessor.FillDropDown([favourite], recent);
            }

            MenuItem[] items = accessor.Menu.Items.OfType<MenuItem>()
                .Where(item => item.Tag is RecentRepoInfo or RepositoryHistoryEntry)
                .ToArray();
            items.Should().HaveCount(11);
            items[0].Header.Should().Be("_1: repository-1");
            items[9].Header.Should().Be("1_0: repository-10");
            items[10].Header.Should().Be($"11: {mappedCaption}",
                "source number eleven supplies no numeric prefix, so literal underscores cannot become an accidental access key");
            MenuItem favourites = accessor.Menu.Items.OfType<MenuItem>()
                .Single(item => item.Header as string == "_Favorite repositories");
            favourites.Items.OfType<MenuItem>().Single().Header.Should().Be(mappedCategory);

            accessor.Filter.Text = caption;
            accessor.ApplyFilterForTesting();
            items[10].IsVisible.Should().BeTrue("source filtering searches the original caption, not its escaped AccessText Header");
            if (caption.Contains('_', StringComparison.Ordinal))
            {
                accessor.Filter.Text = "__";
                accessor.ApplyFilterForTesting();
                items[10].IsVisible.Should().BeFalse("escaping one literal underscore must not add searchable underscores");
            }
            else
            {
                accessor.Filter.Text = caption.Contains("&&", StringComparison.Ordinal) ? "repo&main" : "repo&&main";
                accessor.ApplyFilterForTesting();
                items[10].IsVisible.Should().BeFalse("native literal and mnemonic ampersands remain distinct in raw ToolStripItem.Text");
            }

            accessor.Filter.Text = "&1:";
            accessor.ApplyFilterForTesting();
            items[0].IsVisible.Should().BeTrue("the native numeric mnemonic marker remains part of searchable item text");
            accessor.Filter.Text = "_1:";
            accessor.ApplyFilterForTesting();
            items[0].IsVisible.Should().BeFalse("the Avalonia mnemonic marker is not source filter text");
        }
        finally
        {
            AppSettings.MaxTopRepositories.Value = originalMaximum;
            AppSettings.HideTopRepositoriesFromRecentList.Value = originalHideTop;
            AppSettings.SortTopRepos.Value = originalSortTop;
            AppSettings.SortRecentRepos.Value = originalSortRecent;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = originalShortening;
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public void Working_directory_shortcut_refresh_should_update_retained_fixed_items_without_rebuilding(bool openPopup)
    {
        HotkeySettings browse = HotkeySettingsManager.CreateDefaultSettingsCore(scriptsManager: null)
            .Single(settings => settings.Name == FormBrowse.HotkeySettingsName);
        WorkingDirectoryToolStripSplitButton selector = new();
        Initialize(selector);
        selector.RefreshShortcutKeys(browse.Commands);
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        accessor.PrepareDropDown([], []);
        Window window = new() { Width = 480, Height = 100, Content = selector };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            if (openPopup)
            {
                accessor.Menu.ShowAt(selector);
                Dispatcher.UIThread.RunJobs();
            }

            object?[] retainedItems = accessor.Menu.Items.ToArray();
            accessor.Filter.Text = "retained search";
            MenuItem open = accessor.Menu.Items.OfType<MenuItem>()
                .Single(item => item.Header as string == "_Open...");
            MenuItem close = accessor.Menu.Items.OfType<MenuItem>()
                .Single(item => item.Header as string == "_Close (go to Dashboard)");
            HotkeyCommand openCommand = browse.Commands!.Single(command => command.CommandCode == (int)FormBrowse.Command.OpenRepo);
            HotkeyCommand closeCommand = browse.Commands!.Single(command => command.CommandCode == (int)FormBrowse.Command.CloseRepository);
            openCommand.KeyData = GitExtensions.Shims.WinForms.Keys.Control | GitExtensions.Shims.WinForms.Keys.Oemcomma;
            closeCommand.KeyData = GitExtensions.Shims.WinForms.Keys.Shift | GitExtensions.Shims.WinForms.Keys.W;

            selector.RefreshShortcutKeys(browse.Commands);
            Dispatcher.UIThread.RunJobs();

            accessor.Menu.Items.Should().Equal(retainedItems);
            accessor.Filter.Text.Should().Be("retained search");
            accessor.Menu.IsOpen.Should().Be(openPopup);
            open.InputGesture.Should().Be(KeysMapper.ToKeyGesture(openCommand.KeyData));
            close.InputGesture.Should().Be(new KeyGesture(Key.W, KeyModifiers.Shift));
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(open).Should().Be("Ctrl+,");
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(close).Should().Be("Shift+W");
            if (openPopup)
            {
                open.GetVisualDescendants().OfType<TextBlock>()
                    .Single(block => block.Name == "PART_InputGestureText").Text.Should().Be("Ctrl+,");
                close.GetVisualDescendants().OfType<TextBlock>()
                    .Single(block => block.Name == "PART_InputGestureText").Text.Should().Be("Shift+W");
            }
        }
        finally
        {
            accessor.Menu.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Working_directory_selector_should_ignore_refresh_until_initialized()
    {
        WorkingDirectoryToolStripSplitButton selector = new() { Content = "WorkingDir" };

        selector.RefreshContent();

        selector.Content.Should().Be("WorkingDir");
    }

    [AvaloniaTest]
    public void Working_directory_selector_should_show_branch_hints_but_filter_only_source_captions()
    {
        Repository alpha = new(@"C:\repos\alpha");
        Repository beta = new(@"C:\repos\beta");
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        accessor.FillDropDown(new RepositoryHistorySnapshot(
            [
                new RepositoryHistoryEntry(alpha, "alpha", "main", IsFavourite: false, IsAnchored: false),
                new RepositoryHistoryEntry(beta, "beta", "feature", IsFavourite: false, IsAnchored: false),
            ],
            []));

        MenuItem[] repositoryItems = Flatten(accessor.Menu.Items)
            .Where(item => item.Tag is RepositoryHistoryEntry)
            .ToArray();
        repositoryItems.Should().HaveCount(2);
        MenuItem betaItem = repositoryItems.Single(
            item => ((RepositoryHistoryEntry)item.Tag!).Repository.Path == beta.Path);
        betaItem.Header.Should().Be("_2: beta");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(betaItem).Should().Be("feature");

        accessor.Filter.Text = "feature";
        accessor.ApplyFilterForTesting();

        repositoryItems.Single(item => ((RepositoryHistoryEntry)item.Tag!).Repository.Path == alpha.Path)
            .IsVisible.Should().BeFalse();
        repositoryItems.Single(item => ((RepositoryHistoryEntry)item.Tag!).Repository.Path == beta.Path)
            .IsVisible.Should().BeFalse("branch hints are shortcut text, not the native item caption");

        accessor.Filter.Text = "beta";
        accessor.ApplyFilterForTesting();
        betaItem.IsVisible.Should().BeTrue();
        accessor.Filter.Text = " beta ";
        accessor.ApplyFilterForTesting();
        betaItem.IsVisible.Should().BeFalse("the source does not trim a nonempty search expression");
        accessor.Filter.Text = " ";
        accessor.ApplyFilterForTesting();
        repositoryItems.Should().OnlyContain(item => item.IsVisible);
    }

    [AvaloniaTest]
    public void WorkingDirectoryToolStripSplitButton_primary_and_arrow_clicks_should_open_repository_menu()
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        Repository alpha = new(@"C:\repos\alpha");
        Repository beta = new(@"C:\repos\beta");
        accessor.PrepareDropDown([], [alpha, beta]);
        Window window = new()
        {
            Width = 320,
            Height = 80,
            Content = selector,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Button[] templateButtons = selector.GetVisualDescendants()
                .OfType<Button>()
                .Where(button => button.Name is "PART_PrimaryButton" or "PART_SecondaryButton")
                .ToArray();
            Button primaryButton = templateButtons.Single(button => button.Name == "PART_PrimaryButton");
            Button secondaryButton = templateButtons.Single(button => button.Name == "PART_SecondaryButton");

            Click(window, primaryButton, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.IsOpen.Should().BeTrue("the main button mirrors WinForms ButtonClick/ShowDropDown");

            TopLevel popup = TopLevel.GetTopLevel(accessor.Filter)
                ?? throw new InvalidOperationException("The repository flyout was not attached to a top level.");
            Click(popup, accessor.Filter, MouseButton.Left);
            popup.KeyTextInput("beta");
            Dispatcher.UIThread.RunJobs();

            accessor.Filter.Text.Should().Be("beta");
            MenuItem[] repositoryItems = Flatten(accessor.Menu.Items)
                .Where(item => item.Tag is RecentRepoInfo)
                .ToArray();
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == alpha.Path)
                .IsVisible.Should().BeFalse();
            repositoryItems.Single(item => ((RecentRepoInfo)item.Tag!).Repo.Path == beta.Path)
                .IsVisible.Should().BeTrue();

            accessor.Menu.Hide();
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.IsOpen.Should().BeFalse();

            accessor.PrepareDropDown([], []);
            Click(window, secondaryButton, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.IsOpen.Should().BeTrue("the arrow is the split button's normal flyout trigger");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(false)]
    [TestCase(true)]
    public void Working_directory_focused_filter_Escape_should_close_without_clearing_until_actual_reopen(bool rightToLeft)
    {
        WorkingDirectoryToolStripSplitButton selector = new()
        {
            FlowDirection = rightToLeft ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight,
        };
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        IRepositoryHistoryUIService history = Substitute.For<IRepositoryHistoryUIService>();
        RepositoryHistoryTestHelper.SetSnapshot(history, new RepositoryHistorySnapshot(
            [
                new RepositoryHistoryEntry(new Repository("/repos/alpha"), "alpha", null, IsFavourite: false, IsAnchored: false),
                new RepositoryHistoryEntry(new Repository("/repos/beta"), "beta", null, IsFavourite: false, IsAnchored: false),
            ], []));
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(string.Empty);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        WorkingDirectoryTestSupport.InitializeInputFixture(selector, () => commands, history);
        Window window = new() { Width = 480, Height = 100, Content = selector };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.ShowAt(selector);
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.IsOpen.Should().BeTrue();
            TextBox retainedFilter = accessor.Filter;
            TopLevel popup = TopLevel.GetTopLevel(retainedFilter)
                ?? throw new InvalidOperationException("The hosted search input must be in the actual open popup.");
            Click(popup, retainedFilter, MouseButton.Left);
            popup.KeyTextInput("beta");
            Dispatcher.UIThread.RunJobs();
            retainedFilter.IsFocused.Should().BeTrue();
            retainedFilter.Text.Should().Be("beta");

            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            accessor.Menu.IsOpen.Should().BeFalse();
            retainedFilter.Text.Should().Be("beta", "the native focused input closes the menu without clearing its text");
            history.Received(1).PopulateRecentRepositoriesMenu(Arg.Any<GitUI.Compat.WinFormsControls.ToolStripDropDownItem>());
            accessor.Menu.ShowAt(selector);
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.IsOpen.Should().BeTrue();
            accessor.Filter.Should().BeSameAs(retainedFilter);
            retainedFilter.Text.Should().BeEmpty("only the actual reopened FillDropDown clears the retained native input");
            history.Received(2).PopulateRecentRepositoriesMenu(Arg.Any<GitUI.Compat.WinFormsControls.ToolStripDropDownItem>());
            accessor.Menu.Items.OfType<MenuItem>().Where(item => item.Tag is RepositoryHistoryEntry)
                .Should().OnlyContain(item => item.IsVisible);
        }
        finally
        {
            accessor.Menu.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void WorkingDirectoryToolStripSplitButton_right_click_should_open_repository_picker_only()
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        bool openedRepositoryPicker = false;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormOpenDirectory>((dialog, _) =>
        {
            openedRepositoryPicker = true;
            Dispatcher.UIThread.Post(dialog.Close);
        });
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(string.Empty);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IRepositoryHistoryUIService history = Substitute.For<IRepositoryHistoryUIService>();
        WorkingDirectoryTestSupport.InitializeInputFixture(selector, () => commands, history);
        accessor.PrepareDropDown([], []);
        Window window = new()
        {
            Width = 320,
            Height = 80,
            Content = selector,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Button primaryButton = selector.GetVisualDescendants()
                .OfType<Button>()
                .Single(button => button.Name == "PART_PrimaryButton");

            Click(window, primaryButton, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();

            openedRepositoryPicker.Should().BeTrue();
            accessor.Menu.IsOpen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void WorkingDirectoryToolStripSplitButton_should_route_current_and_new_instance_actions()
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        List<string> current = [];
        List<string> launched = [];
        accessor.SetRepositoryActions(current.Add, launched.Add);

        string currentPath = WorkingDirectoryTestSupport.CreateRepositoryPath("current");
        string newPath = WorkingDirectoryTestSupport.CreateRepositoryPath("new");
        accessor.OpenRepository(currentPath, openInNewInstance: false);
        accessor.OpenRepository(newPath, openInNewInstance: true);

        current.Should().Equal(currentPath);
        launched.Should().Equal(newPath);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(KeyModifiers.None)]
    [TestCase(KeyModifiers.Control)]
    [TestCase(KeyModifiers.Control | KeyModifiers.Shift)]
    [TestCase(KeyModifiers.Control | KeyModifiers.Alt)]
    [TestCase(KeyModifiers.Control | KeyModifiers.Meta)]
    [TestCase(KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt)]
    [TestCase(KeyModifiers.Shift)]
    [TestCase(KeyModifiers.Alt)]
    public void Working_directory_nonactivation_key_should_not_leave_modifier_state_for_a_later_synthetic_Click(
        KeyModifiers modifiers)
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        List<string> current = [];
        List<string> launched = [];
        accessor.SetRepositoryActions(current.Add, launched.Add);
        string path = WorkingDirectoryTestSupport.CreateRepositoryPath("route");
        accessor.FillDropDown(new RepositoryHistorySnapshot(
            [new RepositoryHistoryEntry(new Repository(path), "Route", null, IsFavourite: false, IsAnchored: false)], []));
        MenuItem repository = accessor.Menu.Items.OfType<MenuItem>().Single(item => item.Tag is RepositoryHistoryEntry);

        repository.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.A,
            KeyModifiers = modifiers,
        });

        // This synthetic Click proves only the absence of a stale row snapshot.
        // Real opened release/keyboard activation has separate input-route coverage.
        repository.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        current.Should().Equal(path);
        launched.Should().BeEmpty();
        repository.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        current.Should().Equal(path, path);
        launched.Should().BeEmpty("a nonactivation key is not the current modifier context of either Click");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    [TestCase(RawInputModifiers.None, false)]
    [TestCase(RawInputModifiers.Control, true)]
    [TestCase(RawInputModifiers.Control | RawInputModifiers.Shift, false)]
    [TestCase(RawInputModifiers.Control | RawInputModifiers.Alt, false)]
    public void Working_directory_repository_pointer_route_should_use_only_the_exact_Control_modifier(
        RawInputModifiers modifiers, bool openInNewInstance)
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        List<string> current = [];
        List<string> launched = [];
        accessor.SetRepositoryActions(current.Add, launched.Add);
        Repository repository = new(WorkingDirectoryTestSupport.CreateRepositoryPath("pointer-route"));
        accessor.PrepareDropDown([], [repository]);
        Window window = new() { Width = 480, Height = 100, Content = selector };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            accessor.Menu.ShowAt(selector);
            Dispatcher.UIThread.RunJobs();
            MenuItem item = accessor.Menu.Items.OfType<MenuItem>().First(entry => entry.Tag is RecentRepoInfo);
            TopLevel popup = TopLevel.GetTopLevel(item)
                ?? throw new InvalidOperationException("The repository row must be attached to its actual popup.");

            Click(popup, item, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs();

            current.Should().Equal(openInNewInstance ? Array.Empty<string>() : new[] { repository.Path });
            launched.Should().Equal(openInNewInstance ? new[] { repository.Path } : Array.Empty<string>());
        }
        finally
        {
            accessor.Menu.Hide();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Working_directory_new_instance_should_launch_before_current_window_repository_validation()
    {
        WorkingDirectoryToolStripSplitButton selector = new();
        WorkingDirectoryTestSupport.Accessor accessor = selector.GetTestAccessor();
        List<string> current = [];
        List<string> launched = [];
        accessor.SetRepositoryActions(current.Add, launched.Add);
        string newPath = WorkingDirectoryTestSupport.CreateRepositoryPath("new-instance");
        string invalidPath = Path.Join(newPath, "missing");

        accessor.OpenRepository(newPath, openInNewInstance: true);

        launched.Should().Equal(newPath);
        accessor.InvalidRemover.DidNotReceiveWithAnyArgs().ShowDeleteInvalidRepositoryDialog(default!);
        accessor.OpenRepository(invalidPath, openInNewInstance: false);
        accessor.InvalidRemover.Received(1).ShowDeleteInvalidRepositoryDialog(invalidPath);
        current.Should().BeEmpty();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRecentReposSettings_should_roundtrip_settings_and_repository_actions()
    {
        using AppSettingsTestScope settings = new();
        int originalMaximum = AppSettings.MaxTopRepositories;
        int originalHistorySize = AppSettings.RecentRepositoriesHistorySize;
        int originalWidth = AppSettings.RecentReposComboMinWidth;
        bool originalHideTop = AppSettings.HideTopRepositoriesFromRecentList.Value;
        bool originalSortTop = AppSettings.SortTopRepos;
        bool originalSortRecent = AppSettings.SortRecentRepos;
        ShorteningRecentRepoPathStrategy originalShortening = AppSettings.ShorteningRecentRepoPathStrategy;
        FormRecentReposSettings? form = null;
        try
        {
            AppSettings.MaxTopRepositories.Value = 1;
            AppSettings.RecentRepositoriesHistorySize.Value = 20;
            AppSettings.RecentReposComboMinWidth.Value = 100;
            AppSettings.HideTopRepositoriesFromRecentList.Value = true;
            AppSettings.SortTopRepos.Value = false;
            AppSettings.SortRecentRepos.Value = false;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
            string root = Path.GetDirectoryName(settings.WindowPositionPath)!;
            Repository first = new(Directory.CreateDirectory(Path.Combine(root, "first")).FullName);
            Repository second = new(Directory.CreateDirectory(Path.Combine(root, "second")).FullName);
            ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([first, second]));
            form = new();
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.TopLB.Items.Cast<RecentRepoInfo>().Should().ContainSingle();
            form.RecentLB.Items.Cast<RecentRepoInfo>().Should().ContainSingle();

            RecentRepoInfo top = form.TopLB.Items.Cast<RecentRepoInfo>().Single();
            form.TopLB.SelectedItem = top;
            OpenContextMenu(form.TopLB);
            Click(TopLevel.GetTopLevel(form.anchorToRecentReposToolStripMenuItem)!, form.anchorToRecentReposToolStripMenuItem, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            form.contextMenuStrip1.IsOpen.Should().BeFalse();
            top.Repo.Anchor.Should().Be(Repository.RepositoryAnchor.AnchoredInRecent);
            form.RecentLB.SelectedItem = form.RecentLB.Items
                .Cast<RecentRepoInfo>()
                .Single(item => item.Repo.Path == first.Path);
            OpenContextMenu(form.RecentLB);
            Click(TopLevel.GetTopLevel(form.removeAnchorToolStripMenuItem)!, form.removeAnchorToolStripMenuItem, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            form.contextMenuStrip1.IsOpen.Should().BeFalse();
            top.Repo.Anchor.Should().Be(Repository.RepositoryAnchor.None);

            RecentRepoInfo recent = form.RecentLB.Items.Cast<RecentRepoInfo>().Single();
            form.RecentLB.SelectedItem = recent;
            OpenContextMenu(form.RecentLB);
            Click(TopLevel.GetTopLevel(form.removeRecentToolStripMenuItem)!, form.removeRecentToolStripMenuItem, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            form.contextMenuStrip1.IsOpen.Should().BeFalse();
            form.RecentLB.Items.Cast<RecentRepoInfo>()
                .Should().NotContain(item => item.Repo.Path == second.Path);

            form._NO_TRANSLATE_maxRecentRepositories.Value = 2;
            form._NO_TRANSLATE_RecentRepositoriesHistorySize.Value = 30;
            TextBox width = form.comboMinWidthEdit.GetVisualDescendants().OfType<TextBox>().Single();
            Click(form, width, MouseButton.Left);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput("140");
            form.PressKey(Key.Tab, PhysicalKey.Tab);
            form.comboMinWidthEdit.Value.Should().Be(140);
            form.hideTopRepositoriesFromRecentList.IsChecked = false;
            form.sortTopRepos.IsChecked = true;
            form.sortRecentRepos.IsChecked = true;
            form.middleDotRB.IsChecked = true;
            Click(form, form.Ok, MouseButton.Left);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            form.Close();

            AppSettings.MaxTopRepositories.Value.Should().Be(2);
            AppSettings.RecentRepositoriesHistorySize.Value.Should().Be(30);
            AppSettings.RecentReposComboMinWidth.Value.Should().Be(140);
            AppSettings.HideTopRepositoriesFromRecentList.Value.Should().BeFalse();
            AppSettings.SortTopRepos.Value.Should().BeTrue();
            AppSettings.SortRecentRepos.Value.Should().BeTrue();
            AppSettings.ShorteningRecentRepoPathStrategy.Value.Should().Be(ShorteningRecentRepoPathStrategy.MiddleDots);
            IList<Repository> saved = ThreadHelper.JoinableTaskFactory.Run(RepositoryHistoryManager.Locals.LoadRecentHistoryAsync);
            saved.Should().ContainSingle().Which.Path.Should().Be(first.Path);
            using FormRecentReposSettings reopened = new();
            reopened.Show();
            Dispatcher.UIThread.RunJobs();
            reopened.comboMinWidthEdit.Value.Should().Be(140);
            reopened.TopLB.Items.OfType<RecentRepoInfo>().Should().ContainSingle().Which.Repo.Path.Should().Be(first.Path);
            Click(reopened, reopened.FindControl<Button>("Abort")!, MouseButton.Left);
        }
        finally
        {
            form?.Close();
            AppSettings.MaxTopRepositories.Value = originalMaximum;
            AppSettings.RecentRepositoriesHistorySize.Value = originalHistorySize;
            AppSettings.RecentReposComboMinWidth.Value = originalWidth;
            AppSettings.HideTopRepositoriesFromRecentList.Value = originalHideTop;
            AppSettings.SortTopRepos.Value = originalSortTop;
            AppSettings.SortRecentRepos.Value = originalSortRecent;
            AppSettings.ShorteningRecentRepoPathStrategy.Value = originalShortening;
        }

        return;

        void OpenContextMenu(ListBox list)
        {
            Dispatcher.UIThread.RunJobs();
            ListBoxItem container = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => ReferenceEquals(item.Content, list.SelectedItem));
            Point point = container.TranslatePoint(new Point(10, 8), form)!.Value;
            form.MouseDown(point, MouseButton.Right);
            form.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            form.contextMenuStrip1.IsOpen.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Recent_repository_settings_should_keep_new_history_and_save_only_approved_anchors(bool removeInDialog, bool save)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxTopRepositories.Value = 1;
        AppSettings.RecentRepositoriesHistorySize.Value = 20;
        string root = Path.GetDirectoryName(settings.WindowPositionPath)!;
        Repository first = new(Directory.CreateDirectory(Path.Combine(root, "edit anchor")).FullName);
        Repository remove = new(Directory.CreateDirectory(Path.Combine(root, "remove")).FullName);
        Repository other = new(Directory.CreateDirectory(Path.Combine(root, "other anchor")).FullName);
        Repository newest = new(Directory.CreateDirectory(Path.Combine(root, "newest")).FullName);
        ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.SaveRecentHistoryAsync([first, remove, other]));

        using FormRecentReposSettings form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        InvokeMenu(first.Path, form.anchorToRecentReposToolStripMenuItem);
        ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.AddAsMostRecentAsync(newest.Path));
        IList<Repository> latest = ThreadHelper.JoinableTaskFactory.Run(LocalRepositoryHistory.Manager.LoadRecentHistoryAsync);
        latest.Single(repo => repo.Path == other.Path).Anchor = Repository.RepositoryAnchor.AnchoredInTop;
        ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.SaveRecentHistoryAsync(latest));

        if (removeInDialog)
        {
            InvokeMenu(remove.Path, form.removeRecentToolStripMenuItem);
            ListBox anchoredList = FindList(first.Path);
            anchoredList.Items.OfType<RecentRepoInfo>().Single(item => item.Repo.Path == first.Path).Repo.Anchor
                .Should().Be(Repository.RepositoryAnchor.AnchoredInRecent);
        }
        else
        {
            ThreadHelper.JoinableTaskFactory.Run(() => LocalRepositoryHistory.Manager.RemoveRecentAsync(remove.Path));
        }

        Button close = save ? form.Ok : form.FindControl<Button>("Abort")!;
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        IList<Repository> saved = ThreadHelper.JoinableTaskFactory.Run(LocalRepositoryHistory.Manager.LoadRecentHistoryAsync);
        saved.Select(repo => repo.Path).Should().Equal(newest.Path.EnsureTrailingPathSeparator(), first.Path, other.Path);
        saved.Single(repo => repo.Path == other.Path).Anchor.Should().Be(Repository.RepositoryAnchor.AnchoredInTop);
        saved.Single(repo => repo.Path == first.Path).Anchor.Should().Be(
            save ? Repository.RepositoryAnchor.AnchoredInRecent : Repository.RepositoryAnchor.None);
        form.Close();
        return;

        ListBox FindList(string path)
            => new[] { form.TopLB, form.RecentLB }.First(list => list.Items.OfType<RecentRepoInfo>().Any(item => item.Repo.Path == path));

        void InvokeMenu(string path, MenuItem action)
        {
            ListBox list = FindList(path);
            list.SelectedItem = list.Items.OfType<RecentRepoInfo>().Single(item => item.Repo.Path == path);
            Dispatcher.UIThread.RunJobs();
            ListBoxItem item = list.GetVisualDescendants().OfType<ListBoxItem>().Single(container => ReferenceEquals(container.Content, list.SelectedItem));
            Point point = item.TranslatePoint(new Point(10, 8), form)!.Value;
            form.MouseDown(point, MouseButton.Right);
            form.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Click(TopLevel.GetTopLevel(action)!, action, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRecentReposSettings_should_size_the_columns_from_the_checkbox_and_the_spanning_note()
    {
        using AppSettingsTestScope settings = new();
        using FormRecentReposSettings form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        double previewWidth = form.TopLB.Bounds.Width;
        form.TopLB.Bounds.Height.Should().Be(121);
        form.comboMinWidthEdit.Bounds.Left.Should().BeGreaterThanOrEqualTo(form.hideTopRepositoriesFromRecentList.Bounds.Right);

        form.SetRenderScaling(1.5);
        Dispatcher.UIThread.RunJobs();
        form.comboMinWidthNote.Bounds.Width.Should().Be(328 * 1.5);
        form.TopLB.Bounds.Width.Should().BePositive().And.BeLessThan(previewWidth);
        form.RecentLB.Bounds.Width.Should().Be(form.TopLB.Bounds.Width);

        form.SetRenderScaling(1);
        Dispatcher.UIThread.RunJobs();
        form.TopLB.Bounds.Width.Should().Be(previewWidth);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRecentReposSettings_should_keep_selected_preview_rows_when_the_width_changes()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxTopRepositories.Value = 1;
        AppSettings.RecentReposComboMinWidth.Value = 0;
        AppSettings.HideTopRepositoriesFromRecentList.Value = false;
        AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
        string path = Path.GetDirectoryName(settings.WindowPositionPath)!;
        Repository repository = new(path) { Anchor = Repository.RepositoryAnchor.AnchoredInTop };
        ThreadHelper.JoinableTaskFactory.Run(() => RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([repository]));

        using FormRecentReposSettings form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.TopLB.SelectedIndex = 0;
        form.RecentLB.SelectedIndex = 0;
        TextBlock topCaption = GetCaption(form.TopLB);
        TextBlock recentCaption = GetCaption(form.RecentLB);
        topCaption.FontWeight.Should().Be(FontWeight.Bold);
        recentCaption.FontWeight.Should().Be(FontWeight.Normal);
        topCaption.Width.Should().Be(double.NaN);
        recentCaption.Width.Should().Be(double.NaN);

        form.comboMinWidthEdit.Value = 140;
        Dispatcher.UIThread.RunJobs();

        form.TopLB.SelectedItem.Should().BeOfType<RecentRepoInfo>().Which.Repo.Path.Should().Be(path);
        form.RecentLB.SelectedItem.Should().BeOfType<RecentRepoInfo>().Which.Repo.Path.Should().Be(path);
        GetCaption(form.TopLB).Width.Should().Be(140);
        GetCaption(form.RecentLB).Width.Should().Be(140);
        ToolTip.GetTip(GetCaption(form.RecentLB)).Should().Be(path);
        return;

        static TextBlock GetCaption(ListBox list)
            => list.GetVisualDescendants().OfType<ListBoxItem>().Single()
                .GetVisualDescendants().OfType<TextBlock>().Single();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRecentReposSettings_should_ignore_detached_radio_group_transitions()
    {
        using AppSettingsTestScope settings = new();
        ShorteningRecentRepoPathStrategy originalShortening = AppSettings.ShorteningRecentRepoPathStrategy;
        FormRecentReposSettings? first = null;
        FormRecentReposSettings? second = null;
        try
        {
            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.MiddleDots;
            first = new FormRecentReposSettings();

            AppSettings.ShorteningRecentRepoPathStrategy.Value = ShorteningRecentRepoPathStrategy.None;
            Action constructSecondForm = () => second = new FormRecentReposSettings();

            constructSecondForm.Should().NotThrow();
        }
        finally
        {
            first?.Close();
            second?.Close();
            AppSettings.ShorteningRecentRepoPathStrategy.Value = originalShortening;
        }
    }

    [AvaloniaTest]
    public void Working_directory_selector_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        WorkingDirectoryToolStripSplitButton selector = new();

        ((ITranslate)selector).AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormBrowse), "_repositorySearchPlaceholder", "Text", "Search repositories...");
        translation.DidNotReceive().AddTranslationItem(
            nameof(FormBrowse), "tsmiFavouriteRepositories", "Text", Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(FormBrowse), "openToolStripMenuItem", "Text", Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(FormBrowse), "closeToolStripMenuItem", "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormRecentReposSettings_should_preserve_original_translation_keys()
    {
        using AppSettingsTestScope settings = new();
        ITranslation translation = Substitute.For<ITranslation>();
        FormRecentReposSettings form = new();
        try
        {
            form.AddTranslationItems(translation);

            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "$this", "Text", "Recent repositories settings");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "maxRecentRepositories", "Text", "Maximum number of top repositories");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "shorteningGB", "Text", "Shortening strategy");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "anchorToTopReposToolStripMenuItem", "Text", "Anchor to top repositories");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "anchorToRecentReposToolStripMenuItem", "Text", "Anchor to recent repositories");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "removeAnchorToolStripMenuItem", "Text", "Remove anchor");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "removeRecentToolStripMenuItem", "Text", "Remove from recent repositories");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "chdrRepository", "Text", "Header");
            translation.Received(1).AddTranslationItem(
                nameof(FormRecentReposSettings), "chdrRepository1", "Text", "Header");
            translation.DidNotReceive().AddTranslationItem(
                nameof(FormRecentReposSettings), "panel2", "Text", Arg.Any<string>());
            translation.DidNotReceive().AddTranslationItem(
                nameof(FormRecentReposSettings), "panel3", "Text", Arg.Any<string>());
        }
        finally
        {
            form.Close();
        }
    }

    [Test]
    public void HotkeySettingsManager_should_restore_open_and_close_repository_defaults()
    {
        HotkeySettings browse = HotkeySettingsManager.CreateDefaultSettingsCore(scriptsManager: null)
            .Single(settings => settings.Name == FormBrowse.HotkeySettingsName);

        browse.Commands.Should().Contain(command =>
            command.CommandCode == (int)FormBrowse.Command.OpenRepo
            && command.KeyData == (GitExtensions.Shims.WinForms.Keys.Control | GitExtensions.Shims.WinForms.Keys.O));
        browse.Commands.Should().Contain(command =>
            command.CommandCode == (int)FormBrowse.Command.CloseRepository
            && command.KeyData == (GitExtensions.Shims.WinForms.Keys.Control | GitExtensions.Shims.WinForms.Keys.W));
    }

    private static void Initialize(WorkingDirectoryToolStripSplitButton selector)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(string.Empty);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IRepositoryHistoryUIService history = Substitute.For<IRepositoryHistoryUIService>();
        RepositoryHistoryTestHelper.SetSnapshot(history, new RepositoryHistorySnapshot([], []));
        WorkingDirectoryTestSupport.InitializeInputFixture(selector, () => commands, history);
    }

    private static IEnumerable<MenuItem> Flatten(IEnumerable<object?> items)
    {
        foreach (object? item in items)
        {
            if (item is not MenuItem menuItem)
            {
                continue;
            }

            yield return menuItem;
            foreach (MenuItem child in Flatten(menuItem.Items))
            {
                yield return child;
            }
        }
    }

    private static void Click(TopLevel topLevel, Control control, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Point clickPoint = control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
            topLevel) ?? throw new InvalidOperationException("The control position was not available.");
        topLevel.MouseDown(clickPoint, button, modifiers);
        topLevel.MouseUp(clickPoint, button, modifiers);
    }
}
