using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.Menus;
using GitUI.Compat;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class BlameAndLogTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormBlame_should_construct_and_host_the_blame_control()
    {
        FormBlame form = new();

        form.FindControl<BlameControl>("blameControl1")!.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormBlame_should_emit_its_original_title_translation_key()
    {
        FormBlame form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormBlame), "$this", "Text", "File History");
    }

    [AvaloniaTest]
    public void FormBlame_should_fill_the_96_dpi_designer_client_without_a_synthetic_inset()
    {
        FormBlame form = new() { Width = 784, Height = 762 };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        BlameControl blame = form.FindControl<BlameControl>("blameControl1")!;
        blame.Bounds.Should().Be(new Rect(0, 0, 784, 762));
        blame.TabIndex.Should().Be(0);

        form.Close();
    }

    [AvaloniaTest]
    public void FormLog_should_construct_and_host_the_grid_files_and_viewer()
    {
        FormLog form = new();
        DialogTestSupport.LogAccessor accessor = form.GetTestAccessor();

        accessor.RevisionGrid.Should().NotBeNull();
        accessor.DiffFiles.Should().NotBeNull();
        accessor.DiffViewer.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormLog_should_emit_its_title_under_the_original_FormDiff_category()
    {
        FormLog form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        // The WinForms form's Designer Name is "FormDiff", so its only string lives there.
        translation.Received(1).AddTranslationItem("FormDiff", "$this", "Text", "Diff");
        translation.DidNotReceive().AddTranslationItem(nameof(FormLog), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [AvaloniaTest]
    public void FormLog_should_translate_its_title_from_the_original_FormDiff_category()
    {
        FormLog form = new();
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem("FormDiff", "$this", "Text", Arg.Any<Func<string?>>()).Returns("Translated diff");

        form.TranslateItems(translation);

        form.Title.Should().Be("Translated diff");
    }

    [AvaloniaTest]
    public void FormLog_should_construct_with_ui_commands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormLog form = new(commands);

        form.GetTestAccessor().RevisionGrid.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormLog_should_preserve_the_96_dpi_designer_split_and_tab_order()
    {
        FormLog form = new() { Width = 750, Height = 529 };

        DialogTestSupport.LogAccessor accessor = form.GetTestAccessor();
        Grid root = (Grid)form.Content!;
        root.RowDefinitions[0].Height.Should().Be(new GridLength(205));
        root.RowDefinitions[1].Height.Should().Be(new GridLength(6));
        root.ColumnDefinitions.Should().BeEmpty();
        Grid lower = (Grid)accessor.DiffFiles.Parent!;
        lower.ColumnDefinitions[0].Width.Should().Be(new GridLength(188));
        lower.ColumnDefinitions[1].Width.Should().Be(new GridLength(6));
        root.Children.OfType<GridSplitter>().Should().ContainSingle();
        lower.Children.OfType<GridSplitter>().Should().ContainSingle();
        accessor.RevisionGrid.TabIndex.Should().Be(1);
        accessor.DiffFiles.TabIndex.Should().Be(0);
        accessor.DiffViewer.TabIndex.Should().Be(1);

        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_construct_with_two_tabs_and_wrap_enabled()
    {
        FormGitCommandLog form = new();

        form.TabControl.Items.Should().HaveCount(2);
        form.LogItems.Should().NotBeNull();
        form.CommandCacheItems.Should().NotBeNull();
        form.chkWordWrap.IsChecked.Should().BeTrue();
        form.LogOutput.IsReadOnly.Should().BeFalse();
        form.commandCacheOutput.IsReadOnly.Should().BeFalse();
        form.LogOutput.Text.Should().BeEmpty();
        form.commandCacheOutput.Text.Should().BeEmpty();

        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_focus_the_command_log_when_opened()
    {
        FormGitCommandLog form = new();

        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.LogItems.IsFocused.Should().BeTrue();
        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_preserve_the_96_dpi_designer_layout_theme_and_context_surfaces()
    {
        FormGitCommandLog form = new();
        Grid logSplit = form.FindControl<Grid>("splitContainer2")!;
        Grid cacheSplit = form.FindControl<Grid>("splitContainer1")!;
        TabItem logTab = form.FindControl<TabItem>("tabPageCommandLog")!;
        TabItem cacheTab = form.FindControl<TabItem>("tabPageCommandCache")!;

        form.Name.Should().Be(nameof(FormGitCommandLog));
        form.Width.Should().Be(659);
        form.Height.Should().Be(470);
        form.TabControl.Margin.Should().Be(new Thickness(0, 3, 0, 0));
        form.TabControl.Classes.Should().Contain("gitextensions-native-tabs");
        form.TabControl.Classes.Should().Contain("gitextensions-full-bleed-tabs");
        form.TabControl.TabIndex.Should().Be(1);
        logSplit.RowDefinitions.Select(row => row.Height).Should().Equal(
            GridLength.Star,
            new GridLength(7),
            new GridLength(150));
        cacheSplit.RowDefinitions.Select(row => row.Height).Should().Equal(
            new GridLength(180, GridUnitType.Star),
            new GridLength(6),
            new GridLength(226, GridUnitType.Star));
        logSplit.Margin.Should().Be(default(Thickness));
        cacheSplit.Margin.Should().Be(default(Thickness));
        logSplit.Children.OfType<GridSplitter>().Single().MinHeight.Should().Be(7);
        cacheSplit.Children.OfType<GridSplitter>().Single().MinHeight.Should().Be(6);
        logTab.Classes.Should().Contain("gitextensions-dialog-tab");
        cacheTab.Classes.Should().Contain("gitextensions-dialog-tab");
        form.LogItems.BorderThickness.Should().Be(default(Thickness));
        form.CommandCacheItems.BorderThickness.Should().Be(default(Thickness));
        form.LogItems.Classes.Should().Contain("gitextensions-native-list-box-selection");
        form.CommandCacheItems.Classes.Should().Contain("gitextensions-native-list-box-selection");
        form.LogItems.Focusable.Should().BeTrue();
        form.CommandCacheItems.Focusable.Should().BeTrue();
        form.LogItems.FontSize.Should().Be(12);
        form.CommandCacheItems.FontSize.Should().Be(12);
        form.LogOutput.FontSize.Should().Be(12);
        form.commandCacheOutput.FontSize.Should().Be(12);
        string genericMonospace = OperatingSystem.IsWindows() ? "Courier New" : "DejaVu Sans Mono";
        form.LogItems.FontFamily.Name.Should().Be(genericMonospace);
        form.CommandCacheItems.FontFamily.Should().Be(form.LogItems.FontFamily);
        form.LogOutput.FontFamily.Should().Be(form.LogItems.FontFamily);
        form.commandCacheOutput.FontFamily.Should().Be(form.LogItems.FontFamily);
        logTab.Background.Should().NotBeNull();
        cacheTab.Background.Should().Be(logTab.Background);
        form.LogOutput.Background.Should().NotBeNull();
        form.commandCacheOutput.Background.Should().Be(form.LogOutput.Background);
        logTab.ContextMenu.Should().NotBeNull();
        cacheTab.ContextMenu.Should().NotBeNull();
        form.chkAlwaysOnTop.TabIndex.Should().Be(2);
        form.chkAlwaysOnTop.Width.Should().Be(101);
        form.chkAlwaysOnTop.Height.Should().Be(19);
        form.chkWordWrap.TabIndex.Should().Be(3);
        form.chkWordWrap.Width.Should().Be(84);
        form.chkWordWrap.Height.Should().Be(19);
        form.chkCaptureCallStacks.TabIndex.Should().Be(4);
        form.chkCaptureCallStacks.Width.Should().Be(124);
        form.chkCaptureCallStacks.Height.Should().Be(19);

        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_toggle_word_wrap_on_both_outputs()
    {
        FormGitCommandLog form = new();

        form.chkWordWrap.IsChecked = false;

        form.LogOutput.TextWrapping.Should().Be(TextWrapping.NoWrap);
        form.commandCacheOutput.TextWrapping.Should().Be(TextWrapping.NoWrap);

        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_toggle_always_on_top()
    {
        FormGitCommandLog form = new();

        form.chkAlwaysOnTop.IsChecked = true;

        form.Topmost.Should().BeTrue();
        form.chkAlwaysOnTop.IsChecked.Should().BeTrue();

        form.Close();
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_keep_the_last_selection_when_it_was_at_the_end()
    {
        ListBox log = new();

        RefreshCommandLog(log, ["a", "b", "c"]);
        log.SelectedIndex.Should().Be(2);

        RefreshCommandLog(log, ["a", "b", "c", "d"]);
        log.SelectedIndex.Should().Be(3);
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_restore_a_prior_middle_selection()
    {
        ListBox log = new();

        RefreshCommandLog(log, ["a", "b", "c"]);
        log.SelectedIndex = 0;

        RefreshCommandLog(log, ["x", "y", "z"]);

        log.SelectedIndex.Should().Be(0);
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_ignore_bubbled_list_selection_when_switching_to_the_cache_tab()
    {
        CommandLog.Clear();
        GitModule.GitCommandCache.Clear();
        GitModule.GitCommandCache.Add("status --porcelain=v2", "1 .M src/App.cs", string.Empty);
        ProcessOperation operation = CommandLog.LogProcessStart("git", "status --short");
        operation.LogProcessEnd(0);
        FormGitCommandLog form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();

        Action selectCacheTab = () => form.TabControl.SelectedIndex = 1;

        selectCacheTab.Should().NotThrow();
        Dispatcher.UIThread.RunJobs();
        form.CommandCacheItems.ItemCount.Should().Be(1);
        form.CommandCacheItems.SelectedIndex.Should().Be(0);

        form.Close();
        CommandLog.Clear();
        GitModule.GitCommandCache.Clear();
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void FormGitCommandLog_should_render_a_running_UI_thread_command_before_it_finishes(bool logTabSelected)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new();
        using FormGitCommandLog form = new();
        CommandLog.Clear();
        const string arguments = "rev-parse --show-toplevel";
        bool runningCommandRendered = false;
        form.LogItems.ItemTemplate = new FuncDataTemplate<CommandLogEntry>(
            (entry, _) => new CommandLogRenderObserver(() =>
            {
                runningCommandRendered |= entry is not null && entry.Arguments == arguments && entry.Duration is null;
            }) { Child = new TextBlock { Text = entry?.ColumnLine ?? string.Empty } });
        try
        {
            form.Show();
            form.TabControl.SelectedIndex = logTabSelected ? 0 : 1;
            Dispatcher.UIThread.RunJobs();

            bool unrelatedWorkRan = false;
            Dispatcher.UIThread.Post(() => unrelatedWorkRan = true, DispatcherPriority.Normal);
            repository.Module.GitExecutable.GetOutput(arguments).Trim().Should().NotBeEmpty();

            CommandLog.Commands.Single(entry => entry.Arguments == arguments).Duration.Should().NotBeNull();
            runningCommandRendered.Should().Be(logTabSelected, "the compositor must show the running command in its selected tab before Git exits");
            unrelatedWorkRan.Should().BeFalse("painting the command list must leave unrelated dispatcher work queued");
        }
        finally
        {
            form.Close();
            CommandLog.Clear();
        }
    }

    [AvaloniaTest]
    [TestCase("git-log.CSV", true, false, false)]
    [TestCase("git-log-csv", false, false, false)]
    [TestCase("git-log.csv", true, false, false)]
    [TestCase("git-log.txt", false, true, false)]
    [TestCase("existing-log.txt", false, true, true)]
    public async Task Save_to_file_should_export_the_selected_path_and_format(string fileName, bool csv, bool portalPathOnly, bool dismissed)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("command-log-export");
        string destination = Path.Combine(repository.TemporaryPath, fileName);
        Uri destinationUri = new(destination);
        const string previousExport = "earlier log output";
        if (dismissed)
        {
            File.WriteAllText(destination, previousExport);
        }

        FormGitCommandLog? choosingForm = null;
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(destinationUri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(_ =>
        {
            DismissIfRequested();
            return file;
        });
        storage.TryGetFileFromPathAsync(destinationUri).Returns(portalPathOnly ? null : file);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormGitCommandLog form = new();
        choosingForm = form;
        CommandLog.Clear();
        try
        {
            const string arguments = "status --short";
            repository.Module.GitExecutable.RunCommand(arguments).Should().BeTrue();
            CommandLogEntry entry = CommandLog.Commands.Single(item => item.Arguments == arguments);
            form.Show();
            TabItem logTab = (TabItem)form.TabControl.Items[0]!;
            MenuItem save = logTab.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "mnuSaveToFile");
            save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(6));
            if (dismissed)
            {
                await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
                File.ReadAllText(destination).Should().Be(previousExport);
                form.IsVisible.Should().BeFalse();
                return;
            }

            while (!File.Exists(destination))
            {
                await Task.Delay(20, timeout.Token);
            }

            string separator = csv ? System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator : "\t";
            File.ReadAllLines(destination).Should().Contain(entry.FullLine(separator));
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }

            CommandLog.Clear();
        }

        void DismissIfRequested()
        {
            if (dismissed)
            {
                choosingForm!.Close();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Save_to_file_should_block_a_second_save_while_the_picker_is_open(bool cancel)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("command-log-repeated-export");
        string destination = Path.Combine(repository.TemporaryPath, "log.txt");
        const string previousExport = "retained export";
        File.WriteAllText(destination, previousExport);
        Uri destinationUri = new(destination);
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(destinationUri);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int chooserCalls = 0;
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(async _ =>
        {
            await ChooseAsync();
            return cancel ? null : file;
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormGitCommandLog form = new();
        CommandLog.Clear();
        try
        {
            const string arguments = "status --short";
            repository.Module.GitExecutable.RunCommand(arguments).Should().BeTrue();
            CommandLogEntry entry = CommandLog.Commands.Single(item => item.Arguments == arguments);
            form.Show();
            form.FindControl<ListBox>("LogItems")!.Focus();

            form.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
            await opened.Task.WaitAsync(deadline.Token);
            form.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
            reply.TrySetResult();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            chooserCalls.Should().Be(1);
            if (cancel)
            {
                File.ReadAllText(destination).Should().Be(previousExport);
            }
            else
            {
                File.ReadAllLines(destination).Should().Contain(entry.FullLine("\t"));
            }
        }
        finally
        {
            reply.TrySetResult();
            form.Close();
            CommandLog.Clear();
        }

        async Task ChooseAsync()
        {
            chooserCalls++;
            opened.TrySetResult();
            await reply.Task.WaitAsync(deadline.Token);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Command_log_input_should_copy_export_clear_and_reopen_with_its_original_default()
    {
        using AppSettingsTestScope settings = new();
        // Initializing a repository can log a background config read between the two commands under test.
        string path = Path.Combine(Path.GetTempPath(), $"commands-{Guid.NewGuid():N}.txt");
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(new Uri(path));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(file);
        storage.TryGetFileFromPathAsync(file.Path).Returns(file);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable picker = FileRevealTests.InstallStorageFactory(factory);
        Button open = new() { Content = "Git Command Log" };
        using InitializedTestForm owner = new() { Content = open };
        open.Click += (_, _) => FormGitCommandLog.ShowOrActivate(owner);
        owner.Show();
        CommandLog.Clear();
        GitModule.GitCommandCache.Clear();
        try
        {
            CommandLog.LogProcessStart("git", "first-command").LogProcessEnd(0);
            CommandLog.LogProcessStart("git", "selected-command").LogProcessEnd(0);
            GitModule.GitCommandCache.Add("rev-parse HEAD", "cached revision", string.Empty);
            owner.ClickControl(open);
            FormGitCommandLog form = owner.OwnedWindows.OfType<FormGitCommandLog>().Single();
            owner.Activate();
            owner.ClickControl(open);
            owner.OwnedWindows.OfType<FormGitCommandLog>().Should().ContainSingle().Which.Should().BeSameAs(form);
            form.IsActive.Should().BeTrue();
            using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(form);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
            TabItem log = (TabItem)form.TabControl.Items[0]!;
            TabItem cache = (TabItem)form.TabControl.Items[1]!;
            using IDisposable? frame = form.CaptureRenderedFrame();
            form.ClickControl(form.LogItems.ContainerFromIndex(1)!);
            form.LogOutput.Text.Should().Contain("selected-command");
            form.PressKey(Key.Up, PhysicalKey.ArrowUp);
            form.LogOutput.Text.Should().Contain("first-command");
            Point header = log.TranslatePoint(new Rect(log.Bounds.Size).Center, form)!.Value;
            form.MouseDown(header, MouseButton.Right);
            form.MouseUp(header, MouseButton.Right);
            ContextMenu menu = log.ContextMenu!;
            menu.IsOpen.Should().BeTrue();
            MenuItem copy = menu.Items.OfType<MenuItem>().Single(item => item.Name == "mnuCopyCommandLine");
            TopLevel popup = TopLevel.GetTopLevel(copy)!;
            Point hit = copy.TranslatePoint(new Rect(copy.Bounds.Size).Center, popup)!.Value;
            popup.MouseDown(hit, MouseButton.Left);
            popup.MouseUp(hit, MouseButton.Left);
            (await form.Clipboard!.TryGetTextAsync()).Should().Be("git first-command");
            form.ClickControl(log);
            form.PressKey(Key.S, PhysicalKey.S, RawInputModifiers.Control);
            while (!File.Exists(path))
            {
                await Task.Delay(20, timeout.Token);
            }

            await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
            File.ReadAllText(path).Should().Contain("first-command").And.Contain("selected-command");
            form.ClickControl(form.LogItems.ContainerFromIndex(0)!);
            form.PressKey(Key.L, PhysicalKey.L, RawInputModifiers.Control);
            CommandLog.Commands.Should().BeEmpty("Ctrl+L should clear the underlying log");
            await WaitForEmptyListAsync(form.LogItems);
            form.LogOutput.Text.Should().BeEmpty();
            form.ClickControl(cache);
            form.CommandCacheItems.ItemCount.Should().Be(1);
            form.PressKey(Key.L, PhysicalKey.L, RawInputModifiers.Control);
            await WaitForEmptyListAsync(form.CommandCacheItems);

            form.ClickControl(form.chkAlwaysOnTop);
            form.Topmost.Should().BeTrue();
            form.Close();

            owner.ClickControl(open);
            FormGitCommandLog reopened = owner.OwnedWindows.OfType<FormGitCommandLog>().Single();
            reopened.LogItems.ItemCount.Should().Be(0);
            reopened.Topmost.Should().BeFalse();
            owner.Activate();
            owner.PressKey(Key.Escape, PhysicalKey.Escape);
            owner.IsVisible.Should().BeFalse();
            reopened.IsVisible.Should().BeFalse();
            File.ReadAllText(path).Should().Contain("first-command");

            async Task WaitForEmptyListAsync(ListBox list)
            {
                while (list.ItemCount != 0)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10, timeout.Token);
                }
            }
        }
        finally
        {
            owner.Close();
            CommandLog.Clear();
            GitModule.GitCommandCache.Clear();
            File.Delete(path);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormGitCommandLog_should_clear_the_detail_when_the_log_is_cleared()
    {
        using FormGitCommandLog form = new();
        CommandLog.Clear();
        try
        {
            const string arguments = "status --short";
            CommandLog.LogProcessStart("git", arguments).LogProcessEnd(0);
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.LogOutput.Text.Should().Contain(arguments);
            TabItem tab = (TabItem)form.TabControl.Items[0]!;
            MenuItem clear = tab.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "mnuClear");

            clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
            form.LogItems.SelectedItem.Should().BeNull();
            form.LogOutput.Text.Should().BeEmpty();
        }
        finally
        {
            form.Close();
            CommandLog.Clear();
        }
    }

    [AvaloniaTest]
    public void FormGitCommandLog_should_emit_its_original_translation_keys()
    {
        FormGitCommandLog form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "$this", "Text", "Git Command Log");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "tabPageCommandLog", "Text", "Command log");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "tabPageCommandCache", "Text", "Command cache");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "chkAlwaysOnTop", "Text", "Always on top");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "chkWordWrap", "Text", "Word wrap");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "chkCaptureCallStacks", "Text", "Capture call stacks");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "mnuSaveToFile", "Text", "&Save to file");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "mnuCopyCommandLine", "Text", "&Copy full command line");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "mnuClear", "Text", "C&lear");
        translation.Received(1).AddTranslationItem(nameof(FormGitCommandLog), "tsmiClearCache", "Text", "C&lear");

        form.Close();
    }

    [AvaloniaTest]
    public void ToolsMenu_should_expose_the_git_command_log_item_with_its_accelerator()
    {
        ToolsToolStripMenuItem menu = new();
        MenuItem item = menu.GetTestAccessor().GitCommandLogMenuItem;

        item.Should().NotBeNull();
        item.Header.Should().Be("Git _command log");
        item.InputGesture.Should().Be(new KeyGesture(Key.F12));
    }

    [AvaloniaTest]
    public void ToolsMenu_should_emit_the_git_command_log_key_under_FormBrowse()
    {
        ToolsToolStripMenuItem menu = new();
        ITranslation translation = Substitute.For<ITranslation>();

        ((ITranslate)menu).AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem("FormBrowse", "gitcommandLogToolStripMenuItem", "Text", "Git &command log");
    }

    private static void RefreshCommandLog(ListBox log, object[] dataSource)
    {
        // parity-scaffolding: Exercise the original private refresh boundary without a production accessor.
        typeof(FormGitCommandLog).GetMethod("RefreshListBox", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [log, dataSource]);
    }

    private sealed class CommandLogRenderObserver(Action onRender) : Decorator
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            onRender();
        }
    }
}
