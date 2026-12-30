using System.Drawing;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.Avatars;
using GitUI.Blame;
using GitUI.Compat;
using GitUI.Editor;
using GitUIPluginInterfaces;
using GitUIPluginInterfaces.RepositoryHosts;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using Media = Avalonia.Media;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[SetCulture("en-US")]
[SetUICulture("en-US")]
public sealed class BlameControlTests
{
    private GitBlameLine _gitBlameLine = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        GitBlameCommit blameCommit = new(
            ObjectId.Random(),
            "author1",
            "author1@mail.fake",
            new DateTime(2010, 3, 22, 12, 01, 02),
            "authorTimeZone",
            "committer1",
            "committer1@authormail.com",
            new DateTime(2010, 3, 22, 13, 01, 02),
            "committerTimeZone",
            "test summary commit1",
            "fileName.txt");
        _gitBlameLine = new GitBlameLine(blameCommit, 1, 1, "line1");
    }

    [AvaloniaTest]
    public void BlameControl_should_construct()
    {
        BlameControl control = new();

        control.BlameFile.Should().NotBeNull();
        control.BlameAuthor.Should().NotBeNull();
        control.BlameFile.IsReadOnly.Should().BeTrue();
        control.BlameAuthor.IsReadOnly.Should().BeTrue();
        control.BlameAuthor.Should().NotBeSameAs(control.BlameFile,
            "the source has separate scroll-synchronised author and file viewers");
        control.blameRevisionToolStripMenuItem.Should().NotBeNull("the context menu items keep their WinForms names");
        control.showChangesToolStripMenuItem.IsVisible.Should().BeTrue("FormCommitDiff is available");
        control.FindControl<GitUI.CommitInfo.CommitInfo>("CommitInfo").Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task BlameControl_should_ignore_a_superseded_repository_result_that_finishes_last()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        using ManualResetEventSlim releaseOld = new();
        TaskCompletionSource oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool oldWaitExpired = false;
        GitRevision oldRevision = new(ObjectId.Random());
        GitRevision currentRevision = new(ObjectId.Random());
        GitBlame oldBlame = new([_gitBlameLine]);
        GitBlame currentBlame = new([new GitBlameLine(_gitBlameLine.Commit, 1, 1, "current line")]);
        IGitModule module = Substitute.For<IGitModule>();
        module.Blame("file.txt", oldRevision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                oldStarted.TrySetResult();
                oldWaitExpired = !releaseOld.Wait(TimeSpan.FromSeconds(5));
                return oldBlame;
            });
        module.Blame("file.txt", currentRevision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>()).Returns(currentBlame);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using BlameControl control = new() { UICommandsSource = source };
        Task oldLoad = control.LoadBlameAsync(oldRevision, null, "file.txt", null, null, null, Encoding.UTF8,
            joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
        try
        {
            await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await control.LoadBlameAsync(currentRevision, null, "file.txt", null, null, null, Encoding.UTF8,
                joinableTaskFactory: ThreadHelper.JoinableTaskFactory).WaitAsync(TimeSpan.FromSeconds(5));
            control.GetBlameTestAccessor().Blame.Should().BeSameAs(currentBlame);
        }
        finally
        {
            releaseOld.Set();
            await oldLoad.WaitAsync(TimeSpan.FromSeconds(5));
        }

        oldWaitExpired.Should().BeFalse("the first Git request must leave the native dispatcher available");
        control.GetBlameTestAccessor().Blame.Should().BeSameAs(currentBlame);
        control.BlameFile.GetText().Should().Contain("current line");
    }

    [AvaloniaTest]
    public async Task BlameControl_should_reload_a_previous_revision_when_the_selection_returns_during_a_load()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        using ManualResetEventSlim release = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GitRevision previous = new(ObjectId.Random());
        GitRevision next = new(ObjectId.Random());
        GitBlame previousBlame = new([new GitBlameLine(_gitBlameLine.Commit, 1, 1, "previous line")]);
        GitBlame nextBlame = new([new GitBlameLine(_gitBlameLine.Commit, 1, 1, "next line")]);
        IGitModule module = Substitute.For<IGitModule>();
        module.Blame("file.txt", previous.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>()).Returns(previousBlame);
        module.Blame("file.txt", next.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                started.TrySetResult(call.Arg<CancellationToken>());
                release.Wait(deadline.Token);
                return nextBlame;
            });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using BlameControl control = new() { UICommandsSource = source };
        await Load(previous).WaitAsync(deadline.Token);
        control.BlameFile.GetText().Should().Contain("previous line");

        Task pending = Load(next);
        try
        {
            CancellationToken pendingToken = await started.Task.WaitAsync(deadline.Token);
            await Load(next).WaitAsync(deadline.Token);
            module.Received(1).Blame("file.txt", next.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>());
            await Load(previous).WaitAsync(deadline.Token);
            pendingToken.IsCancellationRequested.Should().BeTrue();
            module.Received(2).Blame("file.txt", previous.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>());
        }
        finally
        {
            release.Set();
            await pending.WaitAsync(deadline.Token);
        }

        control.GetBlameTestAccessor().Blame.Should().BeSameAs(previousBlame);
        control.BlameFile.GetText().Should().Contain("previous line");

        Task Load(GitRevision revision) => control.LoadBlameAsync(revision, null, "file.txt", null, null, null, Encoding.UTF8,
            joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
    }

    [AvaloniaTest]
    [TestCase("Git error")]
    [TestCase("control cancellation")]
    [TestCase("owner cancellation")]
    public async Task BlameControl_should_release_only_the_current_viewers_mask(string completion)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        using ManualResetEventSlim releaseOld = new();
        using ManualResetEventSlim releaseCurrent = new();
        TaskCompletionSource oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource currentStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GitRevision previous = new(ObjectId.Random());
        GitRevision current = new(ObjectId.Random());
        GitBlame previousBlame = new([_gitBlameLine]);
        IGitModule module = Substitute.For<IGitModule>();
        module.Blame("file.txt", previous.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                oldStarted.TrySetResult();
                if (!releaseOld.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The superseded Git request was not released.");
                }

                return previousBlame;
            });
        module.Blame("file.txt", current.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                currentStarted.TrySetResult();
                if (!releaseCurrent.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("The active Git request was not released.");
                }

                throw new ExternalOperationException(innerException: new InvalidOperationException("blame verification failure"));
            });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using CancellationTokenSequence owner = new();
        using BlameControl control = new() { UICommandsSource = source };
        Grid host = new() { Children = { control } };
        Task oldLoad = control.LoadBlameAsync(previous, null, "file.txt", null, null, host, Encoding.UTF8,
            joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
        Task? currentLoad = null;
        try
        {
            await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            host.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Should().ContainSingle();
            currentLoad = control.LoadBlameAsync(current, null, "file.txt", null, null, host, Encoding.UTF8,
                cancellationTokenSequence: owner, joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
            await currentStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            releaseOld.Set();
            await oldLoad.WaitAsync(TimeSpan.FromSeconds(5));
            host.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Should().ContainSingle()
                .Which.IsAnimating.Should().BeTrue();

            if (completion == "control cancellation")
            {
                control.CancelBackgroundTasks();
                host.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Should().BeEmpty();
            }
            else if (completion == "owner cancellation")
            {
                owner.Next();
            }

            releaseCurrent.Set();
            await currentLoad.WaitAsync(TimeSpan.FromSeconds(5));
            host.Children.OfType<GitUI.UserControls.RevisionGrid.LoadingControl>().Should().BeEmpty();
            if (completion == "Git error")
            {
                control.BlameFile.GetText().Should().Contain("blame verification failure");
            }
        }
        finally
        {
            releaseOld.Set();
            releaseCurrent.Set();
            await oldLoad.WaitAsync(TimeSpan.FromSeconds(5));
            if (currentLoad is not null)
            {
                await currentLoad.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    [AvaloniaTest]
    public void BlameControl_should_use_existing_translation_keys_once()
    {
        BlameControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);
        control.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(BlameControl), "blameRevisionToolStripMenuItem", "Text", "Blame &this revision");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "blamePreviousRevisionToolStripMenuItem", "Text", "Blame previous revision");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "showChangesToolStripMenuItem", "Text", "&Show changes");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "copyToClipboardToolStripMenuItem", "Text", "&Copy to clipboard");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "commitHashToolStripMenuItem", "Text", "Commit &hash");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "commitMessageToolStripMenuItem", "Text", "Commit &message");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "allCommitInfoToolStripMenuItem", "Text", "&All commit info");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "_blameActualPreviousRevision", "Text", "&Blame previous revision");
        translation.Received(1).AddTranslationItem(nameof(BlameControl), "_blameVisiblePreviousRevision", "Text", "&Blame previous visible revision");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public async Task BlameControl_should_copy_the_selected_commit_message()
    {
        BlameControl control = new();
        Window owner = new() { Content = control };
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            control.GetBlameTestAccessor().OpenContextMenu("fileName.txt", 0, ObjectId.Random(), new GitBlame([_gitBlameLine]));
            MenuItem copy = control.BlameAuthor.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "copyToClipboardToolStripMenuItem");
            MenuItem message = copy.Items.OfType<MenuItem>().Single(item => item.Name == "commitMessageToolStripMenuItem");
            message.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            (await owner.Clipboard!.TryGetTextAsync()).Should().Be(_gitBlameLine.Commit.Summary);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void BlameControl_should_materialize_and_forward_the_repository_host_context_menu()
    {
        object? clickedContext = null;
        IRepositoryHostPlugin host = Substitute.For<IRepositoryHostPlugin>();
        host.When(plugin => plugin.ConfigureContextMenu(Arg.Any<WinFormsShims.ContextMenuStrip>()))
            .Do(call =>
            {
                WinFormsShims.ContextMenuStrip sourceMenu =
                    call.Arg<WinFormsShims.ContextMenuStrip>();
                WinFormsShims.ToolStripMenuItem root = new("View in TestHost", image: null);
                WinFormsShims.ToolStripItem child = root.DropDownItems.Add("owner/repository");
                child.Click += (_, _) => clickedContext = sourceMenu.Tag;
                sourceMenu.Items.Add(root);
            });
        BlameControl control = new();
        control.ConfigureRepositoryHostPlugin(host);
        BlameControlTestSupport.Accessor accessor = control.GetBlameTestAccessor();
        MenuItem rootItem = accessor.RepositoryHostMenuItems.Should().ContainSingle().Subject;
        MenuItem childItem = rootItem.Items.OfType<MenuItem>().Should().ContainSingle().Subject;
        ObjectId blameId = ObjectId.Random();

        accessor.OpenContextMenu(
            "src/file.cs",
            lineIndex: 0,
            blameId,
            new GitBlame([_gitBlameLine]));
        childItem.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        rootItem.Header.Should().Be("View in TestHost");
        childItem.Header.Should().Be("owner/repository");
        GitBlameContext context = clickedContext.Should().BeOfType<GitBlameContext>().Subject;
        context.FileName.Should().Be("src/file.cs");
        context.LineIndex.Should().Be(0);
        context.BlameLine.Should().Be(0);
        context.BlameId.Should().Be(blameId);

        control.ConfigureRepositoryHostPlugin(null);

        accessor.RepositoryHostMenuItems.Should().BeEmpty();
    }

    [AvaloniaTest]
    public void BuildAuthorLine_should_format_like_WinForms()
    {
        BlameControlTestSupport.Accessor accessor = new BlameControl().GetBlameTestAccessor();

        // The cases of the WinForms BlameControlTests, including a differing file path.
        (bool ShowAuthorDate, bool ShowAuthor, bool ShowFilePath, bool DisplayAuthorFirst, string ExpectedResult)[] cases =
        [
            (true, true, true, true, "author1 - 3/22/2010 - fileName.txt"),
            (true, true, true, false, "3/22/2010 - author1 - fileName.txt"),
            (false, true, true, false, "author1 - fileName.txt"),
            (true, false, true, false, "3/22/2010 - fileName.txt"),
            (true, true, false, false, "3/22/2010 - author1"),
        ];

        foreach ((bool showAuthorDate, bool showAuthor, bool showFilePath, bool displayAuthorFirst, string expectedResult) in cases)
        {
            StringBuilder line = new();

            accessor.BuildAuthorLine(_gitBlameLine, line, expectedResult.Length + 10, CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern,
                "fileName_different.txt", showAuthor, showAuthorDate, showFilePath, displayAuthorFirst);

            line.ToString().Should().StartWith(expectedResult);
        }
    }

    [AvaloniaTest]
    public void BuildAuthorLine_should_omit_an_identical_file_path()
    {
        StringBuilder line = new();

        new BlameControl().GetBlameTestAccessor().BuildAuthorLine(_gitBlameLine, line, 50, CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern,
            "fileName.txt", true, true, true, false);

        line.ToString().Should().StartWith("3/22/2010 - author1");
        line.ToString().Should().NotContain("fileName.txt");
    }

    [AvaloniaTest]
    public void CalculateBlameGutterData_should_put_old_and_recent_commits_in_the_outer_age_buckets()
    {
        BlameControlTestSupport.Accessor accessor = new BlameControl().GetBlameTestAccessor();
        GitBlameLine oldLine = new(CreateCommitWithAuthorTime(DateTime.Now.AddYears(-5)), 1, 1, "old");
        GitBlameLine recentLine = new(CreateCommitWithAuthorTime(DateTime.Now), 2, 2, "recent");

        List<GitBlameEntry> blameEntries = accessor.CalculateBlameGutterData([oldLine, recentLine]);

        blameEntries[0].AgeBucketIndex.Should().Be(0);
        blameEntries[1].AgeBucketIndex.Should().Be(6);
    }

    [AvaloniaTest]
    public void CalculateBlameGutterData_should_put_DateMin_in_the_first_age_bucket()
    {
        BlameControlTestSupport.Accessor accessor = new BlameControl().GetBlameTestAccessor();
        GitBlameLine line = new(CreateCommitWithAuthorTime(DateTime.MinValue), 1, 1, "old");

        List<GitBlameEntry> blameEntries = accessor.CalculateBlameGutterData([line]);

        blameEntries[0].AgeBucketIndex.Should().Be(0);
    }

    [AvaloniaTest]
    public async Task Zoom_should_reuse_the_local_blame_image_on_the_first_row_of_a_commit_without_email()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = true;
        AppSettings.AutomaticContinuousScroll.Value = false;
        DateTime date = new(2010, 3, 22);
        GitBlameCommit commit = new(ObjectId.Random(), "author", null!, date, "+0000", "author", null!, date, "+0000", "summary", "file.txt");
        GitRevision revision = new(ObjectId.Random());
        GitBlame blame = new([new GitBlameLine(commit, 1, 1, "first"), new GitBlameLine(commit, 2, 2, "second")]);
        IGitModule module = Substitute.For<IGitModule>();
        module.Blame("file.txt", revision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>()).Returns(blame);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        using BlameControl control = new(provider) { UICommandsSource = source };
        control.HideCommitInfo();
        Window host = new() { Content = control, Width = 880, Height = 210 };
        try
        {
            host.Show();
            await control.LoadBlameAsync(revision, null, "file.txt", null, null, null, Encoding.UTF8,
                joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var editor = control.BlameAuthor.TextEditor;
            editor.FontFamily = new Media.FontFamily("Consolas");
            host.UpdateLayout();
            TextView view = editor.TextArea.TextView;
            BlameAuthorMargin margin = editor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
            PixelSize? before = margin.GetAvatarPixelSize(0);
            before.Should().NotBeNull();
            double width = margin.Bounds.Width;
            double fileSize = control.BlameFile.TextEditor.FontSize;
            host.MouseWheel(view.TranslatePoint(new Avalonia.Point(12, 8), host)!.Value, new Vector(0, 1), Avalonia.Input.RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            double size = Math.Round(editor.FontSize);
            double textHeight = WinFormsTextMeasurer.MeasureSize(
                editor.FontFamily, Media.FontStyle.Normal, Media.FontWeight.Normal, size, "_", useTextRendererPadding: true).Height;
            int graphicsHeight = WinFormsGraphicsTextMeasurer.GetFontHeight(
                editor.FontFamily, Media.FontStyle.Normal, Media.FontWeight.Normal, size);
            view.DefaultLineHeight.Should().BeApproximately(Math.Max(textHeight, graphicsHeight) + 1, 0.001);
            margin.Bounds.Width.Should().BeGreaterThan(width);
            margin.Bounds.Width.Should().BeApproximately(view.DefaultLineHeight + 6, 0.001);
            margin.GetAvatarPixelSize(0).Should().Be(before);
            margin.GetAvatarPixelSize(1).Should().BeNull();
            control.BlameFile.TextEditor.FontSize.Should().Be(fileSize);
            _ = provider.DidNotReceiveWithAnyArgs().GetAvatarAsync(default!, default, default);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public async Task BlameControl_should_load_one_avatar_request_per_email_and_render_each_commit_run()
    {
        bool originalShowAvatar = AppSettings.BlameShowAuthorAvatar;
        BlameControl? control = null;
        try
        {
            AppSettings.BlameShowAuthorAvatar.Value = true;
            InitialsAvatarProvider imageProvider = new();
            IAvatarProvider provider = Substitute.For<IAvatarProvider>();
            provider.GetAvatarAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
                .Returns(call => imageProvider.GetAvatarAsync(
                    call.ArgAt<string>(0),
                    call.ArgAt<string?>(1),
                    call.ArgAt<int>(2)));

            control = new BlameControl(provider);
            GitBlameCommit firstCommit = _gitBlameLine.Commit;
            GitBlameCommit secondCommit = CreateCommitWithAuthorTime(DateTime.Now);
            BlameControlTestSupport.Accessor accessor = control.GetBlameTestAccessor();
            accessor.SetBlame(new GitBlame(
            [
                _gitBlameLine,
                new GitBlameLine(firstCommit, 2, 2, "line2"),
                new GitBlameLine(secondCommit, 3, 3, "line3"),
            ]));

            (string gutter, _, List<GitBlameEntry> entries) = accessor.BuildBlameContents("fileName.txt");
            await accessor.LoadAvatarsAsync(entries);

            int avatarSize = Math.Max(1, (int)Math.Ceiling(control.BlameAuthor.TextEditor.FontSize) + 1);
            _ = provider.Received(1).GetAvatarAsync("author1@mail.fake", "author1", avatarSize);
            entries[0].Avatar.Should().NotBeNull();
            entries[1].Avatar.Should().BeNull("continuation lines keep the original empty avatar slot");
            entries[2].Avatar.Should().NotBeNull();
        }
        finally
        {
            control?.CancelBackgroundTasks();
            AppSettings.BlameShowAuthorAvatar.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public async Task BlameAuthorMargin_should_reject_stale_avatars_and_clear_owned_images()
    {
        BlameAuthorMargin margin = new(new Avalonia.Media.Typeface("Segoe UI"), 9);
        byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync("author1@mail.fake", "author1", margin.LineHeight))!;
        GitBlameEntry entry = new() { AgeBucketColor = Color.Green };

        int staleVersion = margin.Initialize("first", [entry], showAvatars: true);
        int currentVersion = margin.Initialize("second", [new GitBlameEntry { AgeBucketColor = Color.Green }], showAvatars: true);

        margin.SetAvatar(0, imageData, staleVersion);
        margin.GetAvatarPixelSize(0).Should().BeNull();

        margin.SetAvatar(0, imageData, currentVersion);
        margin.GetAvatarPixelSize(0).Should().Be(new Avalonia.PixelSize(margin.LineHeight, margin.LineHeight));

        margin.Clear();
        margin.GetAvatarPixelSize(0).Should().BeNull();
    }

    [AvaloniaTest]
    public void BuildBlameContents_should_omit_avatar_and_age_entries_when_avatars_are_disabled()
    {
        bool originalShowAvatar = AppSettings.BlameShowAuthorAvatar;
        try
        {
            AppSettings.BlameShowAuthorAvatar.Value = false;
            BlameControl control = new();
            BlameControlTestSupport.Accessor accessor = control.GetBlameTestAccessor();
            accessor.SetBlame(new GitBlame([_gitBlameLine]));

            (string gutter, string body, List<GitBlameEntry> entries) = accessor.BuildBlameContents("fileName.txt");

            gutter.Should().NotBeEmpty("the separate author viewer remains visible");
            body.Should().Contain("line1");
            entries.Should().BeEmpty("WinForms hides the avatar margin and its age marker together");
        }
        finally
        {
            AppSettings.BlameShowAuthorAvatar.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public void BlameControl_should_resolve_age_and_highlight_colors_per_theme()
    {
        (IReadOnlyList<Color> Ages, Color Highlight) light = GetThemeColors(ThemeVariant.Light);
        (IReadOnlyList<Color> Ages, Color Highlight) dark = GetThemeColors(ThemeVariant.Dark);

        light.Ages.Should().HaveCount(7);
        dark.Ages.Should().HaveCount(7);
        light.Ages[0].Should().Be(Color.FromArgb(247, 252, 245));
        light.Ages[6].Should().Be(Color.FromArgb(0, 68, 27));
        dark.Ages[0].Should().Be(Color.FromArgb(38, 58, 44));
        dark.Ages[6].Should().Be(Color.FromArgb(120, 227, 145));
        light.Highlight.Should().Be(Color.FromArgb(227, 227, 227));
        dark.Highlight.Should().Be(Color.FromArgb(65, 65, 65));
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task BlameControl_should_render_the_active_palette_in_both_editors_and_the_age_gutter(bool dark)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = true;
        GitRevision revision = new(ObjectId.Random());
        GitBlame blame = new(
        [
            _gitBlameLine,
            new GitBlameLine(CreateCommitWithAuthorTime(DateTime.Now), 2, 2, "other commit"),
            new GitBlameLine(_gitBlameLine.Commit, 3, 3, "same commit again"),
        ]);
        IGitModule module = Substitute.For<IGitModule>();
        module.Blame("file.txt", revision.Guid, Encoding.UTF8, null, Arg.Any<CancellationToken>()).Returns(blame);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>()).Returns(Task.FromResult<byte[]?>(null));
        using BlameControl control = new(provider) { UICommandsSource = source };
        control.HideCommitInfo();
        Window window = new()
        {
            Width = 700,
            Height = 360,
            Content = control,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            window.Show();
            await control.LoadBlameAsync(revision, null, "file.txt", null, null, null, Encoding.UTF8,
                joinableTaskFactory: ThreadHelper.JoinableTaskFactory);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TextView authorView = control.BlameAuthor.TextEditor.TextArea.TextView;
            TextView fileView = control.BlameFile.TextEditor.TextArea.TextView;
            Media.Color oldest = Media.Color.Parse(dark ? "#263A2C" : "#F7FCF5");
            Media.Color newest = Media.Color.Parse(dark ? "#78E391" : "#00441B");
            Media.Color highlight = Media.Color.Parse(dark ? "#414141" : "#E3E3E3");
            BlameAuthorMargin margin = control.BlameAuthor.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
            ReadDrawings(margin.Render).Where(item => item.Geometry!.Bounds.Width == 4)
                .Select(item => ((Media.ISolidColorBrush)item.Brush!).Color)
                .Should().Equal(oldest, newest, oldest);

            Avalonia.Point firstLine = fileView.TranslatePoint(new Avalonia.Point(20, 5), window)!.Value;
            window.MouseMove(firstLine);
            Dispatcher.UIThread.RunJobs();
            foreach (TextView view in new[] { authorView, fileView })
            {
                GitUI.Compat.HighlightBackgroundRenderer renderer = view.BackgroundRenderers.OfType<GitUI.Compat.HighlightBackgroundRenderer>().Single();
                Media.GeometryDrawing[] highlights = ReadDrawings(context => renderer.Draw(view, context));
                highlights.Select(item => ((Media.ISolidColorBrush)item.Brush!).Color).Should().Equal(highlight, highlight);
                highlights.Select(item => item.Geometry!.Bounds.Y).Should().Equal(
                    view.GetVisualTopByDocumentLine(1) - view.ScrollOffset.Y,
                    view.GetVisualTopByDocumentLine(3) - view.ScrollOffset.Y);
            }
        }
        finally
        {
            window.Close();
        }

        static Media.GeometryDrawing[] ReadDrawings(Action<Media.DrawingContext> draw)
        {
            Media.DrawingGroup group = new();
            using (Media.DrawingContext context = group.Open())
            {
                draw(context);
            }

            return [.. group.Children.OfType<Media.GeometryDrawing>()];
        }
    }

    [AvaloniaTest]
    public void BlameControl_splitters_should_restore_the_commit_height_and_resizable_author_width()
    {
        Dictionary<string, string?> values = [];
        IConfigValueStore store = Substitute.For<IConfigValueStore>();
        store.GetValue(Arg.Any<string>()).Returns(call => values.GetValueOrDefault(call.Arg<string>()));
        store.When(config => config.SetValue(Arg.Any<string>(), Arg.Any<string?>()))
            .Do(call => values[call.ArgAt<string>(0)] = call.ArgAt<string?>(1));
        SettingsSource settings = new SettingsSource<IConfigValueStore>(store);

        BlameControl first = new() { Name = nameof(BlameControl) };
        Window firstWindow = new() { Width = 800, Height = 600, Content = first };
        firstWindow.Show();
        try
        {
            SplitterManager manager = new(settings);
            first.InitSplitterManager(new NestedSplitterManager(manager, "revisionDiff"));
            manager.RestoreSplitters();
            Dispatcher.UIThread.RunJobs();
            firstWindow.UpdateLayout();
            Grid top = first.GetBlameTestAccessor().SplitContainer;
            Grid author = first.FindControl<Grid>("splitContainer2")!;
            DragSplitter(top, columns: false, distance: 120);
            DragSplitter(author, columns: true, distance: 140);
            manager.SaveSplitters();
        }
        finally
        {
            firstWindow.Close();
        }

        values["revisionDiff.BlameControl.splitContainer1_Distance"].Should().Be("120");
        values["revisionDiff.BlameControl.splitContainer2_Distance"].Should().Be("140");

        BlameControl restored = new() { Name = nameof(BlameControl) };
        SplitterManager restoredManager = new(settings);
        restored.InitSplitterManager(new NestedSplitterManager(restoredManager, "revisionDiff"));
        Window restoredWindow = new() { Width = 800, Height = 600, Content = restored };
        restoredWindow.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            restoredWindow.UpdateLayout();
            restoredManager.RestoreSplitters();
            Dispatcher.UIThread.RunJobs();
            restoredWindow.UpdateLayout();
            restored.GetBlameTestAccessor().SplitContainer.RowDefinitions[0].Height.Should().Be(new GridLength(120));
            restored.GetBlameTestAccessor().AuthorMarginWidth.Should().Be(140);
        }
        finally
        {
            restoredWindow.Close();
        }

        BlameControl embedded = new() { Name = nameof(BlameControl) };
        embedded.HideCommitInfo();
        SplitterManager embeddedManager = new(settings);
        embedded.InitSplitterManager(new NestedSplitterManager(embeddedManager, "revisionDiff"));
        embeddedManager.RestoreSplitters();

        embedded.GetBlameTestAccessor().SplitContainer.RowDefinitions[0].Height.Should().Be(new GridLength(0),
            "restoring a standalone Blame splitter must not reveal blank commit-info space in RevisionDiffControl");

        void DragSplitter(Grid grid, bool columns, double distance)
        {
            GridSplitter handle = grid.Children.OfType<GridSplitter>().Single();
            Avalonia.Point start = handle.TranslatePoint(new Avalonia.Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), firstWindow)!.Value;
            double current = columns ? grid.ColumnDefinitions[0].ActualWidth : grid.RowDefinitions[0].ActualHeight;
            Avalonia.Point end = start + (columns ? new Avalonia.Vector(distance - current, 0) : new Avalonia.Vector(0, distance - current));
            firstWindow.MouseMove(start);
            firstWindow.MouseDown(start, Avalonia.Input.MouseButton.Left);
            firstWindow.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
            firstWindow.MouseUp(end, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            firstWindow.UpdateLayout();
        }
    }

    private static (IReadOnlyList<Color> Ages, Color Highlight) GetThemeColors(ThemeVariant theme)
    {
        BlameControl control = new();
        Window window = new()
        {
            RequestedThemeVariant = theme,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            BlameControlTestSupport.Accessor accessor = control.GetBlameTestAccessor();
            return (accessor.GetAgeBucketGradientColors(), accessor.GetCommitHighlightColor());
        }
        finally
        {
            window.Close();
        }
    }

    private static GitBlameCommit CreateCommitWithAuthorTime(DateTime authorTime)
    {
        return new GitBlameCommit(
            ObjectId.Random(),
            "author1",
            "author1@mail.fake",
            authorTime,
            "authorTimeZone",
            "committer1",
            "committer1@authormail.com",
            authorTime,
            "committerTimeZone",
            "test summary",
            "fileName.txt");
    }
}
