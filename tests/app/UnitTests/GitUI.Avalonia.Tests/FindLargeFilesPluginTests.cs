using System.ComponentModel.Design;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Plugins.FindLargeFiles;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Plugins;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FindLargeFilesPluginTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _previousDesktopLifetime;

    [OneTimeSetUp]
    public void SetUpDesktopLifetime()
    {
        _previousDesktopLifetime = TestAppBuilder.UseDesktopLifetime;
        TestAppBuilder.UseDesktopLifetime = true;
    }

    [OneTimeTearDown]
    public void RestoreDesktopLifetime() => TestAppBuilder.UseDesktopLifetime = _previousDesktopLifetime;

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
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.FindLargeFilesTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Find_large_files_form_should_construct_with_original_layout_and_translation_keys()
    {
        using FindLargeFilesForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(760);
        form.Height.Should().Be(421);
        form.FindControl<ListBox>("BranchesGrid").Should().NotBeNull();
        form.FindControl<ProgressBar>("pbRevisions")!.Height.Should().Be(27);
        form.FindControl<Button>("Delete")!.Width.Should().Be(75);
        form.FindControl<Button>("Cancel")!.Width.Should().Be(75);

        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "sHADataGridViewTextBoxColumn", "HeaderText", "SHA");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "pathDataGridViewTextBoxColumn", "HeaderText", "Path");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "CompressedSize", "HeaderText", "Compressed size");
        translation.Received(1).AddTranslationItem(
            nameof(FindLargeFilesForm), "dataGridViewCheckBoxColumn1", "HeaderText", "Delete");
    }

    [AvaloniaTest]
    public void Find_large_files_plugin_should_expose_its_embedded_icon()
    {
        FindLargeFilesPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("5AE20AB1-D677-46C5-ABDB-7874FF5A9296"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    public async Task Find_large_files_form_should_scan_repository_blobs()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        form.Show();
        try
        {
            ProgressBar progress = form.FindControl<ProgressBar>("pbRevisions")!;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (progress.IsVisible)
            {
                await Task.Delay(20, timeout.Token);
            }

            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject gitObject = grid.Items.Cast<GitObject>().Should().ContainSingle().Which;
            grid.SelectedIndex.Should().Be(0);
            form.UpdateLayout();
            Border highlight = grid.GetVisualDescendants().OfType<Border>()
                .Single(element => element.Classes.Contains("gitextensions-cell-highlight"));
            Grid.GetColumn(highlight).Should().Be(0);
            highlight.Background.Should().NotBeNull();
            ListBoxItem row = (ListBoxItem)grid.ContainerFromIndex(0)!;
            Grid header = form.FindControl<Border>("sHADataGridViewTextBoxColumn")!.Parent.Should().BeOfType<Grid>().Which;
            form.TryFindResource("GitExtensionsNativeListHeaderBackgroundBrush", form.ActualThemeVariant, out object? headerBrush).Should().BeTrue();
            header.Background.Should().BeSameAs(headerBrush);
            CheckBox delete = row.GetVisualDescendants().OfType<CheckBox>().Single();
            form.TryFindResource("GitExtensionsGridCheckBackgroundBrush", form.ActualThemeVariant, out object? checkBrush).Should().BeTrue();
            delete.Background.Should().BeSameAs(checkBrush);
            row.Focus();
            form.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            form.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            Grid.GetColumn(highlight).Should().Be(1);
            form.ClickControl(row.GetVisualDescendants().OfType<TextBlock>().Single(cell => cell.Text == gitObject.SHA));
            Grid.GetColumn(highlight).Should().Be(0);
            gitObject.Path.Should().Be("large.bin");
            gitObject.SizeInBytes.Should().Be(2048);
            gitObject.CommitCount.Should().Be(1);
            gitObject.LastCommitDate.Should().BeAfter(DateTime.MinValue);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Find_large_files_form_should_publish_rows_while_a_later_revision_is_still_scanning(bool cancel)
    {
        const string first = "1111111111111111111111111111111111111111";
        const string second = "2222222222222222222222222222222222222222";
        const string firstBlob = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string secondBlob = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        TaskCompletionSource<int> secondProcessMayExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondProcessStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IExecutable git = Substitute.For<IExecutable>();
        git.WorkingDir.Returns(_workingDirectory);
        git.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string args = call.ArgAt<ArgumentString>(0).ToString();
                if (args.StartsWith("rev-list", StringComparison.Ordinal))
                {
                    return CreateProcess($"{first}\n{second}\n");
                }

                if (args.StartsWith(new GitArgumentBuilder("show") { "-s" }.ToString() + " ", StringComparison.Ordinal))
                {
                    return CreateProcess("2026-01-01 00:00:00 +0000\n");
                }

                args.Should().StartWith("ls-tree");
                if (args.Contains(first, StringComparison.Ordinal))
                {
                    return CreateProcess($"100644 blob {firstBlob} 2048\tfirst.bin\0");
                }

                IProcess process = CreateProcess(
                    $"100644 blob {firstBlob} 2048\tfirst.bin\0"
                    + $"100644 blob {secondBlob} 4096\tsecond.bin\0",
                    secondProcessMayExit.Task);
                secondProcessStarted.TrySetResult();
                return process;
            });

        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(git);
        module.ResolveGitInternalPath("objects/pack/").Returns(Path.Combine(_workingDirectory, "pack"));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        if (cancel)
        {
            using InitializedTestForm owner = new();
            owner.Show();
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            Exception? failure = null;
            using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(10));
            using IDisposable dismiss = DispatcherTimer.Run(() =>
            {
                if (watchdog.IsCancellationRequested)
                {
                    failure = new TimeoutException("A second revision never reached the scan.");
                    secondProcessMayExit.TrySetResult(0);
                    form.Close();
                    return false;
                }

                if (!secondProcessStarted.Task.IsCompleted)
                {
                    return true;
                }

                try
                {
                    form.Owner.Should().BeSameAs(owner);
                    grid.Items.Cast<GitObject>().Should().ContainSingle().Which.Path.Should().Be("first.bin");
                    form.ClickControl(form.FindControl<Button>("Cancel")!);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    secondProcessMayExit.TrySetResult(0);
                    form.Close();
                }

                return false;
            }, TimeSpan.FromMilliseconds(20));
            form.ShowDialog(owner).Should().Be(WinFormsShims.DialogResult.Cancel);
            failure.Should().BeNull();
            form.IsVisible.Should().BeFalse();
            secondProcessMayExit.TrySetResult(0);
            grid.Items.Cast<GitObject>().Should().ContainSingle().Which.Path.Should().Be("first.bin");
            return;
        }

        form.Show();
        try
        {
            await secondProcessStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject firstItem = grid.Items.Cast<GitObject>().Should().ContainSingle().Which;
            firstItem.Path.Should().Be("first.bin");
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control firstRow = grid.ContainerFromItem(firstItem) ?? throw new AssertionException("The first scan row was not realized.");
            firstRow.GetVisualDescendants().OfType<CheckBox>().Single().IsEffectivelyEnabled.Should().BeFalse();
            grid.IsEffectivelyEnabled.Should().BeTrue();
            form.ClickControl(firstRow);
            grid.SelectedItem.Should().BeSameAs(firstItem);

            Button delete = form.FindControl<Button>("Delete")!;
            delete.IsEnabled.Should().BeFalse();

            secondProcessMayExit.TrySetResult(0);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (!delete.IsEnabled)
            {
                await Task.Delay(20, timeout.Token);
            }

            grid.Items.Cast<GitObject>().Select(item => item.Path).Should().Equal("first.bin", "second.bin");
            firstItem.CommitCount.Should().Be(2);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control row = grid.ContainerFromItem(firstItem) ?? throw new AssertionException("The first scan row was not realized.");
            row.GetVisualDescendants().OfType<CheckBox>().Single().IsEffectivelyEnabled.Should().BeTrue();
            row.GetVisualDescendants().OfType<TextBlock>()
                .Single(cell => Grid.GetColumn(cell) == 4 && cell.Text is not null)
                .Text.Should().Be("2");
        }
        finally
        {
            secondProcessMayExit.TrySetResult(0);
            form.Close();
        }

        static IProcess CreateProcess(string output, Task<int>? result = null)
        {
            IProcess process = Substitute.For<IProcess>();
            StreamReader reader = new(new MemoryStream(Encoding.UTF8.GetBytes(output)));
            process.StandardOutput.Returns(reader);
            process.StandardError.Returns(string.Empty);
            process.WaitForExitAsync(Arg.Any<CancellationToken>())
                .Returns(call => (result ?? Task.FromResult(0)).WaitAsync(call.ArgAt<CancellationToken>(0)));
            process.When(value => value.Dispose()).Do(_ => reader.Dispose());
            return process;
        }
    }

    [AvaloniaTest]
    [TestCase("approve")]
    [TestCase("decline")]
    [TestCase("close")]
    public async Task Find_large_files_form_should_keep_the_approved_paths_and_window(string action)
    {
        GitModule module = CreateRepository();
        File.WriteAllBytes(Path.Combine(_workingDirectory, "later.bin"), Enumerable.Repeat((byte)1, 4096).ToArray());
        module.GitExecutable.RunCommand("add -- later.bin").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m later").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        ObjectId original = module.GetCurrentCheckout();
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        using InitializedTestForm owner = new();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        int prompts = 0;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
            owner.Show();
            form.Show(owner);
            Button delete = form.FindControl<Button>("Delete")!;
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            while (!delete.IsEnabled)
            {
                await Task.Delay(20, deadline.Token);
            }

            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            GitObject first = grid.Items.Cast<GitObject>().Single(item => item.Path == "large.bin");
            grid.ScrollIntoView(first);
            using IDisposable? frame = form.CaptureRenderedFrame();
            Control row = grid.ContainerFromItem(first)!;
            CheckBox select = row.GetVisualDescendants().OfType<CheckBox>().Single();
            form.ClickControl(select);
            first.Delete.Should().BeTrue();
            WindowBase? confirmationOwner = null;
            using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                prompts++;
                confirmationOwner = dialog.Owner;
                if (action == "approve")
                {
                    form.ClickControl(delete);
                }

                dialog.AnswerMessageBox(accept: action != "decline");
                if (action == "close")
                {
                    form.Close();
                }
            });
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(delete);

            prompts.Should().Be(1);
            confirmationOwner.Should().BeSameAs(form);
            commands.Received(action == "approve" ? 1 : 0).StartBatchFileProcessDialog(Arg.Any<string>());
            if (action == "approve")
            {
                commands.Received(1).StartBatchFileProcessDialog(Arg.Is<string>(command =>
                    command.Contains("large.bin", StringComparison.Ordinal)
                    && !command.Contains("later.bin", StringComparison.Ordinal)));
            }

            form.IsVisible.Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(original);
            using FindLargeFilesForm reopened = new(threshold: 0.001f, commands);
            ListBox result = reopened.FindControl<ListBox>("BranchesGrid")!;
            reopened.CancelButton.Should().BeSameAs(reopened.FindControl<Button>("Cancel"));
            using IDisposable dismiss = DispatcherTimer.Run(() =>
            {
                if (deadline.IsCancellationRequested)
                {
                    reopened.Close();
                    return false;
                }

                if (!reopened.IsVisible || result.ItemCount != 2)
                {
                    return true;
                }

                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                return reopened.IsVisible;
            }, TimeSpan.FromMilliseconds(20));
            reopened.ShowDialog(owner).Should().Be(WinFormsShims.DialogResult.Cancel);
            result.Items.Cast<GitObject>().Should().HaveCount(2).And.OnlyContain(item => !item.Delete);
        }
        finally
        {
            form.Close();
            owner.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public async Task Large_file_threshold_input_should_keep_the_repository_setting_and_limit_the_next_scan()
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepository();
        File.WriteAllText(Path.Combine(_workingDirectory, "small.txt"), "small");
        module.GitExecutable.RunCommand("add -- small.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m small").Should().BeTrue();
        GitUICommands commands = new(_serviceContainer, module);
        using InitializedTestForm owner = new();
        owner.Show();
        FindLargeFilesPlugin plugin = new();
        plugin.SettingsContainer = new GitPluginSettingsContainer(plugin.Id, plugin.Description!);
        SettingsPageReferenceByPlugin pageReference = new(plugin);
        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }

        try
        {
            await OpenSettingsAsync(change: true);
            await OpenSettingsAsync(change: false);
            plugin.Register(commands);
            ListBox? completedResults = null;
            FindLargeFilesForm? scan = null;
            using IDisposable observed = Window.WindowOpenedEvent.AddClassHandler<FindLargeFilesForm>((form, _) => scan = form);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            using IDisposable dismiss = DispatcherTimer.Run(() =>
            {
                if (deadline.IsCancellationRequested)
                {
                    scan?.Close();
                    return false;
                }

                if (scan is not { IsVisible: true } || !scan.FindControl<Button>("Delete")!.IsEnabled)
                {
                    return true;
                }

                completedResults = scan.FindControl<ListBox>("BranchesGrid")!;
                scan.ClickControl(scan.FindControl<Button>("Cancel")!);
                return false;
            }, TimeSpan.FromMilliseconds(20));
            plugin.Execute(new GitUIEventArgs(owner, commands)).Should().BeTrue();
            scan.Should().NotBeNull();
            completedResults.Should().NotBeNull();
            completedResults!.Items.OfType<GitObject>().Select(item => item.Path).Should().Equal("large.bin");
        }
        finally
        {
            lock (PluginRegistry.Plugins)
            {
                PluginRegistry.Plugins.Remove(plugin);
            }

            plugin.Unregister(commands);
            owner.Close();
        }

        async Task OpenSettingsAsync(bool change)
        {
            using FormSettings form = new(commands, pageReference) { Width = 1140, Height = 850 };
            form.Show();
            try
            {
                PluginSettingsPage page = form.GetTestAccessor().SettingsTreeView.SettingsPages.OfType<PluginSettingsPage>()
                    .Single(setting => setting.GetTitle() == plugin.Name);
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                while (TopLevel.GetTopLevel(page) != form)
                {
                    await Task.Delay(20, timeout.Token);
                }

                SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
                form.ClickControl(header.FindControl<RadioButton>("LocalRB")!);
                page.ReadOnly.Should().BeFalse();
                TextBox threshold = page.GetVisualDescendants().OfType<TextBox>().Single();
                string value = 0.001f.ToString(CultureInfo.CurrentCulture);
                if (change)
                {
                    form.ClickControl(threshold);
                    form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                    form.KeyTextInput(value);
                    form.ClickControl(form.FindControl<Button>("buttonOk")!);
                    form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                }
                else
                {
                    threshold.Text.Should().Be(value);
                    form.ClickControl(form.FindControl<Button>("buttonCancel")!);
                }

                form.IsVisible.Should().BeFalse();
            }
            finally
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public async Task Approved_large_file_cleanup_should_remove_only_the_selected_path_from_the_disposable_history()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateRepository();
        File.WriteAllBytes(Path.Combine(_workingDirectory, "retained.bin"), new byte[4096]);
        module.GitExecutable.RunCommand("add -- retained.bin").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m retained").Should().BeTrue();
        ObjectId before = module.GetCurrentCheckout();
        GitUICommands commands = new(_serviceContainer, module);
        using InitializedTestForm owner = new();
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        using IDisposable host = DialogTestSupport.UseNativeMessageBoxes();
        using IDisposable decision = DialogTestSupport.OnMessageBoxOpened(dialog => dialog.AnswerMessageBox(accept: true));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        FormProcess? command = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) => command = process);
        using IDisposable complete = DispatcherTimer.Run(() =>
        {
            if (command is { IsVisible: true })
            {
                if (command.GetOkButton().IsEnabled)
                {
                    command.ClickControl(command.GetOkButton());
                }
                else if (deadline.IsCancellationRequested)
                {
                    command.Close();
                }
            }

            return !deadline.IsCancellationRequested;
        }, TimeSpan.FromMilliseconds(20));
        string? previousWarning = Environment.GetEnvironmentVariable("FILTER_BRANCH_SQUELCH_WARNING");
        Environment.SetEnvironmentVariable("FILTER_BRANCH_SQUELCH_WARNING", "1");
        IClassicDesktopStyleApplicationLifetime desktop = TestAppBuilder.DesktopLifetime;
        Window? previousMain = desktop.MainWindow;
        desktop.MainWindow = owner;
        owner.Show();
        form.Show(owner);
        try
        {
            ListBox list = await WaitForScanAsync(form);
            GitObject selected = list.Items.OfType<GitObject>().Single(item => item.Path == "large.bin");
            list.ScrollIntoView(selected);
            using IDisposable? frame = form.CaptureRenderedFrame();
            form.ClickControl(list.ContainerFromItem(selected)!.GetVisualDescendants().OfType<CheckBox>().Single());
            selected.Delete.Should().BeTrue();
            form.ClickControl(form.FindControl<Button>("Delete")!);
            command.Should().NotBeNull();
            command!.ErrorOccurred().Should().BeFalse("the fixture cleanup must run to completion");
            form.IsVisible.Should().BeFalse();
            module.GetCurrentCheckout().Should().NotBe(before);
            module.GitExecutable.GetOutput("log --all --format=%H -- large.bin").Should().BeNullOrWhiteSpace();
            module.GitExecutable.GetOutput("ls-tree --name-only HEAD -- retained.bin").Trim().Should().Be("retained.bin");

            using FindLargeFilesForm reopened = new(threshold: 0.001f, commands);
            reopened.Show(owner);
            try
            {
                ListBox refreshed = await WaitForScanAsync(reopened);
                refreshed.Items.OfType<GitObject>().Select(item => item.Path).Should().Equal("retained.bin");
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("FILTER_BRANCH_SQUELCH_WARNING", previousWarning);
            desktop.MainWindow = previousMain;
            form.Close();
            owner.Close();
        }

        async Task<ListBox> WaitForScanAsync(FindLargeFilesForm dialog)
        {
            while (!dialog.FindControl<Button>("Delete")!.IsEnabled)
            {
                await Task.Delay(20, deadline.Token);
            }

            return dialog.FindControl<ListBox>("BranchesGrid")!;
        }
    }

    [AvaloniaTest]
    public async Task Find_large_files_form_should_finish_the_scan_before_reporting_a_Git_error()
    {
        IExecutable git = Substitute.For<IExecutable>();
        git.WorkingDir.Returns(_workingDirectory);
        git.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
            Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new IOException("Scan result unavailable"));
        IGitModule module = Substitute.For<IGitModule>();
        module.GitExecutable.Returns(git);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FindLargeFilesForm form = new(threshold: 0.001f, commands);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        int errors = 0;
        bool scanFinishedWhenReported = false;
        string? reported = null;
        messages.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.OK,
            WinFormsShims.MessageBoxIcon.Error, Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(call =>
        {
            errors++;
            reported = call.ArgAt<string>(1);
            scanFinishedWhenReported = !form.FindControl<ProgressBar>("pbRevisions")!.IsVisible
                && form.FindControl<Button>("Delete")!.IsEnabled;
            Dispatcher.UIThread.Post(form.Close);
            return WinFormsShims.DialogResult.OK;
        });

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            while (form.IsVisible)
            {
                await Task.Delay(20, deadline.Token);
            }

            errors.Should().Be(1);
            reported.Should().Be("Scan result unavailable");
            scanFinishedWhenReported.Should().BeTrue();
            commands.DidNotReceive().StartBatchFileProcessDialog(Arg.Any<string>());
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public void Find_large_files_form_should_generate_native_history_rewrite_scripts()
    {
        string originalGitCommand = AppSettings.GitCommandValue;
        try
        {
            AppSettings.GitCommandValue = "/opt/Git Tools/git";
            FindLargeFilesForm.TestAccessor accessor = FindLargeFilesForm.GetTestAccessor();
            GitObject gitObject = new("sha", "folder/it's large.bin", 2048, "commit")
            {
                Delete = true,
            };

            string windowsCommand = accessor.GenerateCommand([gitObject]);
            string posixCommand = GeneratePosixCommand(null, [gitObject]);

            windowsCommand.Should().StartWith("SET gitexe=\"/opt/Git Tools/git\"");
            windowsCommand.Should().Contain("%gitexe% filter-branch");
            windowsCommand.Should().Contain("'folder/it'\\''s large.bin'");
            windowsCommand.Should().Contain("for /f \"usebackq\"");
            posixCommand.Should().StartWith("#!/bin/sh\nset -e\n");
            posixCommand.Should().Contain(GitExtensions.Platform.AppPlatform.IsFlatpak ? "gitexe='/app/bin/git'" : "gitexe='/opt/Git Tools/git'");
            posixCommand.Should().Contain("\"$gitexe\" filter-branch --index-filter");
            posixCommand.Should().Contain("while IFS= read -r ref; do");
            posixCommand.Should().NotContain("%gitexe%", "POSIX shells do not expand batch variables");
            QuoteForPosixShell(null, "folder/it's large.bin")
                .Should().Be("'folder/it'\"'\"'s large.bin'");

            if (!OperatingSystem.IsWindows())
            {
                string scriptPath = Path.Combine(_workingDirectory, "find-large-files.sh");
                File.WriteAllText(scriptPath, posixCommand);
                ProcessStartInfo startInfo = new("/bin/sh")
                {
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("-n");
                startInfo.ArgumentList.Add(scriptPath);
                using Process process = Process.Start(startInfo)!;
                process.WaitForExit();
                process.ExitCode.Should().Be(0, process.StandardError.ReadToEnd());
            }
        }
        finally
        {
            AppSettings.GitCommandValue = originalGitCommand;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "GeneratePosixCommand")]
    private static extern string GeneratePosixCommand(FindLargeFilesForm? type, IEnumerable<GitObject> gitObjects);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "QuoteForPosixShell")]
    private static extern string QuoteForPosixShell(FindLargeFilesForm? type, string value);

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllBytes(Path.Combine(_workingDirectory, "large.bin"), new byte[2048]);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "large.bin" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }
}
