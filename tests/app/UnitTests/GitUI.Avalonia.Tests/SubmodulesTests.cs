using System.ComponentModel.Design;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SubmodulesDialog;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SubmodulesTests
{
    private static readonly ObjectId CommitId = ObjectId.Parse("1111111111111111111111111111111111111111");

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormSubmodules_should_construct_and_display_the_selected_submodule()
    {
        FormSubmodules form = new();
        form.FindControl<Control>("groupBox1")!.Classes.Should().Contain("gitextensions-native-group-border");
        GitSubmoduleInfo first = new(
            "first",
            "externals/first",
            "https://example.com/first.git",
            CommitId,
            "main",
            isInitialized: true,
            isUpToDate: true);
        GitSubmoduleInfo second = new(
            "second",
            "externals/second",
            "https://example.com/second.git",
            CommitId,
            "stable",
            isInitialized: true,
            isUpToDate: false);

        FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetModules([first, second], second.LocalPath);

        accessor.Submodules.ItemCount.Should().Be(2);
        accessor.Submodules.SelectedItem.Should().BeSameAs(second);
        accessor.Name.Text.Should().Be(second.Name);
        accessor.RemotePath.Text.Should().Be(second.RemotePath);
        accessor.LocalPath.Text.Should().Be(second.LocalPath);
        accessor.Commit.Text.Should().Be(CommitId.ToString());
        accessor.Branch.Text.Should().Be(second.Branch);
        accessor.Status.Text.Should().Be("Modified");
        accessor.Remove.IsEnabled.Should().BeTrue();
        accessor.Pull.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormAddSubmodule_should_derive_the_local_path_from_the_remote()
    {
        FormAddSubmodule form = new();
        ComboBox directory = form.FindControl<ComboBox>("Directory")!;

        directory.Text = "https://github.com/AvaloniaUI/Avalonia.git";

        form.FindControl<TextBox>("LocalPath")!.Text.Should().Be("Avalonia");
    }

    [AvaloniaTest]
    public void FormAddSubmodule_should_update_the_local_path_when_editing_a_selected_remote()
    {
        FormAddSubmodule form = new();
        ComboBox directory = form.FindControl<ComboBox>("Directory")!;
        directory.ItemsSource = new[] { "https://example.invalid/previous.git" };
        form.Show();
        try
        {
            directory.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            TextBox localPath = form.FindControl<TextBox>("LocalPath")!;
            localPath.Text.Should().Be("previous");
            TextBox editor = directory.GetVisualDescendants().OfType<TextBox>()
                .Single(control => control.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            form.KeyTextInput("https://example.invalid/replacement.git");
            Dispatcher.UIThread.RunJobs();

            editor.Text.Should().Be("https://example.invalid/replacement.git");
            localPath.Text.Should().Be("replacement");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accept")]
    [TestCase("blocked local edit")]
    [TestCase("blocked remote edit")]
    [TestCase("blocked second browse")]
    [TestCase("close")]
    public void FormAddSubmodule_should_block_draft_input_during_folder_selection(string outcome)
    {
        using GitModuleTestHelper repository = new("submodule-current-folder");
        string folderPath = Path.Combine(repository.Module.WorkingDir, "picked repo");
        Directory.CreateDirectory(folderPath);
        Uri folderUri = new(folderPath);
        IStorageFolder folder = Substitute.For<IStorageFolder>();
        folder.Path.Returns(folderUri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFolderFromPathAsync(folderPath).Returns(folder);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormAddSubmodule form = new(commands);
        form.AcceptButton.Should().BeNull();
        form.FindControl<Button>("Add")!.IsDefault.Should().BeFalse();
        form.Show();
        ComboBox remote = form.FindControl<ComboBox>("Directory")!;
        TextBox local = form.FindControl<TextBox>("LocalPath")!;
        const string oldRemote = "https://example.invalid/previous.git";
        remote.ItemsSource = new[] { oldRemote };
        remote.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        local.Text = "custom target";

        int requests = 0;
        storage.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(_ =>
        {
            EditDraft();
            return Task.FromResult<IReadOnlyList<IStorageFolder>>([folder]);
        });

        form.FindControl<Button>("Browse")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        requests.Should().Be(1);
        remote.Text.Should().Be(outcome == "close" ? oldRemote : folderPath);
        local.Text.Should().Be(outcome == "close" ? "custom target" : "picked repo");

        void EditDraft()
        {
            if (++requests != 1)
            {
                return;
            }

            switch (outcome)
            {
                case "blocked local edit":
                    form.TypeText(local, "edited target");
                    local.Text.Should().Be("custom target");
                    break;
                case "blocked remote edit":
                    form.TypeText(remote, "https://example.invalid/replacement.git");
                    remote.Text.Should().Be(oldRemote);
                    break;
                case "blocked second browse":
                    form.ClickControl(form.FindControl<Button>("Browse")!);
                    break;
                case "close":
                    form.Close();
                    break;
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Submodule_branch_picker_should_cancel_obsolete_lookups_and_keep_the_new_draft(bool close)
    {
        using AppSettingsTestScope scope = new();
        const string previous = "previous-repository";
        const string current = "current-repository";
        const string previousArguments = "ls-remote --heads \"previous-repository\"";
        const string currentArguments = "ls-remote --heads \"current-repository\"";
        const string draft = "typed-branch";
        using ManualResetEventSlim releasePrevious = new();
        TaskCompletionSource<(CancellationToken Token, bool OnDispatcher)> previousStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource previousReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        MockExecutable replies = new();
        using IDisposable previousOutput = replies.StageOutput(previousArguments, $"{CommitId}\trefs/heads/obsolete\n");
        using IDisposable? currentOutput = close ? null : replies.StageOutput(currentArguments, $"{CommitId}\trefs/heads/active\n");
        IExecutable stagedReplies = replies;
        IExecutable executable = Substitute.For<IExecutable>();
        executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ArgumentString arguments = call.ArgAt<ArgumentString>(0);
                CancellationToken token = call.ArgAt<CancellationToken>(7);
                bool previousRequest = arguments.ToString() == previousArguments;
                try
                {
                    if (previousRequest)
                    {
                        previousStarted.TrySetResult((token, Dispatcher.UIThread.CheckAccess()));
                        releasePrevious.Wait(TimeSpan.FromSeconds(5));
                    }

                    return stagedReplies.Start(arguments, redirectOutput: true, outputEncoding: call.ArgAt<Encoding?>(4), cancellationToken: token);
                }
                finally
                {
                    if (previousRequest)
                    {
                        previousReturned.TrySetResult();
                    }
                }
            });
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(executable);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormAddSubmodule form = new(commands);
        ComboBox directory = form.FindControl<ComboBox>("Directory")!;
        ComboBox branches = form.FindControl<ComboBox>("Branch")!;
        form.Show();
        try
        {
            directory.Text = previous;
            branches.IsDropDownOpen = true;
            (CancellationToken token, bool onDispatcher) = await previousStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            onDispatcher.Should().BeFalse();
            token.CanBeCanceled.Should().BeTrue();
            branches.Text = draft;

            if (close)
            {
                form.Close();
                token.IsCancellationRequested.Should().BeTrue();
                branches.ItemCount.Should().Be(0);
            }
            else
            {
                directory.Text = current;
                token.IsCancellationRequested.Should().BeTrue();
                branches.IsDropDownOpen = false;
                branches.IsDropDownOpen = true;
                await WaitUntilAsync(() => branches.Items.OfType<string>().Contains("active"));
                branches.Text.Should().Be(draft);
                branches.Items.Should().ContainSingle().Which.Should().Be("active");
            }

            releasePrevious.Set();
            await previousReturned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            branches.Items.Should().NotContain("obsolete");
        }
        finally
        {
            releasePrevious.Set();
            if (previousStarted.Task.IsCompleted)
            {
                await previousReturned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormAddSubmodule_should_keep_the_entered_paths_after_rejection_and_retry()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper parent = new("submodule-target");
        parent.Module.GitExecutable.RunCommand("commit --allow-empty -m initial").Should().BeTrue();
        string sourceRoot = Path.Combine(parent.TemporaryPath, "submodule-inputs");
        const string sourceName = "submodule source";
        string sourceDirectory = Path.Combine(sourceRoot, sourceName);
        const string localPath = "deps/custom";
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormAddSubmodule form = new(new GitUICommands(services, parent.Module));
        List<FormProcess> processes = [];
        bool repeatedAdd = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processes.Add(process);
                if (processes.Count == 2)
                {
                    repeatedAdd = true;
                    form.ClickControl(form.FindControl<Button>("Add")!);
                }

                Button ok = process.FindControl<Button>("Ok")!;
                ok.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                    {
                        Dispatcher.UIThread.Post(process.Close);
                    }
                };
                if (ok.IsEnabled && process.ErrorOccurred())
                {
                    Dispatcher.UIThread.Post(process.Close);
                }
            }
        });

        string? allowedProtocols = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");
        try
        {
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
            form.Show();
            ComboBox directory = form.FindControl<ComboBox>("Directory")!;
            TextBox local = form.FindControl<TextBox>("LocalPath")!;
            Button add = form.FindControl<Button>("Add")!;
            form.TypeText(directory, sourceDirectory);
            form.ClickControl(local);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(localPath);

            Dispatcher.UIThread.RunJobs();
            form.ClickControl(add);

            processes.Should().ContainSingle().Which.ErrorOccurred().Should().BeTrue();
            directory.Text.Should().Be(sourceDirectory);
            local.Text.Should().Be(localPath);
            form.IsVisible.Should().BeTrue();
            File.Exists(Path.Combine(parent.Module.WorkingDir, ".gitmodules")).Should().BeFalse();

            Directory.CreateDirectory(sourceDirectory);
            parent.Module.GitExecutable.RunCommand($"init --quiet {sourceDirectory.Quote()}").Should().BeTrue();
            GitModule source = new(services.GetRequiredService<IGitExecutorProvider>(), sourceDirectory);
            source.SetSetting("user.name", "Avalonia Test");
            source.SetSetting("user.email", "avalonia@example.com");
            source.GitExecutable.RunCommand("commit --allow-empty -m initial").Should().BeTrue();
            form.ClickControl(add);

            repeatedAdd.Should().BeTrue();
            processes.Should().HaveCount(2);
            Directory.Exists(Path.Combine(parent.Module.WorkingDir, "deps", "late")).Should().BeFalse();
            processes[1].ErrorOccurred().Should().BeFalse();
            form.IsVisible.Should().BeFalse();
            parent.Module.GitExecutable.GetOutput("config --file .gitmodules --get submodule.deps/custom.path").Trim().Should().Be(localPath);
            using FormSubmodules reopened = new(new GitUICommands(services, parent.Module));
            reopened.Show();
            try
            {
                FormSubmodulesTestSupport.Accessor controls = reopened.GetTestAccessor();
                await WaitUntilAsync(() => controls.Submodules.ItemCount == 1 && controls.Submodules.ContainerFromIndex(0) is not null);
                reopened.ClickControl(controls.Submodules.ContainerFromIndex(0)!);
                controls.LocalPath.Text.Should().Be(localPath);
                Path.GetFullPath(controls.RemotePath.Text!).Should().Be(Path.GetFullPath(sourceDirectory));
                controls.Commit.Text.Should().Be(source.GetCurrentCheckout().ToString());
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", allowedProtocols);
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormSubmodules_should_restore_before_opened_and_save_before_close_is_cancelled()
    {
        using AppSettingsTestScope settings = new();
        AppSettingsPath splitterSettings = new("FormSubmodules");
        splitterSettings.SetInt("splitContainer1_Dpi", 96);
        splitterSettings.SetInt("splitContainer1_Size", 600);
        splitterSettings.SetInt("splitContainer1_Distance", 247);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormSubmodules form = new(commands);
        Grid splitContainer = form.FindControl<Grid>("splitContainer1")!;
        double? distanceWhenOpened = null;
        int? distanceWhenClosing = null;
        bool cancel = true;
        form.Opened += (_, _) => distanceWhenOpened = splitContainer.ColumnDefinitions[0].Width.Value;
        form.Closing += (_, e) =>
        {
            distanceWhenClosing = splitterSettings.GetInt("splitContainer1_Distance");
            e.Cancel = cancel;
        };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            splitContainer.ColumnDefinitions[0].Width = new GridLength(281);
            form.UpdateLayout();
            form.Close();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            distanceWhenOpened.Should().Be(247, "the original restores its splitter in Load before Shown");
            distanceWhenClosing.Should().Be(281, "the source saves before the close event can cancel");
            form.IsVisible.Should().BeTrue("cancelling the close leaves the dialog open");
        }
        finally
        {
            cancel = false;
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormSubmodules_should_load_submodules_without_blocking_the_UI_thread()
    {
        GitSubmoduleInfo submodule = new(
            "first",
            "externals/first",
            "https://example.com/first.git",
            CommitId,
            "main",
            isInitialized: true,
            isUpToDate: true);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns([submodule]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSubmodules form = new(commands);
        form.Show();
        try
        {
            FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 1);

            accessor.Submodules.SelectedItem.Should().BeSameAs(submodule);
            accessor.Name.Text.Should().Be(submodule.Name);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormSubmodules_should_publish_completed_rows_while_remaining_modules_load()
    {
        GitSubmoduleInfo first = new("first", "externals/first", "https://example.invalid/first.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);
        GitSubmoduleInfo second = new("second", "externals/second", "https://example.invalid/second.git",
            CommitId, "main", isInitialized: true, isUpToDate: false);
        using ManualResetEventSlim releaseSecond = new();
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns(_ => Enumerate());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormSubmodules form = new(commands);
        form.Show();
        try
        {
            FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 1);
            accessor.Submodules.SelectedItem.Should().BeSameAs(first);
            accessor.Name.Text.Should().Be(first.Name);

            releaseSecond.Set();
            await WaitUntilAsync(() => accessor.Submodules.ItemCount == 2);
            accessor.Submodules.SelectedItem.Should().BeSameAs(first);
        }
        finally
        {
            releaseSecond.Set();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            form.Close();
        }

        IEnumerable<IGitSubmoduleInfo?> Enumerate()
        {
            try
            {
                yield return first;
                releaseSecond.Wait();
                yield return second;
            }
            finally
            {
                finished.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Submodule_refresh_should_only_restore_its_previous_selection_if_the_user_has_not_selected_another_row(bool selectDuringRefresh)
    {
        using AppSettingsTestScope settings = new();
        GitSubmoduleInfo previous = CreateSubmodule("previous");
        GitSubmoduleInfo refreshedPrevious = CreateSubmodule("previous");
        GitSubmoduleInfo first = CreateSubmodule("first");
        GitSubmoduleInfo alternative = CreateSubmodule("alternative");
        using ManualResetEventSlim releasePrevious = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));

        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns(_ => [previous], _ => EnumerateRefresh());
        IGitModule submodule = Substitute.For<IGitModule>();
        module.GetSubmodule(previous.LocalPath).Returns(submodule);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommands pullCommands = Substitute.For<IGitUICommands>();
        commands.WithGitModule(submodule).Returns(pullCommands);
        using FormSubmodules form = new(commands);
        FormSubmodulesTestSupport.Accessor controls = form.GetTestAccessor();
        form.Show();
        try
        {
            await WaitUntilAsync(() => controls.Submodules.ItemCount == 1 && form.Cursor is null);
            controls.Submodules.SelectedItem.Should().BeSameAs(previous);

            form.FindControl<Button>("Pull")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pullCommands.Received(1).StartPullDialog(form);
            await WaitUntilAsync(() => controls.Submodules.ItemCount == 2);
            controls.Submodules.SelectedItem.Should().BeSameAs(first);
            if (selectDuringRefresh)
            {
                controls.Submodules.SelectedItem = alternative;
            }

            releasePrevious.Set();
            await WaitUntilAsync(() => controls.Submodules.ItemCount == 3 && form.Cursor is null);

            GitSubmoduleInfo expected = selectDuringRefresh ? alternative : refreshedPrevious;
            controls.Submodules.SelectedItem.Should().BeSameAs(expected);
            controls.LocalPath.Text.Should().Be(expected.LocalPath);
        }
        finally
        {
            releasePrevious.Set();
            form.Close();
        }

        static GitSubmoduleInfo CreateSubmodule(string name) => new(
            name, $"externals/{name}", $"https://example.invalid/{name}.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);

        IEnumerable<IGitSubmoduleInfo?> EnumerateRefresh()
        {
            yield return first;
            yield return alternative;
            releasePrevious.Wait(deadline.Token);
            yield return refreshedPrevious;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormSubmodules_should_discard_rows_from_a_superseded_or_closed_load(bool close)
    {
        GitSubmoduleInfo first = new("first", "externals/first", "https://example.invalid/first.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);
        GitSubmoduleInfo stale = new("stale", "externals/stale", "https://example.invalid/stale.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);
        GitSubmoduleInfo current = new("current", "externals/current", "https://example.invalid/current.git",
            CommitId, "main", isInitialized: true, isUpToDate: true);
        using ManualResetEventSlim releaseStale = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource oldLoadFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.GetSubmodulesInfo().Returns(_ => EnumerateOldLoad(), _ => [current]);
        IGitModule submodule = Substitute.For<IGitModule>();
        module.GetSubmodule(first.LocalPath).Returns(submodule);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitUICommands pullCommands = Substitute.For<IGitUICommands>();
        commands.WithGitModule(submodule).Returns(pullCommands);
        using FormSubmodules form = new(commands);
        FormSubmodulesTestSupport.Accessor controls = form.GetTestAccessor();
        form.Show();
        try
        {
            await WaitUntilAsync(() => ReferenceEquals(controls.Submodules.SelectedItem, first));
            if (close)
            {
                form.Close();
            }
            else
            {
                form.FindControl<Button>("Pull")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                pullCommands.Received(1).StartPullDialog(form);
                await WaitUntilAsync(() => ReferenceEquals(controls.Submodules.SelectedItem, current));
            }

            releaseStale.Set();
            await oldLoadFinished.Task.WaitAsync(deadline.Token);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            controls.Submodules.Items.Cast<IGitSubmoduleInfo>().Should().Equal(close ? first : current);
            form.Cursor.Should().BeNull();
        }
        finally
        {
            releaseStale.Set();
            await oldLoadFinished.Task.WaitAsync(deadline.Token);
            if (form.IsVisible)
            {
                form.Close();
            }
        }

        IEnumerable<IGitSubmoduleInfo?> EnumerateOldLoad()
        {
            try
            {
                yield return first;
                releaseStale.Wait(deadline.Token);
                yield return stale;
            }
            finally
            {
                oldLoadFinished.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("selection changed")]
    [TestCase("malformed config")]
    [TestCase("canceled")]
    [TestCase("closed")]
    public async Task FormSubmodules_should_remove_only_the_confirmed_submodule_after_validating_its_config(string outcome)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        using GitModuleTestHelper sourceRepository = new("submodule-removal-source");
        sourceRepository.Module.GitExecutable.RunCommand("commit --allow-empty -m seed").Should().BeTrue();
        string sourcePath = Path.TrimEndingDirectorySeparator(sourceRepository.Module.WorkingDir);
        using GitModuleTestHelper repository = new("submodule-removal");
        GitModule module = repository.Module;
        const string firstName = "first-module";
        const string secondName = "second-module";
        const string firstPath = "modules/first";
        const string secondPath = "modules/second";
        AddGitlink(firstName, firstPath);
        AddGitlink(secondName, secondPath);
        module.StageFile(".gitmodules");
        module.GitExecutable.RunCommand("commit -m submodules").Should().BeTrue();
        module.GetSubmodulesInfo().Should().HaveCount(2);

        string configPath = Path.Join(module.WorkingDir, ".gitmodules");
        string originalConfig = File.ReadAllText(configPath);
        string malformedConfig = originalConfig + "\n[malformed\n";
        using ServiceContainer services = new();
        using FormSubmodules form = new(new GitUICommands(services, module));
        FormSubmodulesTestSupport.Accessor accessor = form.GetTestAccessor();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new AssertionException("The shim message host is required for the actual confirmation.");
        object? previousHost = host.GetValue(null);
        int confirmations = 0;
        List<string> warnings = [];
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            Button? ok = dialog.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => Equals(button.Content, "OK"));
            if (ok is not null)
            {
                warnings.Add(dialog.Title!);
                dialog.ClickControl(ok);
                return;
            }

            confirmations++;
            if (outcome == "selection changed")
            {
                accessor.Submodules.SelectedItem = accessor.Submodules.Items.Cast<IGitSubmoduleInfo>()
                    .Single(item => item.Name == secondName);
            }
            else if (outcome == "malformed config")
            {
                File.WriteAllText(configPath, malformedConfig);
            }

            dialog.AnswerMessageBox(outcome != "canceled");
            if (outcome == "closed")
            {
                form.Close();
            }
        });

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(new ClassicDesktopStyleApplicationLifetime());
            form.Show();
            Dispatcher.UIThread.RunJobs();
            using CancellationTokenSource loadDeadline = new(TimeSpan.FromSeconds(30));
            await ThreadHelper.JoinPendingOperationsAsync(loadDeadline.Token).WaitAsync(loadDeadline.Token);
            accessor.Submodules.ItemCount.Should().Be(2);
            accessor.Submodules.SelectedItem = accessor.Submodules.Items.Cast<IGitSubmoduleInfo>()
                .Single(item => item.Name == firstName);
            accessor.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            confirmations.Should().Be(1);
            form.IsVisible.Should().Be(outcome != "closed");
            module.GitExecutable.GetOutput($"ls-files -- {secondPath}").Trim().Should().Be(secondPath);
            bool removed = outcome == "selection changed";
            module.GitExecutable.GetOutput($"ls-files -- {firstPath}").Trim().Should().Be(removed ? "" : firstPath);
            ExecutionResult firstUrl = module.GitExecutable.Execute($"config --get submodule.{firstName}.url", throwOnErrorExit: false);
            firstUrl.ExitCode.Should().Be(removed ? 1 : 0);
            firstUrl.StandardOutput.Trim().Should().Be(removed ? "" : $"./local-{firstName}");
            module.GitExecutable.GetOutput($"config --get submodule.{secondName}.url").Trim().Should().Be($"./local-{secondName}");
            if (removed)
            {
                File.ReadAllText(configPath).Should().Contain(secondPath).And.NotContain(firstPath);
                warnings.Should().BeEmpty();
            }
            else
            {
                File.ReadAllText(configPath).Should().Be(outcome == "malformed config" ? malformedConfig : originalConfig);
                if (outcome == "malformed config")
                {
                    warnings.Should().ContainSingle().Which.Should().Be(ResourceManager.TranslatedStrings.GeneralGitConfigExceptionCaption);
                }
                else
                {
                    warnings.Should().BeEmpty();
                }
            }
        }
        finally
        {
            try
            {
                form.Close();
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            }
            finally
            {
                host.SetValue(null, previousHost);
            }
        }

        void AddGitlink(string name, string path)
        {
            module.GitExecutable.RunCommand($"""-c protocol.file.allow=always submodule add --name {name} "{sourcePath}" {path}""").Should().BeTrue();
            module.SetSetting($"submodule.{name}.url", $"./local-{name}");
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("SynchronizeSubmodule", "sync", false)]
    [TestCase("UpdateSubmodule", "update", false)]
    [TestCase("SynchronizeSubmodule", "sync", true)]
    [TestCase("UpdateSubmodule", "update", true)]
    public async Task FormSubmodules_should_hold_one_Git_operation_until_its_native_dialog_returns(string buttonName, string verb, bool close)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        using GitModuleTestHelper repository = new("submodule-manager-process");
        repository.Module.GitExecutable.RunCommand("commit --quiet --allow-empty -m initial").Should().BeTrue();
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormSubmodules form = new(new GitUICommands(services, repository.Module));
        Button command = form.FindControl<Button>(buttonName)!;
        Button other = form.FindControl<Button>(verb == "sync" ? "UpdateSubmodule" : "SynchronizeSubmodule")!;
        List<string?> launched = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormProcess process)
            {
                return;
            }

            launched.Add(process.ProcessArguments);
            if (launched.Count == 1)
            {
                form.ClickControl(other);
                if (close)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        process.Close();
                        form.Close();
                    });
                }
            }
        });

        form.Show();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(command);

        launched.Should().ContainSingle().Which.Should().Contain($"submodule {verb}");
        form.IsVisible.Should().Be(!close);
        if (!close)
        {
            form.ClickControl(other);
            launched.Should().HaveCount(2);
            launched[1].Should().Contain(verb == "sync" ? "submodule update" : "submodule sync");
        }

        form.Close();
        await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormSubmodules_should_keep_the_approved_checkout_during_a_pull(bool close)
    {
        using GitModuleTestHelper repository = new("submodule-manager-pull");
        IGitSubmoduleInfo reviewed = Substitute.For<IGitSubmoduleInfo>();
        reviewed.Name.Returns("reviewed");
        reviewed.LocalPath.Returns("modules/reviewed");
        IGitSubmoduleInfo later = Substitute.For<IGitSubmoduleInfo>();
        later.Name.Returns("later");
        later.LocalPath.Returns("modules/later");
        IGitModule root = Substitute.For<IGitModule>();
        root.WorkingDir.Returns(repository.Module.WorkingDir);
        root.GetSubmodulesInfo().Returns([reviewed, later]);
        IGitModule firstModule = Substitute.For<IGitModule>();
        IGitModule laterModule = Substitute.For<IGitModule>();
        root.GetSubmodule(reviewed.LocalPath).Returns(firstModule);
        root.GetSubmodule(later.LocalPath).Returns(laterModule);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(root);
        IGitUICommands firstCommands = Substitute.For<IGitUICommands>();
        IGitUICommands laterCommands = Substitute.For<IGitUICommands>();
        commands.WithGitModule(firstModule).Returns(firstCommands);
        commands.WithGitModule(laterModule).Returns(laterCommands);
        using FormSubmodules form = new(commands);
        FormSubmodulesTestSupport.Accessor controls = form.GetTestAccessor();
        firstCommands.StartPullDialog(form).Returns(_ =>
        {
            using InitializedTestForm pull = new() { Title = "Pull reviewed submodule" };
            Dispatcher.UIThread.Post(() =>
            {
                // A refresh can change the selection, but the modal blocks another physical Pull click.
                controls.Submodules.SelectedItem = later;
                form.ClickControl(controls.Pull);
                pull.Close();
                if (close)
                {
                    form.Close();
                }
            }, DispatcherPriority.ApplicationIdle);
            pull.ShowDialog(form);
            return true;
        });

        form.Show();
        await WaitUntilAsync(() => controls.Submodules.ItemCount == 2);
        controls.Submodules.SelectedItem = reviewed;
        Dispatcher.UIThread.RunJobs();

        form.ClickControl(controls.Pull);

        firstCommands.Received(1).StartPullDialog(form);
        laterCommands.DidNotReceive().StartPullDialog(Arg.Any<WinFormsShims.IWin32Window>());
        form.IsVisible.Should().Be(!close);
        if (!close)
        {
            await WaitUntilAsync(() => controls.Submodules.SelectedItem == later);
            form.ClickControl(controls.Pull);
            laterCommands.Received(1).StartPullDialog(form);
        }

        form.Close();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
    }

    [AvaloniaTest]
    public async Task FormSubmodules_should_accept_manager_closure_during_the_add_dialog()
    {
        using GitModuleTestHelper repository = new("submodule-manager-close-during-add");
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormSubmodules form = new(new GitUICommands(services, repository.Module));
        FormAddSubmodule? child = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormAddSubmodule add)
            {
                child = add;
                Dispatcher.UIThread.Post(() =>
                {
                    add.Close();
                    form.Close();
                });
            }
        });

        form.Show();
        form.FindControl<Button>("AddSubmodule")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        child.Should().NotBeNull();
        form.IsVisible.Should().BeFalse();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
    }

    [AvaloniaTest]
    public void Submodule_forms_should_use_the_existing_translation_keys_once()
    {
        FormSubmodules manager = new();
        FormAddSubmodule add = new();
        ITranslation translation = Substitute.For<ITranslation>();

        manager.AddTranslationItems(translation);
        manager.TranslateItems(translation);
        add.AddTranslationItems(translation);
        add.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "$this", "Text", "Submodules");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "AddSubmodule", "Text", "Add submodule");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "nameDataGridViewTextBoxColumn", "HeaderText", "Name");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "Status", "HeaderText", "Status");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "groupBox1", "Text", "Details");
        translation.Received(1).AddTranslationItem(nameof(FormSubmodules), "_removeSelectedSubmodule", "Text", "Are you sure you want remove the selected submodule?");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "$this", "Text", "Add submodule");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "Add", "Text", "Add");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "Browse", "Text", "Browse");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "chkForce", "Text", "Force");
        translation.Received(1).AddTranslationItem(nameof(FormAddSubmodule), "_remoteAndLocalPathRequired", "Text", "A remote path and local path are required");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        predicate().Should().BeTrue("the asynchronous submodule load should complete");
    }
}
