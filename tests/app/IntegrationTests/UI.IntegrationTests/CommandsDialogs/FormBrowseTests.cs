using System.Runtime.CompilerServices;
using CommonTestUtils;
using GitCommands;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs;
using GitUIPluginInterfaces;

namespace GitExtensions.UITests.CommandsDialogs;

[Apartment(ApartmentState.STA)]
public class FormBrowseTests
{
    // Created once for the fixture
    private ReferenceRepository _referenceRepository = null!;

    // Created once for each test
    private GitUICommands _commands = null!;

    // Track the original setting value
    private bool _originalShowAuthorAvatarColumn;
    private bool _showAvailableDiffTools;

    [OneTimeSetUp]
    public void SetUpFixture()
    {
        // Remember the current settings...
        _originalShowAuthorAvatarColumn = AppSettings.ShowAuthorAvatarColumn;
        _showAvailableDiffTools = AppSettings.ShowAvailableDiffTools;

        // Stop loading custom diff tools
        AppSettings.ShowAvailableDiffTools.Value = false;

        // We don't want avatars during tests, otherwise we will be attempting to download them from gravatar....
        AppSettings.ShowAuthorAvatarColumn.Value = false;
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        AppSettings.ShowAuthorAvatarColumn.Value = _originalShowAuthorAvatarColumn;
        AppSettings.ShowAvailableDiffTools.Value = _showAvailableDiffTools;
    }

    [SetUp]
    public void SetUp()
    {
        _referenceRepository = new ReferenceRepository();

        _commands = new GitUICommands(GlobalServiceContainer.CreateDefaultMockServiceContainer(), _referenceRepository.Module);
    }

    [TearDown]
    public void TearDown()
    {
        _referenceRepository.Dispose();
    }

    [Test]
    public void Filters_should_behave_as_expected()
    {
        _referenceRepository.CreateCommit("Commit1", "Commit1");
        _referenceRepository.CreateBranch("Branch1", _referenceRepository.CommitHash!);
        _referenceRepository.CreateCommit("Commit2", "Commit2");
        _referenceRepository.CreateBranch("Branch2", _referenceRepository.CommitHash!);

        _referenceRepository.CreateCommit("head commit");

        _referenceRepository.CheckoutBranch("Branch1");

        bool reflogEnabled = AppSettings.ShowReflogReferences;
        bool branchFilterEnabled = AppSettings.BranchFilterEnabled;
        bool showCurrentBranchOnly = AppSettings.ShowCurrentBranchOnly;
        bool revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        AppSettings.ShowReflogReferences.Value = false;
        AppSettings.BranchFilterEnabled.Value = false;
        AppSettings.ShowCurrentBranchOnly.Value = false;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;

        RunFormTest(
            form =>
            {
                try
                {
                    // 1. Cycle between "Show all branches" > "Show current branch" > "Show filterd branches"
                    // ------------------------------------------------------------------------------------------------

                    Console.WriteLine("Scenario 1: set 'Show all branches'");
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(4);
                    AppSettings.BranchFilterEnabled.Value.Should().BeFalse();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeFalse();

                    Console.WriteLine("Scenario 1: set 'Show current branch'");
                    form.GetTestAccessor().ToolStripFilters.GetTestAccessor().tsmiShowBranchesCurrent.PerformClick();
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.BranchFilterEnabled.Value.Should().BeFalse();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeTrue();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(2);

                    Console.WriteLine("Scenario 1: set 'Show filtered branches'");
                    form.GetTestAccessor().ToolStripFilters.GetTestAccessor().tsmiShowBranchesFiltered.PerformClick();
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.BranchFilterEnabled.Value.Should().BeTrue();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeFalse();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(4);

                    // 2. Apply a branch filter
                    // ------------------------------------------------------------------------------------------------

                    Console.WriteLine("Scenario 2: apply branch filter 'Branch2'");
                    form.GetTestAccessor().ToolStripFilters.SetBranchFilter("Branch2");
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.BranchFilterEnabled.Value.Should().BeTrue();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeFalse();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(3);

                    Console.WriteLine("Scenario 2: set 'Show current branch'");
                    form.GetTestAccessor().ToolStripFilters.GetTestAccessor().tsmiShowBranchesCurrent.PerformClick();
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.BranchFilterEnabled.Value.Should().BeFalse();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeTrue();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(2);
                    // The filter text is still present
                    form.GetTestAccessor().ToolStripFilters.GetTestAccessor().tscboBranchFilter.Text.Should().Be("Branch2");

                    // 3. Switch to another repo - "Show current branch" must remain, filter text must be erased
                    // ------------------------------------------------------------------------------------------------

                    Console.WriteLine("Scenario 3: switch repo");
                    using ReferenceRepository repository = new();
                    form.SetWorkingDir(repository.Module.WorkingDir);
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.BranchFilterEnabled.Value.Should().BeFalse();
                    AppSettings.ShowCurrentBranchOnly.Value.Should().BeTrue();
                    form.GetTestAccessor().ToolStripFilters.GetTestAccessor().tscboBranchFilter.Text.Should().BeEmpty();
                }
                finally
                {
                    AppSettings.ShowReflogReferences.Value = reflogEnabled;
                    AppSettings.BranchFilterEnabled.Value = branchFilterEnabled;
                    AppSettings.ShowCurrentBranchOnly.Value = showCurrentBranchOnly;
                    AppSettings.RevisionGraphShowArtificialCommits.Value = revisionGraphShowArtificialCommits;
                }
            });
    }

    [Test]
    public void Switching_repo_while_the_grid_is_refreshing_should_reload_the_grid()
    {
        // Regression test for #12792: switching the repository while the revision grid was still loading
        // silently dropped the refresh for the new repository, so the grid kept displaying the revisions of
        // the previous one. This is a latch state, not a race: with a refresh flagged as running at the time
        // of the switch, the refresh was dropped in 100% of the cases, so the flag can be set artificially.
        using ReferenceRepository otherRepository = new();
        ObjectId otherCommit = ObjectId.Parse(otherRepository.CreateCommit("Commit in the repository switched to"));

        RunFormTest(
            form =>
            {
                WaitForRevisionsToBeLoaded(form);

                RevisionGridControl revisionGrid = form.GetTestAccessor().RevisionGrid;
                revisionGrid.GetRevision(otherCommit).Should().BeNull();

                // Pretend that the revisions of the current repository are still being loaded
                revisionGrid.GetTestAccessor().IsRefreshingRevisions = true;

                form.SetWorkingDir(otherRepository.Module.WorkingDir);

                UITest.ProcessUntil(
                    "loading the revisions of the repository switched to",
                    () => revisionGrid.GetTestAccessor().IsDataLoadComplete
                        && !revisionGrid.GetTestAccessor().IsRefreshingRevisions
                        && revisionGrid.GetRevision(otherCommit) is not null,
                    maxMilliseconds: 10_000);

                revisionGrid.GetTestAccessor().IsRefreshingRevisions.Should().BeFalse();
            });
    }

    [Test]
    public void Refreshing_the_grid_while_it_is_refreshing_should_reload_the_grid()
    {
        RunFormTest(
            form =>
            {
                WaitForRevisionsToBeLoaded(form);

                RevisionGridControl revisionGrid = form.GetTestAccessor().RevisionGrid;
                ObjectId newCommit = ObjectId.Parse(_referenceRepository.CreateCommit("Commit created after the grid was loaded"));
                revisionGrid.GetRevision(newCommit).Should().BeNull();

                // Pretend that the revisions are still being loaded - the refresh must supersede that load
                revisionGrid.GetTestAccessor().IsRefreshingRevisions = true;

                form.GetTestAccessor().RefreshRevisions();

                UITest.ProcessUntil(
                    "reloading the revisions",
                    () => revisionGrid.GetTestAccessor().IsDataLoadComplete
                        && !revisionGrid.GetTestAccessor().IsRefreshingRevisions
                        && revisionGrid.GetRevision(newCommit) is not null,
                    maxMilliseconds: 10_000);

                revisionGrid.GetTestAccessor().IsRefreshingRevisions.Should().BeFalse();
            });
    }

    [Test]
    public void Refreshing_the_grid_should_discard_a_superseded_ref_load()
    {
        RunFormTest(async form =>
        {
            WaitForRevisionsToBeLoaded(form);

            RevisionGridControl revisionGrid = form.GetTestAccessor().RevisionGrid;
            IReadOnlyList<IGitRef> oldRefs = _referenceRepository.Module.GetRefs(RefsFilter.NoFilter);
            using ManualResetEventSlim refsRequested = new();
            using ManualResetEventSlim releaseRefs = new();

            try
            {
                revisionGrid.PerformRefreshRevisions(_ =>
                {
                    refsRequested.Set();
                    if (!releaseRefs.Wait(AsyncTestHelper.UnexpectedTimeout))
                    {
                        throw new TimeoutException("Timed out waiting to release the superseded ref load.");
                    }

                    return oldRefs;
                });

                UITest.ProcessUntil("waiting for the first ref load", () => refsRequested.IsSet, maxMilliseconds: 10_000);
                ObjectId newCommit = ObjectId.Parse(_referenceRepository.CreateCommit("Commit while the previous refresh is blocked"));
                form.GetTestAccessor().RefreshRevisions();

                UITest.ProcessUntil(
                    "loading the replacement refresh",
                    () => revisionGrid.GetTestAccessor().IsDataLoadComplete
                        && !revisionGrid.GetTestAccessor().IsRefreshingRevisions
                        && revisionGrid.GetRevision(newCommit) is not null,
                    maxMilliseconds: 10_000);

                releaseRefs.Set();
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

                ((IRevisionGridInfo)revisionGrid).CurrentCheckout.Should().Be(newCommit);
                revisionGrid.GetRevision(newCommit).Should().NotBeNull();
                revisionGrid.GetTestAccessor().IsRefreshingRevisions.Should().BeFalse();
            }
            finally
            {
                releaseRefs.Set();
                await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
            }
        });
    }

    [TestCase("", "file.txt")]
    [TestCase("", "file with spaces.txt")]
    [TestCase("Dir with spaces", "file.txt")]
    [TestCase("Dir with spaces", "file with spaces.txt")]
    public void File_history_should_behave_as_expected(string fileRelativePath, string fileName)
    {
        using ReferenceRepository referenceRepository = new();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);

        string revision1 = referenceRepository.CreateCommitRelative(fileRelativePath, fileName, $"Create '{fileName}' in directory '{fileRelativePath}'");
        string revision2 = referenceRepository.CreateCommitRelative(fileRelativePath, fileName, $"Update '{fileName}' in directory '{fileRelativePath}'");
        string revision3 = referenceRepository.CreateCommitRelative(fileRelativePath, fileName, $"Update '{fileName}' in directory '{fileRelativePath}' again");

        bool useBrowseForFileHistory = AppSettings.UseBrowseForFileHistory;

        AppSettings.UseBrowseForFileHistory.Value = true;

        UITest.RunForm(
            showForm: () => commands.GetTestAccessor().ShowFileHistoryDialog(Path.Combine(fileRelativePath, fileName)),
            (FormBrowse form) =>
            {
                try
                {
                    WaitForRevisionsToBeLoaded(form);

                    form.GetTestAccessor().RevisionGrid.GetRevision(ObjectId.Parse(revision1)).Should().NotBeNull();
                    form.GetTestAccessor().RevisionGrid.GetRevision(ObjectId.Parse(revision2)).Should().NotBeNull();
                    form.GetTestAccessor().RevisionGrid.GetRevision(ObjectId.Parse(revision3)).Should().NotBeNull();

                    return Task.CompletedTask;
                }
                finally
                {
                    AppSettings.UseBrowseForFileHistory.Value = useBrowseForFileHistory;
                }
            });
    }

    [Test]
    public void FileSelection_should_be_restored_after_refresh()
    {
        // create a commit with multiple files changed
        const string fileA = "fileA.txt";
        const string fileB = "fileB.txt";
        const string contentA = nameof(contentA);
        const string contentB = nameof(contentB);

        using ReferenceRepository referenceRepository = new();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);
        referenceRepository.CreateCommit("multiple files",
            $"{contentA}\n{new string('A', 20000)}", fileA,
            $"{contentB}\n{new string('B', 20000)}", fileB);

        const int maxMilliseconds = 3_000;
        RunFormTest(
            async form =>
            {
                FormBrowse.TestAccessor ta = form.GetTestAccessor();
                ((TabControl)ta.DiffTabPage.Parent!).SelectedTab = ta.DiffTabPage;

                RevisionDiffControl.TestAccessor tadiff = ta.RevisionDiffControl.GetTestAccessor();
                FileStatusList fileStatusList = tadiff.DiffFiles;

                WaitForRevisionsToBeLoaded(form);

                IReadOnlyList<GitItemStatus> files = [];
                UITest.ProcessUntil("waiting for files", () => { return (files = fileStatusList.GitItemStatuses).Count == 2; }, maxMilliseconds);
                GitItemStatus fileToSelect = files[1];
                fileStatusList.SelectedGitItems = [fileToSelect];
                await VerifySelectionAsync();
                const int expectedLine = 2;
                tadiff.DiffText.GoToLine(expectedLine);

                // repeat: refresh and check selection
                for (int i = 0; i < 15; ++i)
                {
                    ta.RefreshRevisions();
                    WaitForRevisionsToBeLoaded(form);
                    await VerifySelectionAsync(expectedLine);
                }

                return;

                async Task VerifySelectionAsync(int expectedLine = 1)
                {
                    await Task.Delay(FileStatusList.SelectedIndexChangeThrottleDuration);
                    UITest.ProcessUntil("waiting for selection",
                        () => fileStatusList.SelectedGitItem?.Name == fileB
                                && tadiff.DiffText.GetText().StartsWith(contentB)
                                && tadiff.DiffText.CurrentFileLine == expectedLine,
                        maxMilliseconds);
                }
            },
            commands);
    }

    [Test]
    public void ShowStashes_starting_disabled_should_filter_as_expected()
    {
        using ReferenceRepository referenceRepository = new();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);

        referenceRepository.CreateCommit("Commit1");
        referenceRepository.Stash("Stash1");
        referenceRepository.CreateCommit("Commit2");
        referenceRepository.Stash("Stash2");
        referenceRepository.CreateCommit("Commit3");

        bool showStashes = AppSettings.ShowStashes;
        bool revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;

        AppSettings.ShowStashes.Value = false;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;

        RunFormTest(
            form =>
            {
                try
                {
                    // 1. Check with ShowStashes disabled
                    Console.WriteLine("Scenario 1: set 'Show stashes' to false");
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.ShowStashes.Value.Should().BeFalse();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(4);

                    // 2. Change ShowStashes to enabled
                    Console.WriteLine("Scenario 2: change 'Show stashes' to enabled");
                    form.GetTestAccessor().RevisionGrid.ToggleShowStashes();
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.ShowStashes.Value.Should().BeTrue();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(7);
                }
                finally
                {
                    AppSettings.ShowStashes.Value = showStashes;
                    AppSettings.RevisionGraphShowArtificialCommits.Value = revisionGraphShowArtificialCommits;
                }
            },
            commands);
    }

    [Test]
    public void ShowStashes_starting_enabled_should_filter_as_expected()
    {
        using ReferenceRepository referenceRepository = new();
        GitUICommands commands = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), referenceRepository.Module);

        referenceRepository.CreateCommit("Commit1");
        referenceRepository.Stash("Stash1");
        referenceRepository.CreateCommit("Commit2");
        referenceRepository.Stash("Stash2");
        referenceRepository.CreateCommit("Commit3");

        bool showStashes = AppSettings.ShowStashes;
        bool revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;

        AppSettings.ShowStashes.Value = true;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        RunFormTest(
            form =>
            {
                try
                {
                    // 1. Check with ShowStashes enabled
                    Console.WriteLine("Scenario 1: set 'Show stash' to true");
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.ShowStashes.Value.Should().BeTrue();
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(7);

                    // 2. Change ShowStashes to disabled
                    Console.WriteLine("Scenario 2: change 'Show stash' to disabled");
                    form.GetTestAccessor().RevisionGrid.ToggleShowStashes();
                    WaitForRevisionsToBeLoaded(form);
                    // Assert
                    AppSettings.ShowStashes.Value.Should().BeFalse();
                    // https://github.com/gitextensions/gitextensions/issues/10170
                    // This test occasionaly fails with 3 visible revisions
                    form.GetTestAccessor().RevisionGrid.GetTestAccessor().VisibleRevisionCount.Should().Be(4);
                }
                finally
                {
                    AppSettings.ShowStashes.Value = showStashes;
                    AppSettings.RevisionGraphShowArtificialCommits.Value = revisionGraphShowArtificialCommits;
                }
            },
            commands);
    }

    [Test]
    public void SetWorkingDir_should_retarget_the_existing_commit_data_manager()
    {
        const string messageA = "Head in repository A";
        const string messageB = "Head in repository B";
        using ReferenceRepository other = new();
        ObjectId headA = ObjectId.Parse(_referenceRepository.CreateCommit(messageA));
        ObjectId headB = ObjectId.Parse(other.CreateCommit(messageB));

        RunFormTest(form =>
        {
            ICommitDataManager manager = form.GetTestAccessor().CommitDataManager;
            VerifyHead(manager, headA, messageA);
            (manager.GetCommitData(headA.ToString())?.ObjectId).Should().Be(headA);

            form.SetWorkingDir(other.Module.WorkingDir);
            VerifyHead(manager, headB, messageB);
            manager.GetCommitData(headA.ToString()).Should().BeNull();
            form.SetWorkingDir(_referenceRepository.Module.WorkingDir);
            VerifyHead(manager, headA, messageA);
            (manager.GetCommitData(headA.ToString())?.ObjectId).Should().Be(headA);

            form.SetWorkingDir("");
            manager.GetCommitData("HEAD").Should().BeNull();
        });

        return;

        static void VerifyHead(ICommitDataManager manager, ObjectId expectedId, string expectedMessage)
        {
            CommitData? head = manager.GetCommitData("HEAD");
            head.Should().NotBeNull();
            head.ObjectId.Should().Be(expectedId);
            head.Body.TrimEnd().Should().Be(expectedMessage);
        }
    }

    [Test]
    public void SetWorkingDir_should_reload_commit_info_for_auto_selected_revision_after_repository_switch()
    {
        using (CommitInfoPanelTestSettingsScope.ForBrowseRepositorySwitch())
        {
            using GitModuleTestHelper repoA = new("formBrowseRepoSwitchA");
            using GitModuleTestHelper repoB = new("formBrowseRepoSwitchB");
            CreateCommitWithSubject(repoA, "REPO_A_HEAD subject");
            CreateCommitWithSubject(repoB, "REPO_B_HEAD subject");

            GitUICommands commandsA = new(GlobalServiceContainer.CreateDefaultMockServiceContainer(), repoA.Module);

            RunFormTest(
                async form =>
                {
                    FormBrowse.TestAccessor ta = form.GetTestAccessor();
                    ta.CommitInfoTabControl.SelectedTab = ta.CommitInfoTabPage;

                    WaitForRevisionsToBeLoaded(form);
                    await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
                    WaitForCommitMessageContaining(form, "REPO_A_HEAD");

                    ta.SetWorkingDir(repoB.Module.WorkingDir);
                    WaitForRevisionsToBeLoaded(form);
                    await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
                    WaitForCommitMessageAfterRepositorySwitch(form, "REPO_B_HEAD", "REPO_A_HEAD");
                },
                commandsA);
        }
    }

    [Test]
    public void OnLoad_should_not_run_git_commands_for_the_repository_state_on_the_UI_thread()
    {
        _referenceRepository.CreateCommit("Commit1", "Commit1");
        bool logCaptureCallStacks = AppSettings.LogCaptureCallStacks;
        AppSettings.LogCaptureCallStacks.Value = true;
        CommandLog.Clear();

        try
        {
            RunFormTest(
                async form =>
                {
                    WaitForRevisionsToBeLoaded(form);
                    await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);
                });
        }
        finally
        {
            AppSettings.LogCaptureCallStacks.Value = logCaptureCallStacks;
        }

        CommandLog.Commands.Should().Contain(entry => !entry.IsOnMainThread && entry.Arguments.Contains("log "), "the commands of the form must have been logged");
        CommandLogEntry[] repositoryStateCommandsOnUIThread =
        [
            .. CommandLog.Commands
                .Where(entry => entry.IsOnMainThread)
                .Where(entry => IsRepositoryStateCommand(CommandLogEntry.GetGitArgumentsWithoutConfiguration(entry.Arguments)))
        ];

        // Each of these delays showing the window, they are run in the background
        repositoryStateCommandsOnUIThread.Should().BeEmpty(
            "they were started by:{0}",
            string.Concat(repositoryStateCommandsOnUIThread.Select(entry => $"{Environment.NewLine}{entry.Arguments}{Environment.NewLine}{entry.CallStack}")));

        return;

        static bool IsRepositoryStateCommand(string arguments)
            => arguments is "remote" or "rev-parse --git-common-dir" or "ls-files -z --unmerged"
            || arguments.StartsWith("config list ", StringComparison.Ordinal)
            || arguments.StartsWith("stash list ", StringComparison.Ordinal);
    }

    [Test]
    public void Worktrees_dropdown_should_show_worktrees_added_and_removed_outside_the_app()
    {
        // Regression test for the review of #13461: the dropdown shows the cached worktree list,
        // which is renewed only by a revision refresh. A worktree added or removed from a
        // terminal does not refresh the revisions, so opening the dropdown must refresh the list.
        _referenceRepository.CreateCommit("Commit1", "Commit1");
        string repositoryParent = Path.GetDirectoryName(_referenceRepository.Module.WorkingDir.TrimEnd(Path.DirectorySeparatorChar))!;
        string externalWorktree = Path.Combine(repositoryParent, $"external-worktree-{Guid.NewGuid():N}");

        try
        {
            RunFormTest(
                async form =>
                {
                    WaitForRevisionsToBeLoaded(form);
                    await AsyncTestHelper.JoinPendingOperationsAsync(AsyncTestHelper.UnexpectedTimeout);

                    ToolStripSplitButton worktrees = form.GetTestAccessor().ToolStripWorktrees;
                    worktrees.Visible = true;

                    OpenDropDownAndWaitFor(worktrees, _referenceRepository.Module.WorkingDir, shouldContain: true);
                    ContainsWorktree(worktrees, externalWorktree).Should().BeFalse();
                    worktrees.HideDropDown();

                    _referenceRepository.Module.GitExecutable.GetOutput($@"worktree add --detach ""{externalWorktree}"" HEAD");
                    OpenDropDownAndWaitFor(worktrees, externalWorktree, shouldContain: true);
                    worktrees.HideDropDown();

                    _referenceRepository.Module.GitExecutable.GetOutput($@"worktree remove --force ""{externalWorktree}""");
                    OpenDropDownAndWaitFor(worktrees, externalWorktree, shouldContain: false);
                    worktrees.HideDropDown();
                });
        }
        finally
        {
            if (Directory.Exists(externalWorktree))
            {
                _referenceRepository.Module.GitExecutable.GetOutput($@"worktree remove --force ""{externalWorktree}""");
                Directory.Delete(externalWorktree, recursive: true);
            }
        }

        return;

        static void OpenDropDownAndWaitFor(ToolStripSplitButton worktrees, string path, bool shouldContain)
        {
            worktrees.ShowDropDown();
            UITest.ProcessUntil(
                $"the worktrees dropdown {(shouldContain ? "listing" : "no longer listing")} '{path}'",
                () => worktrees.DropDown.Visible && ContainsWorktree(worktrees, path) == shouldContain,
                maxMilliseconds: 10_000);
        }

        static bool ContainsWorktree(ToolStripSplitButton worktrees, string path)
            => worktrees.DropDownItems
                .OfType<ToolStripMenuItem>()
                .Any(item => item.Tag is string itemPath && string.Equals(
                    Path.GetFullPath(itemPath).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase));
    }

    private static void CreateCommitWithSubject(GitModuleTestHelper helper, string subject)
    {
        helper.Module.GitExecutable.GetOutput($@"commit --allow-empty -m ""{subject}""");
    }

    private static void RunFormTest(Action<FormBrowse> testDriver, GitUICommands commands)
    {
        UITest.RunForm(
            showForm: () => commands.StartBrowseDialog(owner: null).Should().BeTrue(),
            (FormBrowse form) =>
            {
                testDriver(form);
                return Task.CompletedTask;
            });
    }

    private void RunFormTest(Action<FormBrowse> testDriver)
    {
        RunFormTest(
            form =>
            {
                testDriver(form);
                return Task.CompletedTask;
            });
    }

    private void RunFormTest(Func<FormBrowse, Task> testDriverAsync, GitUICommands? commands = null)
    {
        UITest.RunForm(
            showForm: () => (commands ?? _commands).StartBrowseDialog(owner: null).Should().BeTrue(),
            testDriverAsync);
    }

    private static void WaitForRevisionsToBeLoaded(FormBrowse form, [CallerMemberName] string caller = "")
    {
        RevisionGridControl.TestAccessor grid = form.GetTestAccessor().RevisionGrid.GetTestAccessor();
        UITest.ProcessUntil($"{caller} loading revisions", () => grid.IsDataLoadComplete && !grid.IsRefreshingRevisions, maxMilliseconds: 10_000);
    }

    private static void WaitForCommitMessageContaining(FormBrowse form, string subjectFragment, [CallerMemberName] string caller = "")
    {
        GitUI.CommitInfo.CommitInfo.TestAccessor commitInfo = form.GetTestAccessor().RevisionInfo.GetTestAccessor();
        UITest.ProcessUntil(
            $"{caller} commit message contains '{subjectFragment}'",
            () => commitInfo.CommitMessage.Text.Contains(subjectFragment, StringComparison.Ordinal),
            maxMilliseconds: 10_000);
    }

    private static void WaitForCommitMessageAfterRepositorySwitch(FormBrowse form, string expectedSubjectFragment, string staleSubjectFragment)
    {
        GitUI.CommitInfo.CommitInfo.TestAccessor commitInfo = form.GetTestAccessor().RevisionInfo.GetTestAccessor();
        UITest.ProcessUntil(
            "commit message after repository switch",
            () =>
            {
                string text = commitInfo.CommitMessage.Text;
                return text.Contains(expectedSubjectFragment, StringComparison.Ordinal)
                    && !text.Contains(staleSubjectFragment, StringComparison.Ordinal);
            },
            maxMilliseconds: 10_000);
    }
}
