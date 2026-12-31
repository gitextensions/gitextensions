using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.BuildServerIntegration;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FileHistoryTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _detectCopyInAllOnBlame;
    private bool _detectCopyInFileOnBlame;
    private bool _displayAuthorFirst;
    private bool _followRenames;
    private bool _followRenamesExactOnly;
    private bool _fullHistory;
    private bool _ignoreWhitespaceOnBlame;
    private bool _loadBlameOnShow;
    private bool _loadHistoryOnShow;
    private bool _revisionGraphShowArtificialCommits;
    private bool _showAuthor;
    private bool _showAuthorAvatar;
    private bool _showAuthorDate;
    private bool _showAuthorTime;
    private bool _showLineNumbers;
    private bool _showOriginalFilePath;
    private bool _simplifyMerges;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        RepositoryDescriptionProvider repositoryDescriptionProvider = new(gitDirectoryResolver);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(repositoryDescriptionProvider);
        _serviceContainer.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
        _serviceContainer.AddService<ILinkFactory>(new LinkFactory());
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.FileHistoryTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);

        _detectCopyInAllOnBlame = AppSettings.DetectCopyInAllOnBlame;
        _detectCopyInFileOnBlame = AppSettings.DetectCopyInFileOnBlame;
        _displayAuthorFirst = AppSettings.BlameDisplayAuthorFirst;
        _followRenames = AppSettings.FollowRenamesInFileHistory;
        _followRenamesExactOnly = AppSettings.FollowRenamesInFileHistoryExactOnly;
        _fullHistory = AppSettings.FullHistoryInFileHistory;
        _ignoreWhitespaceOnBlame = AppSettings.IgnoreWhitespaceOnBlame;
        _loadBlameOnShow = AppSettings.LoadBlameOnShow;
        _loadHistoryOnShow = AppSettings.LoadFileHistoryOnShow;
        _revisionGraphShowArtificialCommits = AppSettings.RevisionGraphShowArtificialCommits;
        _showAuthor = AppSettings.BlameShowAuthor;
        _showAuthorAvatar = AppSettings.BlameShowAuthorAvatar;
        _showAuthorDate = AppSettings.BlameShowAuthorDate;
        _showAuthorTime = AppSettings.BlameShowAuthorTime;
        _showLineNumbers = AppSettings.BlameShowLineNumbers;
        _showOriginalFilePath = AppSettings.BlameShowOriginalFilePath;
        _simplifyMerges = AppSettings.SimplifyMergesInFileHistory;

        AppSettings.FollowRenamesInFileHistory.Value = true;
        AppSettings.LoadBlameOnShow.Value = true;
        AppSettings.LoadFileHistoryOnShow.Value = true;
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.DetectCopyInAllOnBlame.Value = _detectCopyInAllOnBlame;
        AppSettings.DetectCopyInFileOnBlame.Value = _detectCopyInFileOnBlame;
        AppSettings.BlameDisplayAuthorFirst.Value = _displayAuthorFirst;
        AppSettings.FollowRenamesInFileHistory.Value = _followRenames;
        AppSettings.FollowRenamesInFileHistoryExactOnly.Value = _followRenamesExactOnly;
        AppSettings.FullHistoryInFileHistory.Value = _fullHistory;
        AppSettings.IgnoreWhitespaceOnBlame.Value = _ignoreWhitespaceOnBlame;
        AppSettings.LoadBlameOnShow.Value = _loadBlameOnShow;
        AppSettings.LoadFileHistoryOnShow.Value = _loadHistoryOnShow;
        AppSettings.RevisionGraphShowArtificialCommits.Value = _revisionGraphShowArtificialCommits;
        AppSettings.BlameShowAuthor.Value = _showAuthor;
        AppSettings.BlameShowAuthorAvatar.Value = _showAuthorAvatar;
        AppSettings.BlameShowAuthorDate.Value = _showAuthorDate;
        AppSettings.BlameShowAuthorTime.Value = _showAuthorTime;
        AppSettings.BlameShowLineNumbers.Value = _showLineNumbers;
        AppSettings.BlameShowOriginalFilePath.Value = _showOriginalFilePath;
        AppSettings.SimplifyMergesInFileHistory.Value = _simplifyMerges;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public async Task GitBlameParser_and_the_tracked_diff_should_agree_on_the_parent_line()
    {
        using GitModuleTestHelper repository = new(nameof(FileHistoryTests));
        GitModule module = repository.Module;
        const string name = "lines.txt";
        repository.CreateRepoFile(name, "first\nsecond\nthird\n");
        module.GitExecutable.RunCommand("add -- lines.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m original").Should().BeTrue();
        GitRevision parent = new(module.GetCurrentCheckout());
        repository.CreateRepoFile(name, "first\nupdated\ninserted\nthird\n");
        module.GitExecutable.RunCommand("commit --quiet -am inserted").Should().BeTrue();
        GitRevision child = new(module.GetCurrentCheckout()) { ParentIds = [parent.ObjectId] };
        GitBlameParser parser = new(() => module);
        parser.GetOriginalLineInPreviousCommit(parent, name, 3).Should().Be(3);
        parser.GetOriginalLineInPreviousCommit(child, name, 4).Should().Be(3);

        StringBuilder diff = new();
        FileStatusItem item = new(parent, child, new GitItemStatus(name) { IsTracked = true, IsChanged = true });
        await DiffProvider.AppendDiffsAsync(diff, [item], module, contextLines: 0);
        diff.ToString().Should().Contain("@@ -2 +2,2 @@").And.Contain("+inserted");
    }

    [AvaloniaTest]
    public void PatchFile_should_recognize_an_applied_patch_only_after_the_file_disappears()
    {
        PatchFile patch = new();
        patch.Status.Should().BeEmpty();
        patch.FullName = Path.Combine(_workingDirectory, "unapplied.patch");
        File.WriteAllText(patch.FullName, "patch");
        patch.Status.Should().BeEmpty();
        File.Delete(patch.FullName);
        patch.Status.Should().Be("Applied");
        patch.IsSkipped = true;
        patch.Status.Should().Be("Skipped");
    }

    [AvaloniaTest]
    public void File_history_should_resolve_the_native_case_of_an_existing_path()
    {
        const string name = "History Document MixedCase.txt";
        string original = Path.Combine(_workingDirectory, name);
        File.WriteAllText(original, "tracked file");
        string path = Path.Combine(_workingDirectory, name.ToLowerInvariant());
        FormFileHistoryController controller = new();
        if (OperatingSystem.IsWindows())
        {
            controller.TryGetExactPath(path, out string? resolved).Should().BeTrue();
            Path.GetFileName(resolved).Should().Be(name);
            File.ReadAllText(resolved!).Should().Be("tracked file");
        }
        else
        {
            controller.TryGetExactPath(original, out string? exact).Should().BeTrue();
            exact.Should().Be(original);
            if (!File.Exists(path))
            {
                controller.TryGetExactPath(path, out string? missing).Should().BeFalse();
                missing.Should().BeNull();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("filehistory", false, true)]
    [TestCase("filehistory", true, true)]
    [TestCase("blamehistory", false, true)]
    [TestCase("blamehistory", true, true)]
    [TestCase("filehistory", false, false)]
    [TestCase("filehistory", true, false)]
    [TestCase("blamehistory", false, false)]
    [TestCase("blamehistory", true, false)]
    public void File_history_command_should_report_a_missing_repository_before_opening_a_window(string command, bool useBrowse, bool emptyDirectory)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseBrowseForFileHistory.Value = useBrowse;
        using TranslationTestScope translation = new("");
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), emptyDirectory ? string.Empty : _workingDirectory);
        string.IsNullOrEmpty(module.WorkingDir).Should().Be(emptyDirectory);
        module.IsValidGitWorkingDir().Should().BeFalse();
        GitUICommands commands = new(_serviceContainer, module);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new AssertionException("The shim message host is required for the real command error route.");
        object? originalHost = host.GetValue(null);
        List<Window> windows = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => windows.Add(window));
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;

            commands.RunCommand(["GitExtensions.Avalonia", command, "tracked.txt"]).Should().BeTrue();

            messages.ReceivedWithAnyArgs(1).Show(default, default, default, default, default, default);
            messages.ReceivedCalls().Single().GetArguments()[1].Should().Be("The current directory is not a valid git repository.");
            windows.Should().BeEmpty();
        }
        finally
        {
            try
            {
                foreach (Window window in windows)
                {
                    window.Close();
                }

                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                host.SetValue(null, originalHost);
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task File_history_command_should_route_a_submodule_directory_to_the_superproject(bool useBrowse)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseBrowseForFileHistory.Value = useBrowse;
        AppSettings.LoadFileHistoryOnShow.Value = false;
        AppSettings.LoadBlameOnShow.Value = false;
        using GitModuleTestHelper sourceRepository = new("history-source");
        using GitModuleTestHelper superproject = new("history-superproject");
        sourceRepository.Module.GitExecutable.RunCommand("commit --allow-empty -m submodule").Should().BeTrue();
        superproject.Module.GitExecutable.RunCommand(
            $"-c protocol.file.allow=always submodule add {sourceRepository.Module.WorkingDir.RemoveTrailingPathSeparator().Quote()} nested")
            .Should().BeTrue();
        superproject.Module.GitExecutable.RunCommand("commit -m superproject").Should().BeTrue();

        IGitModule submodule = superproject.Module.GetSubmodule("nested");
        GitUICommands commands = new(_serviceContainer, submodule);
        List<Window> openedWindows = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => openedWindows.Add(window));
        try
        {
            commands.RunCommand(["GitExtensions.Avalonia", "filehistory", string.Empty]).Should().BeFalse();
            openedWindows.Should().BeEmpty();
            commands.Module.Should().BeSameAs(submodule);

            commands.RunCommand(["GitExtensions.Avalonia", "filehistory", submodule.WorkingDir]).Should().BeTrue();

            commands.Module.WorkingDir.Should().Be(superproject.Module.WorkingDir);
            openedWindows.Should().ContainSingle().Which.Should().BeOfType(useBrowse ? typeof(FormBrowse) : typeof(FormFileHistory));
        }
        finally
        {
            foreach (Window window in openedWindows)
            {
                window.Close();
            }

            Dispatcher.UIThread.RunJobs();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task File_history_command_should_preserve_the_Git_name_for_a_deleted_file(bool useBrowse)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseBrowseForFileHistory.Value = useBrowse;
        AppSettings.LoadFileHistoryOnShow.Value = true;
        AppSettings.LoadBlameOnShow.Value = false;
        using GitModuleTestHelper repository = new("HistoryWorkbench");
        GitModule module = repository.Module;
        const string relativePath = "Sources/Old Name.txt";
        string nativePath = relativePath.ToNativePath();
        string fullPath = Path.Combine(module.WorkingDir, nativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "Original contents");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", relativePath.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m original").Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("rm") { "--", relativePath.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m deleted").Should().BeTrue();

        FormFileHistoryController pathController = new();
        pathController.TryGetExactPath(module.WorkingDir, out string? exactWorktree).Should().BeTrue();
        Directory.Exists(exactWorktree).Should().BeTrue();
        pathController.TryGetExactPath(fullPath, out _).Should().BeFalse();

        string requestedRoot = OperatingSystem.IsWindows() ? module.WorkingDir.ToUpperInvariant() : module.WorkingDir;
        GitUICommands commands = new(_serviceContainer, module);
        List<Window> windows = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => windows.Add(window));
        try
        {
            commands.RunCommand(["GitExtensions.Avalonia", "filehistory", Path.Combine(requestedRoot, nativePath)]).Should().BeTrue();

            Window window = windows.Should().ContainSingle().Which;
            window.Should().BeOfType(useBrowse ? typeof(FormBrowse) : typeof(FormFileHistory));
            RevisionGridControl grid = window.FindControl<RevisionGridControl>("RevisionGrid")!;
            grid.CurrentFilter.PathFilter.Should().Be(relativePath.Quote());
        }
        finally
        {
            foreach (Window window in windows)
            {
                window.Close();
            }

            Dispatcher.UIThread.RunJobs();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        }
    }

    [AvaloniaTest]
    public void ShowModelessForm_should_respect_the_original_pre_event_cancellation()
    {
        using GitModuleTestHelper repository = new("modeless-cancel");
        IGitUICommands commands = new GitUICommands(_serviceContainer, repository.Module);
        using FormCreateBranch owner = new();
        bool preEventInvoked = false;

        commands.ShowModelessForm(
            owner,
            requiresValidWorkingDir: true,
            (_, args) =>
            {
                preEventInvoked = true;
                args.OwnerForm.Should().BeSameAs(owner);
                args.Cancel = true;
            },
            (_, _) => Assert.Fail("A canceled form must not raise its post event."),
            () => throw new AssertionException("A canceled form must not call its factory."));

        preEventInvoked.Should().BeTrue();
    }

    [AvaloniaTest]
    public void ShowModelessForm_should_report_success_once_at_close()
    {
        using GitModuleTestHelper repository = new("modeless-close");
        IGitUICommands commands = new GitUICommands(_serviceContainer, repository.Module);
        using FormCreateBranch owner = new();
        Window window = new() { ShowInTaskbar = false };
        List<GitUIPostActionEventArgs> postEvents = [];
        try
        {
            owner.Show();
            commands.ShowModelessForm(
                owner,
                requiresValidWorkingDir: true,
                preEvent: null,
                (_, args) => postEvents.Add(args),
                () => new ModelessForm(window));

            window.IsVisible.Should().BeTrue();
            window.ShowInTaskbar.Should().BeTrue();
            window.Owner.Should().BeNull();
            postEvents.Should().BeEmpty();

            window.Closing += CancelClose;
            window.Close();
            window.IsVisible.Should().BeTrue();
            postEvents.Should().BeEmpty();
            window.Closing -= CancelClose;

            window.Close();
            GitUIPostActionEventArgs completed = postEvents.Should().ContainSingle().Which;
            completed.OwnerForm.Should().BeSameAs(owner);
            completed.GitUICommands.Should().BeSameAs(commands);
            completed.ActionDone.Should().BeTrue();
        }
        finally
        {
            window.Closing -= CancelClose;
            if (window.IsVisible)
            {
                window.Close();
            }

            if (owner.IsVisible)
            {
                owner.Close();
            }
        }

        static void CancelClose(object? sender, WindowClosingEventArgs e) => e.Cancel = true;
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_open_a_selected_revision_in_an_independent_window()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        using FormFileHistory history = new(new GitUICommands(_serviceContainer, module), "tracked.txt");
        FormCommitDiff? diff = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormCommitDiff>((window, _) => diff = window);
        try
        {
            history.Show();
            RevisionGridControl grid = history.FindControl<RevisionGridControl>("RevisionGrid")!;
            await WaitUntilAsync(() => grid.SelectedRevision is not null);

            grid.ViewSelectedRevisions();

            diff.Should().NotBeNull();
            diff!.ShowInTaskbar.Should().BeTrue();
            diff.Owner.Should().BeNull();
            history.Close();
            diff.IsVisible.Should().BeTrue();
        }
        finally
        {
            diff?.Close();
            if (history.IsVisible)
            {
                history.Close();
            }

            Dispatcher.UIThread.RunJobs();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        }
    }

    [AvaloniaTest]
    public async Task Standalone_blame_should_navigate_attributed_lines_and_reopen_the_requested_revision()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        GitModule module = CreateRepositoryWithFileHistory();
        IGitUICommands commands = CreateCommands(module);
        GitRevision latest = module.GetRevision(module.GetCurrentCheckout());
        GitRevision earlier = module.GetRevision(module.RevParse("HEAD~2"));
        using InitializedTestForm owner = new() { Width = 400, Height = 300 };
        owner.Show();
        try
        {
            using (FormBlame form = new(commands, "tracked.txt", latest, initialLine: 2) { Width = 930, Height = 650 })
            {
                form.Show(owner);
                try
                {
                    BlameControl blame = form.FindControl<BlameControl>("blameControl1")!;
                    GitUI.CommitInfo.CommitInfo commit = blame.FindControl<GitUI.CommitInfo.CommitInfo>("CommitInfo")!;
                    await WaitUntilAsync(() => blame.BlameFile.GetText().Contains("second line", StringComparison.Ordinal)
                        && commit.Revision?.ObjectId == latest.ObjectId);
                    form.Title.Should().Be("Blame (tracked.txt)");
                    blame.BlameFile.CurrentFileLine.Should().Be(2);
                    ClickLine(2);
                    blame.BlameFile.TextEditor.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
                    form.PressKey(Key.Up, PhysicalKey.ArrowUp);
                    blame.BlameFile.CurrentFileLine.Should().Be(1);
                    commit.Revision?.ObjectId.Should().Be(latest.ObjectId);
                    ClickLine(1);
                    await WaitUntilAsync(() => commit.Revision?.ObjectId == earlier.ObjectId);
                    blame.BlameAuthor.CurrentFileLine.Should().Be(1);

                    ClickLine(2);
                    await WaitUntilAsync(() => commit.Revision?.ObjectId == latest.ObjectId);
                    blame.BlameFile.CurrentFileLine.Should().Be(2);
                    blame.BlameAuthor.GetText().Should().Contain("Avalonia Test");
                    form.PressKey(Key.Escape, PhysicalKey.Escape);
                    form.IsVisible.Should().BeFalse();
                    owner.IsVisible.Should().BeTrue();

                    void ClickLine(int line)
                    {
                        form.UpdateLayout();
                        TextView text = blame.BlameFile.TextEditor.TextArea.TextView;
                        Point linePosition = text.GetVisualPosition(new TextViewPosition(line, 2), VisualYPosition.LineMiddle);
                        Point hit = text.TranslatePoint(linePosition - text.ScrollOffset, form)!.Value;
                        form.MouseDown(hit, MouseButton.Left);
                        form.MouseUp(hit, MouseButton.Left);
                    }
                }
                finally
                {
                    form.Close();
                }
            }

            using FormBlame reopened = new(commands, "tracked.txt", earlier);
            reopened.Show(owner);
            try
            {
                BlameControl blame = reopened.FindControl<BlameControl>("blameControl1")!;
                GitUI.CommitInfo.CommitInfo commit = blame.FindControl<GitUI.CommitInfo.CommitInfo>("CommitInfo")!;
                await WaitUntilAsync(() => commit.Revision?.ObjectId == earlier.ObjectId
                    && blame.BlameFile.GetText().Contains("initial line", StringComparison.Ordinal));
                blame.BlameFile.GetText().Should().NotContain("second line");
                blame.BlameFile.CurrentFileLine.Should().Be(1);
                reopened.Owner.Should().BeSameAs(owner);
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task Standalone_blame_should_cancel_a_pending_load_when_the_user_closes_the_window()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using ManualResetEventSlim release = new();
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GitRevision revision = new(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetEffectiveSettings().Returns(AppSettings.SettingsContainer);
        module.Blame("tracked.txt", revision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                CancellationToken token = call.Arg<CancellationToken>();
                using CancellationTokenRegistration stop = token.Register(release.Set);
                started.TrySetResult(token);
                try
                {
                    release.Wait(timeout.Token);
                    token.ThrowIfCancellationRequested();
                    return new GitBlame([]);
                }
                finally
                {
                    finished.TrySetResult();
                }
            });
        Button opener = new() { Content = "Blame" };
        using InitializedTestForm owner = new() { Content = opener };
        FormBlame? opened = null;
        opener.Click += (_, _) =>
        {
            opened = new FormBlame(CreateCommands(module), "tracked.txt", revision);
            opened.Show(owner);
        };
        owner.Show();
        try
        {
            owner.ClickControl(opener);
            using FormBlame form = opened!;
            BlameControl surface = form.FindControl<BlameControl>("blameControl1")!;
            CancellationToken request = await started.Task.WaitAsync(timeout.Token);
            form.Owner.Should().BeSameAs(owner);
            form.PressKey(Key.Escape, PhysicalKey.Escape);
            form.IsVisible.Should().BeFalse();
            owner.IsVisible.Should().BeTrue();
            ((IDisposable)form).Dispose();
            await finished.Task.WaitAsync(timeout.Token);
            request.IsCancellationRequested.Should().BeTrue();
            surface.BlameFile.GetText().Should().BeEmpty();
        }
        finally
        {
            release.Set();
            opened?.Close();
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task Log_input_should_follow_revisions_and_files_and_restore_the_authored_defaults_on_reopen()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.RevisionGraphShowArtificialCommits.Value = false;
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        GitModule module = CreateRepositoryWithFileHistory();
        ObjectId other = module.RevParse("HEAD~1");
        ObjectId first = module.RevParse("HEAD~2");
        File.AppendAllText(Path.Combine(_workingDirectory, "other.txt"), "other update\n");
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "tracked update\n");
        module.GitExecutable.RunCommand("commit --quiet -am both").Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        IGitUICommands commands = CreateCommands(module);
        Button opener = new() { Content = "Compare revisions" };
        using InitializedTestForm owner = new() { Width = 400, Height = 300, Content = opener };
        FormLog? activeLog = null;
        opener.Click += (_, _) =>
        {
            activeLog = new FormLog(commands);
            activeLog.Show(owner);
        };
        owner.Show();
        try
        {
            owner.ClickControl(opener);
            using (FormLog form = activeLog!)
            {
                try
                {
                    DialogTestSupport.LogAccessor controls = form.GetTestAccessor();
                    await WaitUntilAsync(() => controls.RevisionGrid.SelectedRevision?.ObjectId == head);
                    await SelectFileAsync("tracked.txt", "+tracked update");
                    form.PressKey(Key.Up, PhysicalKey.ArrowUp);
                    await WaitUntilAsync(() => controls.DiffFiles.SelectedItem?.Item.Name == "other.txt"
                        && controls.DiffViewer.GetText().Contains("+other update", StringComparison.Ordinal));
                    ListBox revisions = controls.RevisionGrid._gridView;
                    GitRevision target = revisions.Items.OfType<GitRevision>().Single(revision => revision.ObjectId == other);
                    form.UpdateLayout();
                    await ClickRevisionAsync(other, target);
                    await SelectFileAsync("other.txt", "other");
                    await ClickRevisionAsync(other, target);
                    form.PressKey(Key.Down, PhysicalKey.ArrowDown);
                    await WaitUntilAsync(() => controls.RevisionGrid.SelectedRevision?.ObjectId == first);
                    for (int i = 0; i < 16 && !controls.DiffFiles.IsKeyboardFocusWithin; i++)
                    {
                        form.PressKey(Key.Tab, PhysicalKey.Tab);
                    }

                    controls.DiffFiles.IsKeyboardFocusWithin.Should().BeTrue();
                    await SelectFileAsync("tracked.txt", "initial line");
                    for (int i = 0; i < 16 && !controls.DiffViewer.TextEditor.TextArea.IsKeyboardFocusWithin; i++)
                    {
                        form.PressKey(Key.Tab, PhysicalKey.Tab);
                    }

                    controls.DiffViewer.TextEditor.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
                    Grid root = (Grid)form.Content!;
                    GridSplitter splitter = root.Children.OfType<GridSplitter>().Single();
                    Point start = splitter.TranslatePoint(new Rect(splitter.Bounds.Size).Center, form)!.Value;
                    Point end = start + new Vector(0, 32);
                    form.MouseDown(start, MouseButton.Left);
                    form.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    form.MouseUp(end, MouseButton.Left);
                    root.RowDefinitions[0].Height.Should().Be(new GridLength(237));
                    form.PressKey(Key.Escape, PhysicalKey.Escape);
                    form.IsVisible.Should().BeFalse();
                    owner.IsVisible.Should().BeTrue();

                    async Task ClickRevisionAsync(ObjectId expected, GitRevision revision)
                    {
                        await WaitUntilAsync(() => revisions.ContainerFromItem(revision) is { IsEffectivelyVisible: true });
                        Control row = revisions.ContainerFromItem(revision)!;
                        using IDisposable? frame = form.CaptureRenderedFrame();
                        form.ClickControl(row);
                        await WaitUntilAsync(() => controls.RevisionGrid.SelectedRevision?.ObjectId == expected);
                    }

                    async Task SelectFileAsync(string path, string effect)
                    {
                        Point hit = default;
                        await WaitUntilAsync(() =>
                        {
                            using IDisposable? frame = form.CaptureRenderedFrame();
                            Control? row = FindFile();
                            return row is not null
                                && row.TranslatePoint(new Point(12, row.Bounds.Height / 2), form) is Point point
                                && form.InputHitTest(hit = point) is Visual input
                                && (ReferenceEquals(row, input) || row.IsVisualAncestorOf(input));
                        });
                        form.MouseDown(hit, MouseButton.Left);
                        form.MouseUp(hit, MouseButton.Left);
                        controls.DiffFiles.SelectedItem?.Item.Name.Should().Be(path);
                        await WaitUntilAsync(() => controls.DiffFiles.SelectedItem?.Item.Name == path
                            && controls.DiffViewer.GetText().Contains(effect, StringComparison.Ordinal),
                            () => $"the preview for '{path}' should contain '{effect}', actual: {controls.DiffViewer.GetText()}");

                        Control? FindFile() => controls.DiffFiles.GetTestAccessor().FileStatusListView.GetVisualDescendants()
                            .OfType<Control>().FirstOrDefault(row => row is ListBoxItem or TreeViewItem
                                && ((row.DataContext is FileStatusItem file && file.Item.Name == path)
                                    || (row.DataContext is DiffTreeNode node && node.Item?.Item.Name == path)));
                    }
                }
                finally
                {
                    form.Close();
                }
            }

            owner.ClickControl(opener);
            using FormLog reopened = activeLog!;
            try
            {
                DialogTestSupport.LogAccessor controls = reopened.GetTestAccessor();
                await WaitUntilAsync(() => controls.RevisionGrid.SelectedRevision?.ObjectId == head
                    && controls.DiffViewer.GetText().Contains("+other update", StringComparison.Ordinal));
                ((Grid)reopened.Content!).RowDefinitions[0].Height.Should().Be(new GridLength(205));
                ((Grid)controls.DiffFiles.Parent!).ColumnDefinitions[0].Width.Should().Be(new GridLength(188));
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FormFileHistory_should_keep_the_original_splitter_and_toolbar_separator()
    {
        using FormFileHistory form = new();
        Grid split = form.FindControl<Grid>("splitContainer1")!;
        split.Should().NotBeNull();
        split.Children.Should().Contain(form.FindControl<RevisionGridControl>("RevisionGrid")!);
        split.Children.Should().Contain(form.FindControl<TabControl>("tabControl1")!);

        Control separator = form.FindControl<Control>("toolStripSeparator3")!;
        separator.Should().NotBeNull();
        StackPanel toolbar = (StackPanel)separator.Parent!;
        int index = toolbar.Children.IndexOf(separator);
        toolbar.Children[index - 1].Name.Should().Be("ToolStripFilters");
        toolbar.Children[index + 1].Name.Should().Be("toolStripSplitLoad");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Blame_splitters_should_save_under_the_original_form_keys_and_restore_on_reopen(bool fileHistory)
    {
        using AppSettingsTestScope settingsScope = new();
        AppSettings.LoadFileHistoryOnShow.Value = false;
        AppSettings.LoadBlameOnShow.Value = false;
        IGitUICommands commands = CreateCommands(CreateRepositoryWithFileHistory());
        string formName = fileHistory ? nameof(FormFileHistory) : nameof(FormBlame);
        string blameName = fileHistory ? "Blame" : "blameControl1";
        AppSettingsPath settings = new(formName);
        const int commitHeight = 112;
        const int authorWidth = 144;

        using (GitModuleForm form = CreateForm())
        {
            try
            {
                form.Show();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                BlameControl blame = form.FindControl<BlameControl>(blameName)!;
                DragSplitter(form, blame.FindControl<Grid>("splitContainer1")!, columns: false, commitHeight);
                DragSplitter(form, blame.FindControl<Grid>("splitContainer2")!, columns: true, authorWidth);
            }
            finally
            {
                form.Close();
            }
        }

        settings.GetInt($"{formName}.{blameName}.splitContainer1_Distance").Should().Be(commitHeight);
        settings.GetInt($"{formName}.{blameName}.splitContainer2_Distance").Should().Be(authorWidth);

        using GitModuleForm restored = CreateForm();
        try
        {
            restored.Show();
            Dispatcher.UIThread.RunJobs();
            restored.UpdateLayout();
            BlameControl blame = restored.FindControl<BlameControl>(blameName)!;
            blame.FindControl<Grid>("splitContainer1")!.RowDefinitions[0].Height.Should().Be(new GridLength(commitHeight));
            blame.FindControl<Grid>("splitContainer2")!.ColumnDefinitions[0].Width.Should().Be(new GridLength(authorWidth));
        }
        finally
        {
            restored.Close();
        }

        return;

        GitModuleForm CreateForm() => fileHistory
            ? new FormFileHistory(commands, "tracked.txt", showBlame: true)
            : new FormBlame(commands, "tracked.txt", revision: null);

        static void DragSplitter(Window form, Grid grid, bool columns, double distance)
        {
            GridSplitter handle = grid.Children.OfType<GridSplitter>().Single();
            Avalonia.Point start = handle.TranslatePoint(new Avalonia.Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), form)!.Value;
            double current = columns ? grid.ColumnDefinitions[0].ActualWidth : grid.RowDefinitions[0].ActualHeight;
            Avalonia.Vector delta = columns ? new Avalonia.Vector(distance - current, 0) : new Avalonia.Vector(0, distance - current);
            form.MouseMove(start);
            form.MouseDown(start, MouseButton.Left);
            form.MouseMove(start + delta, RawInputModifiers.LeftMouseButton);
            form.UpdateLayout();
            form.MouseUp(start + delta, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormFileHistory_should_only_offer_a_blame_tab_for_files(bool repositoryPath)
    {
        GitModule module = CreateRepositoryWithFileHistory();
        string fileName = "tracked.txt";
        if (repositoryPath)
        {
            fileName = "nested-repository";
            string nestedPath = Path.Combine(_workingDirectory, fileName);
            Directory.CreateDirectory(nestedPath);
            GitModule nestedModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), nestedPath);
            nestedModule.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        }

        using FormFileHistory form = new(CreateCommands(module), fileName, showBlame: true);
        try
        {
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem blame = form.FindControl<TabItem>("BlameTab")!;
            TabItem diff = form.FindControl<TabItem>("DiffTab")!;
            if (repositoryPath)
            {
                tabs.Items.Should().NotContain(blame, "the original removes Blame for a submodule path");
                tabs.SelectedItem.Should().BeSameAs(diff);
            }
            else
            {
                tabs.Items.Should().Contain(blame);
                tabs.SelectedItem.Should().BeSameAs(blame);
            }

            form.FindControl<Control>("toolStripBlameOptions")!.IsVisible.Should().Be(!repositoryPath);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormFileHistory_should_construct()
    {
        FormFileHistory form = new();

        form.FindControl<RevisionGridControl>("RevisionGrid").Should().NotBeNull();
        form.FindControl<TabControl>("tabControl1").Should().NotBeNull();
        form.FindControl<GitUI.UserControls.FilterToolBar>("ToolStripFilters").Should().NotBeNull();
        form.FindControl<GitUI.UserControls.CommitDiff>("CommitDiff").Should().NotBeNull();
        form.FindControl<FileViewer>("Diff").Should().NotBeNull();
        form.FindControl<FileViewer>("View").Should().NotBeNull();
        form.FindControl<GitUI.Blame.BlameControl>("Blame").Should().NotBeNull();
        form.FindControl<MenuItem>("manipulateCommitToolStripMenuItem").Should().NotBeNull();
        form.FindControl<MenuItem>("revertCommitToolStripMenuItem").Should().NotBeNull();
        form.FindControl<MenuItem>("cherryPickThisCommitToolStripMenuItem").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormFileHistory_load_split_should_keep_both_hit_areas_inside_the_toolbar_item()
    {
        FormFileHistory form = new() { Width = 1200, Height = 700 };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            IconSplitButton load = form.FindControl<IconSplitButton>("toolStripSplitLoad")!;
            load.UseNativeToolStripLayout.Should().BeTrue();
            load.Bounds.Width.Should().Be(32);
            Button[] parts = load.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Name is "PART_PrimaryButton" or "PART_SecondaryButton").ToArray();
            parts.Should().HaveCount(2);
            foreach (Button part in parts)
            {
                Rect bounds = new(part.TranslatePoint(default, load)!.Value, part.Bounds.Size);
                bounds.Should().Be(part.Name == "PART_PrimaryButton" ? load.ButtonBounds : load.DropDownButtonBounds);
            }

            MenuFlyout menu = (MenuFlyout)load.Flyout!;
            menu.ShowAt(load);
            Dispatcher.UIThread.RunJobs();
            MenuItem option = menu.Items.OfType<MenuItem>().First();
            option.GetVisualAncestors().OfType<NativeFilterToolStripDropDownPanel>().Should().ContainSingle();
            menu.Hide();
        }
        finally
        {
            form.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [TestCase("ShowFullHistory")]
    [TestCase("toolStripBlameOptions")]
    public void FormFileHistory_icon_dropdowns_should_retain_source_owner_paint_and_image_bounds_with_actual_popup_hover(string fieldName)
    {
        FormFileHistory form = new() { Width = 1200, Height = 700 };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            IconDropDownButton button = form.FindControl<IconDropDownButton>(fieldName)
                ?? throw new AssertionException($"The original {fieldName} owner is missing.");
            NativeToolStripDropDownButtonTests.AssertSourceConsumer(form, button);
        }
        finally
        {
            form.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [Category("P8_6i")]
    public void Filter_toolbar_should_defer_revision_shortcut_tooltips_and_keep_toolstrip_combo_margins()
    {
        GitUI.UserControls.FilterToolBar toolbar = new();
        GitUI.UserControls.FilterToolBar.TestAccessor controls = toolbar.GetTestAccessor();

        ToolTip.GetTip(controls.tsbShowReflog).Should().BeNull();
        ToolTip.GetTip(controls.tsmiShowOnlyFirstParent).Should().BeNull();
        controls.tscboBranchFilter.Margin.Should().Be(new Avalonia.Thickness(1, 0, 1, 0));
        controls.tstxtRevisionFilter.Margin.Should().Be(new Avalonia.Thickness(1, 0, 1, 0));
    }

    [AvaloniaTest]
    public void FormFileHistory_should_expose_and_execute_the_original_git_command_log_toolbar_command()
    {
        GetOpenCommandLog()?.Close();
        Dispatcher.UIThread.RunJobs();
        FormFileHistory form = new();
        Button commandLogButton = form.FindControl<Button>("gitcommandLogToolStripMenuItem")
            ?? throw new AssertionException("The Git command log toolbar button was not created.");

        ToolTip.GetTip(commandLogButton).Should().Be("Git command log");
        commandLogButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        FormGitCommandLog commandLog = GetOpenCommandLog()
            ?? throw new AssertionException("The toolbar command did not open the Git command log.");
        commandLog.IsVisible.Should().BeTrue();

        commandLog.Close();
        form.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FormFileHistory_should_use_existing_translation_keys_once()
    {
        FormFileHistory form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "$this", "Text", "File History");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "openWithDifftoolToolStripMenuItem", "Text", "Open with difftool");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "diffToolRemoteLocalStripMenuItem", "Text", "Difftool selected < - > local");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "saveAsToolStripMenuItem", "Text", "Save as");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "followFileHistoryToolStripMenuItem", "Text", "Detect and follow renames");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "showAuthorAvatarToolStripMenuItem", "Text", "Show author avatar");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "showFullHistoryToolStripMenuItem", "Text", "Show full history");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "manipulateCommitToolStripMenuItem", "Text", "Manipulate commit");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "revertCommitToolStripMenuItem", "Text", "Revert commit");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "cherryPickThisCommitToolStripMenuItem", "Text", "Cherry pick commit");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "toolStripSplitLoad", "ToolTipText", "Load file history");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "ShowFullHistory", "ToolTipText", "Show Full History");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "CommitInfoTabPage", "Text", "Commit");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "DiffTab", "Text", "Diff");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "ViewTab", "Text", "View");
        translation.Received(1).AddTranslationItem(nameof(FormFileHistory), "BlameTab", "Text", "Blame");
        translation.DidNotReceive().AddTranslationItem(nameof(FormFileHistory), "ShowFullHistory", "toolTip", Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(nameof(FormFileHistory), "toolStripSplitLoad", "toolTip", Arg.Any<string>());

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void FormFileHistory_should_toggle_author_avatars_from_blame_options()
    {
        FormFileHistory form = new();
        MenuItem showAvatars = form.FindControl<MenuItem>("showAuthorAvatarToolStripMenuItem")
            ?? throw new InvalidOperationException("The author-avatar blame option was not created.");
        bool original = AppSettings.BlameShowAuthorAvatar;

        showAvatars.IsChecked.Should().Be(original);
        showAvatars.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        AppSettings.BlameShowAuthorAvatar.Value.Should().Be(!original);
        showAvatars.IsChecked.Should().Be(!original);
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_list_only_the_file_commits_and_show_the_diff()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        FormFileHistory form = new(commands, "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")
                ?? throw new InvalidOperationException("Revision loading status was not created.");
            FileViewer diff = form.FindControl<FileViewer>("Diff")
                ?? throw new InvalidOperationException("Diff viewer was not created.");

            // Three commits exist, but only two touch tracked.txt.
            await WaitUntilAsync(() => loadingStatus.Text == "2 revisions" && revisionGrid.SelectedRevision is not null);

            form.Text.Should().StartWith("File History - tracked.txt");

            await WaitUntilAsync(() => diff.TextEditor.Text.Contains("+second line", StringComparison.Ordinal));

            form.CaptureRenderedFrame().Should().NotBeNull("the file history shell should render headlessly");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("replacement\n", null)]
    [TestCase("staged content\n", "Index")]
    [TestCase("working content\n", "Workspace")]
    [TestCase("working content\n", "Workspace disappears")]
    [TestCase("working content\n", "Dismissed workspace")]
    [TestCase("replacement\n", "Dismissed revision")]
    public async Task Save_history_should_export_the_selected_file_and_preserve_the_destination_when_it_is_missing(string? content, string? artificialRow)
    {
        GitModule module = CreateRepositoryWithFileHistory();
        module.SetSetting("core.autocrlf", "false");
        string original = Path.Combine(_workingDirectory, "tracked.txt");
        bool workspaceDisappears = artificialRow == "Workspace disappears";
        bool dismissed = artificialRow is "Dismissed workspace" or "Dismissed revision";
        bool isArtificial = artificialRow is not null and not "Dismissed revision";
        ObjectId revision;
        if (isArtificial)
        {
            AppSettings.RevisionGraphShowArtificialCommits.Value = true;
            File.WriteAllText(original, artificialRow == "Index" ? content! : "the stage");
            module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
            File.WriteAllText(original, artificialRow == "Index" ? "the working tree" : content!);
            revision = artificialRow == "Index" ? ObjectId.IndexId : ObjectId.WorkTreeId;
        }
        else
        {
            if (content is null)
            {
                module.GitExecutable.RunCommand("rm -- tracked.txt").Should().BeTrue();
            }
            else
            {
                File.WriteAllText(original, content);
                module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
            }

            module.GitExecutable.RunCommand("commit --quiet -m export-revision").Should().BeTrue();
            revision = module.GetCurrentCheckout();
        }

        string destination = Path.Combine(_workingDirectory, "existing-export.txt");
        const string previousExport = "an earlier export\n";
        File.WriteAllText(destination, previousExport);
        Uri destinationUri = new(destination);

        int openedPickers = 0;
        FormFileHistory? choosingForm = null;
        IStorageProvider provider = Substitute.For<IStorageProvider>();
        IStorageFile result = Substitute.For<IStorageFile>();
        result.Path.Returns(destinationUri);
        provider.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(call =>
        {
            call.Arg<FilePickerSaveOptions>().SuggestedFileName.Should().Be("tracked.txt");
            OnPickerAccepted();
            return result;
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(provider);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        IGitUICommands commands = CreateCommands(module);

        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = host.GetValue(null);
        using FormFileHistory form = new(commands, "tracked.txt");
        choosingForm = form;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            if (isArtificial)
            {
                await WaitUntilAsync(() => revisionGrid.GetRevision(revision) is not null);
                revisionGrid.SelectRevision(revision);
            }

            await WaitUntilAsync(() => revisionGrid.SelectedRevision?.ObjectId == revision);

            MenuItem save = form.FindControl<MenuItem>("saveAsToolStripMenuItem")!;
            ContextMenu menu = form.FindControl<ContextMenu>("FileHistoryContextMenu")!;
            revisionGrid.FindControl<ListBox>("_gridView")!.RaiseEvent(new ContextRequestedEventArgs());
            menu.IsOpen.Should().BeTrue();
            bool wasEnabled = save.IsEnabled;
            menu.Close();
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            File.ReadAllText(destination).Should().Be(workspaceDisappears || dismissed ? previousExport : content ?? previousExport);
            openedPickers.Should().Be(content is null ? 0 : 1);
            wasEnabled.Should().Be(content is not null);
            if (workspaceDisappears)
            {
                messages.Received(1).Show(form, Arg.Is<string>(message => message.Contains("tracked.txt")), GitUI.TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);
            }

            Directory.EnumerateFiles(_workingDirectory, ".gitextensions-*.tmp").Should().BeEmpty();
        }
        finally
        {
            host.SetValue(null, previousHost);
            if (form.IsVisible)
            {
                form.Close();
            }
        }

        void OnPickerAccepted()
        {
            openedPickers++;
            if (workspaceDisappears)
            {
                File.Delete(original);
            }

            if (dismissed)
            {
                choosingForm!.Close();
            }
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_show_the_selected_blob_and_commit_tabs()
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepositoryWithFileHistory();
        FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem viewTab = form.FindControl<TabItem>("ViewTab")!;
            TabItem commitTab = form.FindControl<TabItem>("CommitInfoTabPage")!;
            FileViewer view = form.FindControl<FileViewer>("View")!;
            GitUI.UserControls.CommitDiff commitDiff = form.FindControl<GitUI.UserControls.CommitDiff>("CommitDiff")!;

            await WaitUntilAsync(() => revisionGrid.SelectedRevision is not null);

            ContextMenu menu = form.FindControl<ContextMenu>("FileHistoryContextMenu")!;
            revisionGrid.FindControl<ListBox>("_gridView")!.RaiseEvent(new ContextRequestedEventArgs());
            menu.IsOpen.Should().BeTrue();
            menu.Items.Cast<Control>().TakeLast(3).Select(item => item.Name)
                .Should().Equal("toolStripSeparator4", "navigateToolStripMenuItem", "viewToolStripMenuItem");
            MenuItem navigate = revisionGrid.NavigateMenuItem;
            MenuItem viewMenu = revisionGrid.ViewMenuItem;
            navigate.Items.OfType<MenuItem>().Should().Contain(item => item.Name == "GotoCommit");
            MenuItem showAuthorDate = viewMenu.Items.OfType<MenuItem>()
                .Single(item => item.Name == "showAuthorDateToolStripMenuItem");
            bool showAuthorDateBefore = AppSettings.ShowAuthorDate;
            showAuthorDate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AppSettings.ShowAuthorDate.Value.Should().Be(!showAuthorDateBefore);
            menu.Close();

            tabs.SelectedItem = viewTab;
            await WaitUntilAsync(() => view.TextEditor.Text.Contains("second line", StringComparison.Ordinal));

            tabs.SelectedItem = commitTab;
            await WaitUntilAsync(() => commitDiff.CommitInformation.Revision?.ObjectId == revisionGrid.SelectedRevision!.ObjectId);
        }
        finally
        {
            form.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_show_one_icon_before_each_tab_caption()
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepositoryWithFileHistory();
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();

        RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
        await WaitUntilAsync(() => grid.SelectedRevision is not null);
        TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
        foreach (TabItem tab in tabs.Items.OfType<TabItem>())
        {
            Point hit = tab.TranslatePoint(tab.Bounds.Center - tab.Bounds.Position, form)!.Value;
            form.MouseDown(hit, MouseButton.Left);
            form.MouseUp(hit, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            tabs.SelectedItem.Should().BeSameAs(tab);
            AssertTabHeaderIcon(tab);

            Border frame = tabs.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Classes.Contains("gitextensions-workspace-page-frame"));
            Control content = (Control)tab.Content!;
            Rect page = new(content.TranslatePoint(default, frame)!.Value, content.Bounds.Size);
            page.Left.Should().Be(1);
            page.Right.Should().Be(frame.Bounds.Width - 1);
            page.Bottom.Should().Be(frame.Bounds.Height - 1);
            Grid split = form.FindControl<Grid>("splitContainer1")!;
            Point origin = frame.TranslatePoint(default, split)!.Value;
            origin.Y.Should().Be(Math.Round(origin.Y), "the proportional split must start the page on a device row");
            (origin.Y + frame.Bounds.Height).Should().Be(split.Bounds.Height,
                "rounding the tab control alone clips its bottom frame");
        }
    }

    private static void AssertTabHeaderIcon(TabItem tab)
    {
        Visual[] header = tab.GetVisualDescendants().Where(item => item.IsVisible).ToArray();
        header.OfType<TextBlock>().Should().NotContain(text => text.Text == tab.Icon!.GetType().FullName);
        Image icon = header.OfType<Image>().Should().ContainSingle().Subject;
        icon.Source.Should().BeSameAs(tab.Icon);
        icon.Bounds.Size.Should().Be(new Size(16, 16));
        TextBlock caption = header.OfType<TextBlock>().Should().ContainSingle(text => text.Text == (string?)tab.Header).Subject;
        double iconEnd = icon.TranslatePoint(new Point(icon.Bounds.Width, 0), tab)!.Value.X;
        double captionStart = caption.TranslatePoint(default, tab)!.Value.X;
        iconEnd.Should().BeLessThan(captionStart);
    }

    [AvaloniaTest]
    public void FormFileHistory_should_resize_and_restore_the_revision_splitter()
    {
        const double designerRevisionHeight = 101;
        const double designerDetailsHeight = 314;
        const double splitterWidth = 6;

        using AppSettingsTestScope settings = new();
        AppSettings.LoadFileHistoryOnShow.Value = false;
        GitModule module = CreateRepositoryWithFileHistory();
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Grid split = form.FindControl<Grid>("splitContainer1")!;
        double initialDistance = split.RowDefinitions[0].ActualHeight;
        double expectedInitialDistance = (form.ClientSize.Height - splitterWidth) * designerRevisionHeight
            / (designerRevisionHeight + designerDetailsHeight);
        initialDistance.Should().BeApproximately(expectedInitialDistance, 1);
        double resizedHeight = form.Height + 300;
        form.Height = resizedHeight;
        Dispatcher.UIThread.RunJobs();

        double expectedDistance = (form.ClientSize.Height - splitterWidth) * designerRevisionHeight
            / (designerRevisionHeight + designerDetailsHeight);
        double resizedDistance = split.RowDefinitions[0].ActualHeight;
        resizedDistance.Should().BeGreaterThan(initialDistance);
        resizedDistance.Should().BeApproximately(expectedDistance, 2);

        GridSplitter handle = split.Children.OfType<GridSplitter>().Single();
        Point start = handle.TranslatePoint(handle.Bounds.Center - handle.Bounds.Position, form)!.Value;
        Point finish = start + new Vector(0, 48);
        form.MouseDown(start, MouseButton.Left);
        form.MouseMove(finish, RawInputModifiers.LeftMouseButton);
        form.MouseUp(finish, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        double draggedDistance = split.RowDefinitions[0].ActualHeight;
        draggedDistance.Should().BeApproximately(resizedDistance + 48, 1);
        form.Close();

        using FormFileHistory reopened = new(CreateCommands(module), "tracked.txt") { Height = resizedHeight };
        reopened.Show();
        Dispatcher.UIThread.RunJobs();
        Grid restored = reopened.FindControl<Grid>("splitContainer1")!;
        restored.RowDefinitions[0].ActualHeight.Should().BeApproximately(draggedDistance, 1);
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_remove_the_build_report_when_selection_is_cleared_or_closed()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.LoadFileHistoryOnShow.Value = false;
        BuildServerSettings.ShowBuildResultPage[AppSettings.SettingsContainer] = true;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetEffectiveSettings().Returns(AppSettings.SettingsContainer);
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();

        RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
        ListBox rows = grid.FindControl<ListBox>("_gridView")!;
        TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
        GitRevision revision = new(ObjectId.Random());
        grid.FilePathByObjectId![revision.ObjectId] = "tracked.txt";
        grid.GetNativeTestAccessor().SetRevisions([revision]);
        grid.IsVisible = true;
        rows.SelectedItem = revision;
        revision.BuildStatus = new BuildInfo { Url = "https://example.test/build/1" };
        await WaitUntilAsync(() => tabs.Items.OfType<TabItem>().Any(item => item.Content is HyperlinkButton));
        TabItem report = tabs.Items.OfType<TabItem>().Single(item => item.Content is HyperlinkButton);
        tabs.SelectedItem = report;
        Dispatcher.UIThread.RunJobs();
        AssertTabHeaderIcon(report);

        rows.Selection.Clear();
        await WaitUntilAsync(() => !tabs.Items.Contains(report));
        revision.BuildStatus = new BuildInfo { Url = "https://example.test/build/2" };
        tabs.Items.Should().NotContain(report);

        rows.SelectedItem = revision;
        await WaitUntilAsync(() => tabs.Items.Contains(report));
        form.Close();
        revision.BuildStatus = new BuildInfo { Url = "https://example.test/build/3" };
        tabs.Items.Should().NotContain(report);
    }

    [AvaloniaTest]
    [TestCase("commit tab")]
    [TestCase("selection cleared")]
    [TestCase("window closed")]
    public async Task FormFileHistory_should_cancel_the_pending_blame_when_its_view_loses_ownership(string change)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.LoadFileHistoryOnShow.Value = false;
        AppSettings.LoadBlameOnShow.Value = true;
        AppSettings.BlameShowAuthorAvatar.Value = false;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using ManualResetEventSlim release = new();
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GitRevision revision = new(ObjectId.Random());
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetEffectiveSettings().Returns(AppSettings.SettingsContainer);
        module.GetFileBlobHash("tracked.txt", revision.ObjectId).Returns(ObjectId.Random());
        module.Blame("tracked.txt", revision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                CancellationToken token = call.Arg<CancellationToken>();
                using CancellationTokenRegistration registration = token.Register(release.Set);
                started.TrySetResult(token);
                release.Wait(deadline.Token);
                token.ThrowIfCancellationRequested();
                return new GitBlame([]);
            });

        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            ListBox rows = grid.FindControl<ListBox>("_gridView")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem blameTab = form.FindControl<TabItem>("BlameTab")!;
            grid.FilePathByObjectId![revision.ObjectId] = "tracked.txt";
            grid.GetNativeTestAccessor().SetRevisions([revision]);
            grid.IsVisible = true;
            rows.SelectedItem = revision;
            await WaitUntilAsync(() => tabs.Items.Contains(blameTab));
            tabs.SelectedItem = blameTab;
            CancellationToken request = await started.Task.WaitAsync(deadline.Token);

            if (change == "commit tab")
            {
                tabs.SelectedItem = form.FindControl<TabItem>("CommitInfoTabPage")!;
            }
            else if (change == "selection cleared")
            {
                rows.Selection.Clear();
            }
            else
            {
                form.Close();
            }

            await WaitUntilAsync(() => request.IsCancellationRequested);
            request.IsCancellationRequested.Should().BeTrue();
        }
        finally
        {
            release.Set();
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormFileHistory_should_replace_file_tabs_for_artificial_revisions_and_restore_their_order(bool index, bool missingFromWorkTree)
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateRepositoryWithFileHistory();
        ObjectId head = module.GetCurrentCheckout();
        string path = Path.Combine(_workingDirectory, "tracked.txt");
        File.AppendAllText(path, "the staged line\n");
        module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
        if (missingFromWorkTree)
        {
            File.Delete(path);
        }
        else
        {
            File.AppendAllText(path, "the workspace line\n");
        }

        ObjectId artificial = index ? ObjectId.IndexId : ObjectId.WorkTreeId;
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        try
        {
            form.Show();
            RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem viewTab = form.FindControl<TabItem>("ViewTab")!;
            TabItem diffTab = form.FindControl<TabItem>("DiffTab")!;
            FileViewer view = form.FindControl<FileViewer>("View")!;
            FileViewer diff = form.FindControl<FileViewer>("Diff")!;
            await WaitUntilAsync(() => grid.GetRevision(artificial) is not null && grid.GetRevision(head) is not null);
            grid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == head);
            tabs.SelectedItem = viewTab;
            await WaitUntilAsync(() => view.TextEditor.Text.Contains("second line", StringComparison.Ordinal));

            grid.SetSelectedRevision(artificial).Should().BeTrue();
            await WaitUntilAsync(() => diff.TextEditor.Text.Contains(index ? "the staged line" : "the workspace line", StringComparison.Ordinal));
            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().Equal("DiffTab");
            tabs.SelectedItem.Should().BeSameAs(diffTab);

            grid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == head && tabs.Items.Count == 4);
            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().Equal("CommitInfoTabPage", "DiffTab", "ViewTab", "BlameTab");
            tabs.SelectedItem.Should().BeSameAs(diffTab);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_remove_unavailable_tabs_at_a_deleted_revision()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        ObjectId head = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("rm -- tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m deleted-file").Should().BeTrue();
        ObjectId deleted = module.GetCurrentCheckout();
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        try
        {
            form.Show();
            RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem commitTab = form.FindControl<TabItem>("CommitInfoTabPage")!;
            TabItem viewTab = form.FindControl<TabItem>("ViewTab")!;
            GitUI.UserControls.CommitDiff commit = form.FindControl<GitUI.UserControls.CommitDiff>("CommitDiff")!;
            await WaitUntilAsync(() => grid.GetRevision(head) is not null && grid.GetRevision(deleted) is not null);
            grid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => grid.SelectedRevision?.ObjectId == head);
            tabs.SelectedItem = viewTab;

            grid.SetSelectedRevision(deleted).Should().BeTrue();
            await WaitUntilAsync(() => commit.CommitInformation.Revision?.ObjectId == deleted);
            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().Equal("CommitInfoTabPage");
            tabs.SelectedItem.Should().BeSameAs(commitTab);
            commitTab.Header.Should().BeOfType<string>().Which.Should().Contain("Git could not identify the file");

            grid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => commit.CommitInformation.Revision?.ObjectId == head);
            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().Equal("CommitInfoTabPage", "DiffTab", "ViewTab", "BlameTab");
            tabs.SelectedItem.Should().BeSameAs(commitTab);
            commitTab.Header.Should().Be("Commit");
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_remove_unavailable_tabs_at_an_artificial_folder()
    {
        AppSettings.RevisionGraphShowArtificialCommits.Value = true;
        GitModule module = CreateRepositoryWithFileHistory();
        string folder = Path.Combine(_workingDirectory, "folder");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "tracked.txt");
        File.WriteAllText(file, "first line\n");
        module.GitExecutable.RunCommand("add -- folder/tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m folder-history").Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        File.AppendAllText(file, "the workspace line\n");
        using FormFileHistory form = new(CreateCommands(module), "folder/");
        try
        {
            form.Show();
            RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            GitUI.UserControls.CommitDiff commit = form.FindControl<GitUI.UserControls.CommitDiff>("CommitDiff")!;
            await WaitUntilAsync(() => grid.GetRevision(head) is not null && grid.GetRevision(ObjectId.WorkTreeId) is not null);
            grid.SetSelectedRevision(head).Should().BeTrue();
            await WaitUntilAsync(() => commit.CommitInformation.Revision?.ObjectId == head);
            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().Equal("CommitInfoTabPage");
            form.Text.Should().StartWith("File History - folder/ - ");

            bool workspaceSelectionPublished = false;
            grid.SelectionChanged += (_, _) => workspaceSelectionPublished |= grid.SelectedRevision?.ObjectId == ObjectId.WorkTreeId;
            grid.SetSelectedRevision(ObjectId.WorkTreeId).Should().BeTrue();
            await WaitUntilAsync(() => workspaceSelectionPublished);

            tabs.Items.OfType<TabItem>().Select(item => item.Name).Should().BeEmpty();
            tabs.SelectedItem.Should().BeNull();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_display_no_changes_when_selected_blobs_match()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "initial line\n");
        module.GitExecutable.RunCommand("commit --quiet -am same-file-contents").Should().BeTrue();
        using FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        try
        {
            form.Show();
            RevisionGridControl grid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TextBlock loadingStatus = grid.FindControl<TextBlock>("lblLoadingStatus")!;
            ListBox rows = grid.FindControl<ListBox>("_gridView")!;
            FileViewer diff = form.FindControl<FileViewer>("Diff")!;
            await WaitUntilAsync(() => loadingStatus.Text == "3 revisions");
            GitRevision first = rows.ItemsSource!.OfType<GitRevision>().Single(revision => revision.Subject == "initial");
            GitRevision last = rows.ItemsSource!.OfType<GitRevision>().Single(revision => revision.Subject == "same-file-contents");
            await WaitUntilAsync(() => diff.TextEditor.Text.Contains("second line", StringComparison.Ordinal));

            rows.SelectedItems!.Clear();
            rows.SelectedItems.Add(first);
            rows.SelectedItems.Add(last);
            grid.GetSelectedRevisions().Select(revision => revision.ObjectId).Should().Equal(last.ObjectId, first.ObjectId);
            await WaitUntilAsync(() => diff.TextEditor.Text == GitUI.TranslatedStrings.NoChanges);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_allow_two_revisions_for_comparison()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            ListBox revisions = revisionGrid.FindControl<ListBox>("_gridView")!;

            await WaitUntilAsync(() => loadingStatus.Text == "2 revisions");
            GitRevision[] items = [.. revisions.ItemsSource!.OfType<GitRevision>()];
            revisions.SelectedItems!.Clear();
            revisions.SelectedItems.Add(items[0]);
            revisions.SelectedItems.Add(items[1]);

            revisionGrid.GetSelectedRevisions().Should().Equal(items.Reverse());
        }
        finally
        {
            form.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_follow_renames_and_use_the_historical_file_name()
    {
        GitModule module = CreateRepositoryWithRenamedFileHistory();
        FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            TabItem viewTab = form.FindControl<TabItem>("ViewTab")!;
            FileViewer view = form.FindControl<FileViewer>("View")!;
            ListBox revisions = revisionGrid.FindControl<ListBox>("_gridView")!;

            await WaitUntilAsync(() => loadingStatus.Text == "3 revisions");
            GitRevision originalRevision = revisions.ItemsSource!
                .OfType<GitRevision>()
                .Single(revision => revision.Subject == "initial");

            revisionGrid.SetSelectedRevision(originalRevision.ObjectId).Should().BeTrue();
            revisionGrid.GetRevisionFileName("tracked.txt", originalRevision.ObjectId).Should().Be("old.txt");

            tabs.SelectedItem = viewTab;
            await WaitUntilAsync(() => view.TextEditor.Text.Contains("initial line", StringComparison.Ordinal));
            form.Text.Should().Contain("(old.txt)");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_should_wait_for_explicit_load_when_auto_load_is_disabled()
    {
        AppSettings.LoadFileHistoryOnShow.Value = false;
        GitModule module = CreateRepositoryWithFileHistory();
        FormFileHistory form = new(CreateCommands(module), "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            TextBlock loadingStatus = revisionGrid.FindControl<TextBlock>("lblLoadingStatus")!;
            FileViewer diff = form.FindControl<FileViewer>("Diff")!;
            GitUI.Compat.IconSplitButton loadButton = form.FindControl<GitUI.Compat.IconSplitButton>("toolStripSplitLoad")!;

            revisionGrid.IsVisible.Should().BeFalse();
            loadButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(SplitButton.ClickEvent));

            await WaitUntilAsync(() =>
                revisionGrid.IsVisible
                && loadingStatus.Text == "2 revisions"
                && diff.TextEditor.Text.Contains("+second line", StringComparison.Ordinal));
        }
        finally
        {
            form.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public void FormFileHistory_history_and_blame_options_should_update_shared_settings()
    {
        AppSettings.FullHistoryInFileHistory.Value = false;
        AppSettings.SimplifyMergesInFileHistory.Value = true;
        bool previousIgnoreWhitespace = AppSettings.IgnoreWhitespaceOnBlame;
        FormFileHistory form = new();

        MenuItem fullHistory = form.FindControl<MenuItem>("showFullHistoryToolStripMenuItem")!;
        MenuItem simplifyMerges = form.FindControl<MenuItem>("simplifyMergesToolStripMenuItem")!;
        MenuItem ignoreWhitespace = form.FindControl<MenuItem>("ignoreWhitespaceToolStripMenuItem")!;

        fullHistory.IsChecked.Should().BeFalse();
        simplifyMerges.IsEnabled.Should().BeFalse();

        fullHistory.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.FullHistoryInFileHistory.Value.Should().BeTrue();
        simplifyMerges.IsEnabled.Should().BeTrue();

        simplifyMerges.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.SimplifyMergesInFileHistory.Value.Should().BeFalse();

        ignoreWhitespace.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.IgnoreWhitespaceOnBlame.Value.Should().Be(!previousIgnoreWhitespace);
    }

    [AvaloniaTest]
    public async Task FormFileHistory_blame_tab_should_show_the_file_with_its_authors()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        FormFileHistory form = new(commands, "tracked.txt", showBlame: true);
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            GitUI.Blame.BlameControl blame = form.FindControl<GitUI.Blame.BlameControl>("Blame")
                ?? throw new InvalidOperationException("Blame control was not created.");
            GitUI.CommitInfo.CommitInfo commitInfo = blame.FindControl<GitUI.CommitInfo.CommitInfo>("CommitInfo")
                ?? throw new InvalidOperationException("Commit info was not created.");

            await WaitUntilAsync(() => revisionGrid.SelectedRevision is not null);

            await WaitUntilAsync(() =>
                blame.BlameFile.TextEditor.Text.Contains("second line", StringComparison.Ordinal)
                && commitInfo.Revision is not null);

            GitBlame gitBlame = blame.GetTestAccessor().Blame
                ?? throw new InvalidOperationException("The blame was not stored.");
            gitBlame.Lines.Should().HaveCount(2, "tracked.txt has two lines");
            gitBlame.Lines.Should().OnlyContain(line => line.Commit.Author == "Avalonia Test");

            // The grid revision stays displayed in the commit details after loading.
            commitInfo.Revision!.ObjectId.Should().Be(revisionGrid.SelectedRevision!.ObjectId);

            form.CaptureRenderedFrame().Should().NotBeNull("the blame view should render headlessly");
            blame.BlameAuthor.Bounds.Width.Should().BeGreaterThan(0, "the author margin shows the author lines");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormFileHistory_blame_tab_should_mask_loading_and_publish_revision_children()
    {
        AppSettings.FullHistoryInFileHistory.Value = false;
        AppSettings.BlameShowAuthorAvatar.Value = false;
        GitModule module = CreateRepositoryWithFileHistory();
        ObjectId firstRevision = module.RevParse("HEAD~2");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        using FormFileHistory form = new(commands, "tracked.txt", showBlame: true);
        try
        {
            form.Show();
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")!;
            GitUI.Blame.BlameControl blame = form.FindControl<GitUI.Blame.BlameControl>("Blame")!;
            GitUI.CommitInfo.CommitInfo commitInfo = blame.FindControl<GitUI.CommitInfo.CommitInfo>("CommitInfo")!;
            GitUI.CommitInfo.CommitInfoHeader header = commitInfo.FindControl<GitUI.CommitInfo.CommitInfoHeader>("commitInfoHeader")!;
            XhtmlTextBlock headerText = header.FindControl<XhtmlTextBlock>("rtbRevisionHeader")!;
            TabItem blameTab = form.FindControl<TabItem>("BlameTab")!;

            await WaitUntilAsync(() => blame.BlameFile.GetText().Contains("second line", StringComparison.Ordinal)
                && commitInfo.Revision is not null);
            ObjectId child = revisionGrid.GetRevisionChildren(firstRevision).Should().ContainSingle().Which;
            Panel? maskHost = blameTab.Content as Panel;
            bool maskShown = false;
            if (maskHost is not null)
            {
                await WaitUntilAsync(() => !maskHost.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Any());
                maskHost.Children.CollectionChanged += (_, _) => maskShown |= maskHost.Children
                    .OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Any(mask => mask.IsVisible && mask.IsAnimating);
            }

            ListBox revisions = revisionGrid._gridView;
            Point hit = default;
            await WaitUntilAsync(() =>
            {
                using IDisposable? frame = form.CaptureRenderedFrame();
                GitRevision? revision = revisions.Items.OfType<GitRevision>().FirstOrDefault(item => item.ObjectId == firstRevision);
                return revision is not null
                    && revisions.ContainerFromItem(revision) is Control row
                    && row.TranslatePoint(new Point(20, row.Bounds.Height / 2), form) is Point point
                    && form.InputHitTest(hit = point) is Visual input
                    && (ReferenceEquals(input, row) || row.IsVisualAncestorOf(input));
            }, () => $"the history row for {firstRevision} should be rendered and accept input");
            form.MouseDown(hit, MouseButton.Left);
            form.MouseUp(hit, MouseButton.Left);
            await WaitUntilAsync(() => revisionGrid.SelectedRevision?.ObjectId == firstRevision,
                () => $"the selected history revision should be {firstRevision}");
            await WaitUntilAsync(() => commitInfo.Revision?.ObjectId == firstRevision
                && header.GetPlainText().Contains(firstRevision.ToShortString(), StringComparison.Ordinal),
                () => $"the Blame header should show {firstRevision}, actual revision: {commitInfo.Revision?.ObjectId}, header: {header.GetPlainText()}");
            blame.BlameFile.GetText().Should().Contain("initial line").And.NotContain("second line");
            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            maskShown.Should().BeTrue("the Blame tab covers stale content while the source request runs");
            maskHost?.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Should().BeEmpty("the completed load releases the mask");
            headerText.Inlines!.OfType<XhtmlLinkRun>().Should().Contain(
                link => link.LinkUri == $"gitext://gotocommit/{child}" && link.Text == child.ToShortString(),
                "the selected history revision publishes the source child link");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Custom_difftool_item_should_route_the_selected_revision_and_tool()
    {
        GitModule module = CreateRepositoryWithFileHistory();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));

        FormFileHistory form = new(commands, "tracked.txt");
        form.Show();
        try
        {
            RevisionGridControl revisionGrid = form.FindControl<RevisionGridControl>("RevisionGrid")
                ?? throw new InvalidOperationException("Revision grid was not created.");
            FileViewer diff = form.FindControl<FileViewer>("Diff")
                ?? throw new InvalidOperationException("Diff viewer was not created.");
            await WaitUntilAsync(() => revisionGrid.SelectedRevision is not null);
            await WaitUntilAsync(() => diff.TextEditor.Text.Contains("+second line", StringComparison.Ordinal));

            MenuItem openWithDifftool = form.FindControl<MenuItem>("openWithDifftoolToolStripMenuItem")
                ?? throw new InvalidOperationException("Difftool menu item was not created.");
            openWithDifftool.Tag = "meld";
            openWithDifftool.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            commands.Received(1).OpenWithDifftool(
                form,
                Arg.Is<IReadOnlyList<GitRevision?>>(revisions => revisions.Count == 1 && revisions[0] == revisionGrid.SelectedRevision),
                "tracked.txt",
                "tracked.txt",
                RevisionDiffKind.DiffAB,
                true,
                "meld");
        }
        finally
        {
            form.Close();
        }
    }

    private IGitUICommands CreateCommands(IGitModule module)
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        return commands;
    }

    private GitModule CreateRepositoryWithFileHistory()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();

        File.WriteAllText(Path.Combine(_workingDirectory, "other.txt"), "other\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "other.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "other" }).Should().BeTrue();

        File.AppendAllText(trackedFile, "second line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" }).Should().BeTrue();

        return module;
    }

    private GitModule CreateRepositoryWithRenamedFileHistory()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        File.WriteAllText(Path.Combine(_workingDirectory, "old.txt"), "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "old.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();

        module.GitExecutable.RunCommand(new GitArgumentBuilder("mv") { "old.txt", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "rename" }).Should().BeTrue();

        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" }).Should().BeTrue();
        return module;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? timeoutReason = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue(timeoutReason?.Invoke() ?? "the condition should be met within the timeout");
    }

    // parity-scaffolding: Inspect the original single-instance field without adding a product accessor.
    private static FormGitCommandLog? GetOpenCommandLog()
        => (FormGitCommandLog?)typeof(FormGitCommandLog)
            .GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(null);
}
