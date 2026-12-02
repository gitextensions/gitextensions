using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.ConsoleEmulation.PlainText;
using GitUI.HelperDialogs;
using GitUI.Theming;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class RepositoryMaintenanceTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormCleanupRepository_should_construct_with_the_original_controls()
    {
        FormCleanupRepository form = new();
        BranchWorkflowTestSupport.CleanupAccessor accessor = form.GetTestAccessor();

        accessor.RemoveAll.Should().NotBeNull();
        accessor.RemoveNonIgnored.Should().NotBeNull();
        accessor.RemoveIgnored.Should().NotBeNull();
        accessor.RemoveDirectories.Should().NotBeNull();
        accessor.CleanSubmodules.Should().NotBeNull();
        accessor.IncludePathFilter.Should().NotBeNull();
        accessor.ExcludePathFilter.Should().NotBeNull();
        accessor.PreviewOutput.Should().NotBeNull();

        // RemoveAll is checked by default, mirroring the original.
        accessor.RemoveAll.IsChecked.Should().BeTrue();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("settings changed")]
    [TestCase("repeat")]
    [TestCase("close")]
    [TestCase("cancel")]
    public void FormCleanupRepository_should_clean_only_the_approved_paths_while_open(string action)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("cleanup-approved-paths");
        GitModule module = repository.Module;
        string first = Path.Combine(module.WorkingDir, "first.txt");
        string second = Path.Combine(module.WorkingDir, "second.txt");
        File.WriteAllText(first, "approved cleanup");
        File.WriteAllText(second, "keep this file");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        using FormCleanupRepository form = new(commands);
        Button cleanup = form.FindControl<Button>("Cleanup")!;
        CheckBox include = form.FindControl<CheckBox>("checkBoxIncludePathFilter")!;
        TextBox paths = form.FindControl<TextBox>("textBoxIncludePaths")!;
        int confirmations = 0;
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        host.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(_ =>
        {
            if (++confirmations == 1)
            {
                switch (action)
                {
                    case "settings changed":
                        paths.Text = "second.txt";
                        form.GetTestAccessor().CleanSubmodules.IsChecked = true;
                        break;
                    case "repeat":
                        cleanup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        break;
                    case "close":
                        form.Close();
                        break;
                }
            }

            return action == "cancel" ? WinFormsShims.DialogResult.No : WinFormsShims.DialogResult.Yes;
        });
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormProcess>((process, _) => processes.Add(process));
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (processes.LastOrDefault() is { IsVisible: true } process)
            {
                if (process.GetOkButton().IsEnabled)
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    process.Close();
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = host;
            form.Show();
            include.IsChecked = true;
            paths.Text = "first.txt";
            cleanup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            bool accepted = action is "settings changed" or "repeat";
            confirmations.Should().Be(1);
            processes.Should().HaveCount(accepted ? 1 : 0);
            processes.Should().OnlyContain(process => !process.ErrorOccurred());
            File.Exists(first).Should().Be(!accepted);
            File.ReadAllText(second).Should().Be("keep this file");
            form.IsVisible.Should().Be(action != "close");
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, "accept")]
    [TestCase(true, "accept")]
    [TestCase(false, "edit")]
    [TestCase(true, "edit and restore")]
    [TestCase(false, "close")]
    [TestCase(true, "close")]
    public void FormCleanupRepository_should_apply_the_picker_only_to_the_current_path_filter(bool include, string action)
    {
        using GitModuleTestHelper repository = new("cleanup-current-path-picker");
        GitModule module = repository.Module;
        string folderPath = Path.Combine(module.WorkingDir, "picked folder");
        string filePath = Path.Combine(module.WorkingDir, "picked file");
        Directory.CreateDirectory(folderPath);
        File.WriteAllText(filePath, "contents");
        Uri folderUri = new(folderPath);
        Uri fileUri = new(filePath);
        IStorageFolder folder = Substitute.For<IStorageFolder>();
        folder.Path.Returns(folderUri);
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(fileUri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFolderFromPathAsync(folderPath).Returns(folder);
        storage.TryGetFileFromPathAsync(filePath).Returns(file);
        Action? beforeReply = null;
        int pickerCalls = 0;
        storage.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(_ =>
        {
            pickerCalls++;
            beforeReply?.Invoke();
            return Task.FromResult<IReadOnlyList<IStorageFolder>>([folder]);
        });
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
        {
            pickerCalls++;
            beforeReply?.Invoke();
            return Task.FromResult<IReadOnlyList<IStorageFile>>([file]);
        });
        IXdgDesktopPortal portal = Substitute.For<IXdgDesktopPortal>();
        portal.IsInterfaceAvailableAsync(XdgDesktopPortal.FileChooserInterface).Returns(true);
        portal.ShowFileChooserAsync(Arg.Any<XdgFileChooserRequest>()).Returns(call =>
        {
            call.Arg<XdgFileChooserRequest>().Directory.Should().Be(include);
            pickerCalls++;
            beforeReply?.Invoke();
            return new XdgFileChooserResult(0, [include ? folderUri : fileUri]);
        });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IXdgDesktopPortal)).Returns(portal);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormCleanupRepository form = new(commands);
        form.Show();
        TextBox input = form.FindControl<TextBox>(include ? "textBoxIncludePaths" : "textBoxExcludePaths")!;
        CheckBox filter = form.FindControl<CheckBox>(include ? "checkBoxIncludePathFilter" : "checkBoxExcludePathFilter")!;
        Button browse = form.FindControl<Button>(include ? "AddInclusivePath" : "AddExclusivePath")!;
        input.Text = "kept";
        beforeReply = () =>
        {
            switch (action)
            {
                case "edit":
                    input.Text = "typed";
                    break;
                case "edit and restore":
                    input.Text = "typed";
                    input.Text = "kept";
                    break;
                case "close":
                    form.Close();
                    break;
            }
        };

        browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        pickerCalls.Should().Be(1);
        filter.IsChecked.Should().Be(action == "accept");
        input.Text.Should().Be(action switch
        {
            "accept" => "kept" + Environment.NewLine + (include ? folderPath : "picked file"),
            "edit" => "typed",
            _ => "kept",
        });
    }

    [AvaloniaTest]
    [Category("P8_6i")]
    public void FormCleanupRepository_readonly_preview_should_use_the_source_control_background()
    {
        AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        FormCleanupRepository form = new() { RequestedThemeVariant = ThemeVariant.Light };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            SolidColorBrush background = form.GetTestAccessor().PreviewOutput.Background.Should()
                .BeOfType<SolidColorBrush>().Which;
            form.TryFindResource("GitExtensionsCleanupPreviewBackgroundBrush", form.ActualThemeVariant, out object? previewResource)
                .Should().BeTrue();
            background.Color.Should().Be(previewResource.Should().BeOfType<SolidColorBrush>().Which.Color);

            Border previewBorder = form.GetTestAccessor().PreviewOutput.GetVisualDescendants()
                .OfType<Border>().Single(border => border.Name == "PART_BorderElement");
            previewBorder.Background.Should().BeOfType<SolidColorBrush>().Which.Color
                .Should().Be(background.Color);

            TextBox include = form.FindControl<TextBox>("textBoxIncludePaths")!;
            include.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Border includeBorder = include.GetVisualDescendants()
                .OfType<Border>().Single(border => border.Name == "PART_BorderElement");
            form.TryFindResource("GitExtensionsWindowBackgroundBrush", form.ActualThemeVariant, out object? windowResource)
                .Should().BeTrue();
            includeBorder.Background.Should().BeOfType<SolidColorBrush>().Which.Color
                .Should().Be(windowResource.Should().BeOfType<SolidColorBrush>().Which.Color);

            Button addPath = form.FindControl<Button>("AddInclusivePath")!;
            Border buttonChrome = addPath.GetVisualDescendants()
                .OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
            buttonChrome.CornerRadius.Should().Be(new CornerRadius(4));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCleanupRepository_should_use_the_native_96_dpi_WinForms_layout()
    {
        FormCleanupRepository form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.ClientSize.Should().Be(new Avalonia.Size(434, 582));
        AssertBounds(form.FindControl<HeaderedContentControl>("groupBox1"), 12, 12, 410, 100);
        AssertBounds(form.FindControl<CheckBox>("RemoveDirectories"), 19, 118, 183, 19);
        AssertBounds(form.FindControl<CheckBox>("CleanSubmodules"), 19, 142, 183, 19);
        AssertBounds(form.FindControl<CheckBox>("checkBoxIncludePathFilter"), 19, 167, 250, 19);
        AssertBounds(form.FindControl<Button>("AddInclusivePath"), 302, 162, 120, 25);
        AssertBounds(form.FindControl<TextBox>("textBoxIncludePaths"), 48, 192, 374, 63);
        AssertBounds(form.FindControl<TextBlock>("labelPathHintInclude"), 50, 258, 104, 15);
        AssertBounds(form.FindControl<CheckBox>("checkBoxExcludePathFilter"), 19, 288, 201, 19);
        AssertBounds(form.FindControl<Button>("AddExclusivePath"), 302, 283, 120, 25);
        AssertBounds(form.FindControl<TextBox>("textBoxExcludePaths"), 48, 313, 374, 63);
        AssertBounds(form.FindControl<TextBlock>("labelPathHintExclude"), 50, 380, 104, 15);
        AssertBounds(form.FindControl<Button>("Preview"), 48, 423, 120, 25);
        AssertBounds(form.FindControl<Button>("Cleanup"), 174, 423, 120, 25);
        AssertBounds(form.FindControl<Button>("_NO_TRANSLATE_Close"), 301, 423, 120, 25);
        AssertBounds(form.FindControl<TextBlock>("label1"), 14, 458, 30, 15);
        AssertBounds(form.FindControl<TextBox>("PreviewOutput"), 14, 478, 410, 94);

        form.Close();
    }

    [AvaloniaTest]
    public void FormCleanupRepository_should_emit_its_translation_keys()
    {
        FormCleanupRepository form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "$this", "Text", "Clean working directory");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "groupBox1", "Text", "Remove untracked files from working directory");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "RemoveAll", "Text", "Remove all untracked files");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "RemoveNonIgnored", "Text", "Remove only non-ignored untracked files");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "RemoveIgnored", "Text", "Remove only ignored untracked files");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "RemoveDirectories", "Text", "Remove untracked directories");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "CleanSubmodules", "Text", "Clean submodules recursively");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "checkBoxIncludePathFilter", "Text", "Affect the following directory path(s) only:");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "checkBoxExcludePathFilter", "Text", "Exclude the following file path(s):");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "label1", "Text", "Log:");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "Preview", "Text", "Preview");
        translation.Received(1).AddTranslationItem(nameof(FormCleanupRepository), "Cleanup", "Text", "Cleanup");
    }

    [AvaloniaTest]
    public void FormCleanupRepository_should_map_radio_selection_to_clean_mode()
    {
        FormCleanupRepository form = new();
        BranchWorkflowTestSupport.CleanupAccessor accessor = form.GetTestAccessor();

        accessor.RemoveAll.IsChecked = true;
        accessor.RemoveNonIgnored.IsChecked = false;
        accessor.RemoveIgnored.IsChecked = false;
        accessor.GetCleanMode().Should().Be(CleanMode.All);

        accessor.RemoveAll.IsChecked = false;
        accessor.RemoveNonIgnored.IsChecked = true;
        accessor.GetCleanMode().Should().Be(CleanMode.OnlyNonIgnored);

        accessor.RemoveNonIgnored.IsChecked = false;
        accessor.RemoveIgnored.IsChecked = true;
        accessor.GetCleanMode().Should().Be(CleanMode.OnlyIgnored);
    }

    [AvaloniaTest]
    public void FormCleanupRepository_should_build_path_arguments_from_the_text_boxes()
    {
        FormCleanupRepository form = new();
        BranchWorkflowTestSupport.CleanupAccessor accessor = form.GetTestAccessor();

        accessor.GetInclusivePathArgumentFromGui().Should().BeNull();
        accessor.GetExclusivePathArgumentFromGui().Should().BeNull();

        accessor.IncludePathFilter.IsChecked = true;
        accessor.IncludePaths.Text = "src\r\ndocs\r\n";
        accessor.GetInclusivePathArgumentFromGui().Should().Be("\"src\" \"docs\"");

        accessor.ExcludePathFilter.IsChecked = true;
        accessor.ExcludePaths.Text = "a b.txt";
        accessor.GetExclusivePathArgumentFromGui().Should().Be("--exclude=a?b.txt");
    }

    [AvaloniaTest]
    public void FormBisect_should_construct_with_the_original_buttons()
    {
        FormBisect form = new();

        form.FindControl<Button>("Start").Should().NotBeNull();
        form.FindControl<Button>("Good").Should().NotBeNull();
        form.FindControl<Button>("Bad").Should().NotBeNull();
        form.FindControl<Button>("Stop").Should().NotBeNull();
        form.FindControl<Button>("btnSkip").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormBisect_should_use_the_native_96_dpi_WinForms_layout()
    {
        FormBisect form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.ClientSize.Should().Be(new Avalonia.Size(248, 169));
        AssertBounds(form.FindControl<Button>("Start"), 12, 12, 224, 25);
        AssertBounds(form.FindControl<Button>("Bad"), 12, 41, 224, 25);
        AssertBounds(form.FindControl<Button>("Good"), 12, 70, 224, 25);
        AssertBounds(form.FindControl<Button>("btnSkip"), 12, 101, 224, 25);
        AssertBounds(form.FindControl<Button>("Stop"), 12, 132, 224, 25);

        form.Close();
    }

    [AvaloniaTest]
    public void FormBisect_should_emit_its_translation_keys()
    {
        FormBisect form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormBisect), "$this", "Text", "Bisect");
        translation.Received(1).AddTranslationItem(nameof(FormBisect), "Start", "Text", "Start bisect");
        translation.Received(1).AddTranslationItem(nameof(FormBisect), "Bad", "Text", "Mark current revision &bad");
        translation.Received(1).AddTranslationItem(nameof(FormBisect), "Good", "Text", "Mark current revision &good");
        translation.Received(1).AddTranslationItem(nameof(FormBisect), "Stop", "Text", "Stop bisect");
        translation.Received(1).AddTranslationItem(nameof(FormBisect), "btnSkip", "Text", "&Skip current revision");
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("change selection")]
    [TestCase("repeat start")]
    [TestCase("close during approval")]
    public void FormBisect_should_keep_the_approved_range_with_its_original_owner(string action)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("bisect-approved-range");
        GitModule module = repository.Module;
        string trackedFile = Path.Combine(module.WorkingDir, "tracked.txt");
        for (int version = 1; version <= 5; version++)
        {
            File.WriteAllText(trackedFile, $"version {version}");
            module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
            module.GitExecutable.RunCommand($"commit --quiet -m version-{version}").Should().BeTrue();
        }

        GitRevision first = new(module.RevParse("HEAD~4"));
        GitRevision last = new(module.GetCurrentCheckout());
        GitRevision other = new(module.RevParse("HEAD~2"));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource commandSource = Substitute.For<IGitUICommandsSource>();
        commandSource.UICommands.Returns(commands);
        RevisionGridControl grid = new() { UICommandsSource = commandSource };
        grid._gridView.ItemsSource = new[] { last, other, first };
        grid._gridView.SelectedItems!.Add(last);
        grid._gridView.SelectedItems.Add(first);
        grid.GetSelectedRevisions().Select(revision => revision.ObjectId).Should().Equal(first.ObjectId, last.ObjectId);

        using FormBisect form = new(grid);
        Button start = form.FindControl<Button>("Start")!;
        bool closeDuringApproval = action == "close during approval";
        int confirmations = 0;
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        host.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question, Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(_ =>
        {
            confirmations++;
            if (closeDuringApproval)
            {
                form.Close();
            }

            return WinFormsShims.DialogResult.Yes;
        });
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.ShimHost.MessageBoxHost = host;
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormProcess process)
            {
                return;
            }

            processes.Add(process);
            if (processes.Count != 1)
            {
                return;
            }

            if (action == "change selection")
            {
                grid._gridView.SelectedItems.Remove(first);
                grid._gridView.SelectedItems.Add(other);
            }
            else if (action == "repeat start")
            {
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        });
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (processes.LastOrDefault() is { IsVisible: true } process)
            {
                if (process.GetOkButton().IsEnabled)
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));

        try
        {
            form.Show();
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            confirmations.Should().Be(1);
            processes.Should().HaveCount(closeDuringApproval ? 1 : 3);
            processes.Should().OnlyContain(process => !process.ErrorOccurred());
            string goodRef = $"refs/bisect/good-{first.ObjectId}";
            module.GitExecutable.RunCommand($"show-ref --verify --quiet {goodRef}", throwOnErrorExit: false)
                .Should().Be(!closeDuringApproval);
            module.GitExecutable.RunCommand("show-ref --verify --quiet refs/bisect/bad", throwOnErrorExit: false)
                .Should().Be(!closeDuringApproval);
            module.GitExecutable.RunCommand($"show-ref --verify --quiet refs/bisect/good-{other.ObjectId}", throwOnErrorExit: false)
                .Should().BeFalse();
            if (!closeDuringApproval)
            {
                module.RevParse("refs/bisect/bad").Should().Be(last.ObjectId);
            }

            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("Start", "BISECT_START")]
    [TestCase("Stop", "index.lock")]
    [TestCase("Good", "refs/bisect/good-{0}.lock")]
    [TestCase("Bad", "refs/bisect/bad.lock")]
    [TestCase("btnSkip", "refs/bisect/skip-{0}.lock")]
    [NonParallelizable]
    public void FormBisect_should_preserve_controls_and_retry_a_rejected_command(string buttonName, string obstructionName)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("bisect-command-retry");
        GitModule module = repository.Module;
        string trackedFile = Path.Combine(module.WorkingDir, "tracked.txt");
        for (int version = 1; version <= 6; version++)
        {
            File.WriteAllText(trackedFile, $"version {version}");
            module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
            module.GitExecutable.RunCommand($"commit --quiet -m version-{version}").Should().BeTrue();
        }

        ObjectId first = module.RevParse("HEAD~5");
        ObjectId last = module.GetCurrentCheckout();
        bool starting = buttonName == "Start";
        bool stopping = buttonName == "Stop";
        if (!starting)
        {
            module.GitExecutable.RunCommand($"bisect start {last} {first}").Should().BeTrue();
        }

        ObjectId current = module.GetCurrentCheckout();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(PlainTextConsoleEmulatorsRegistry.Instance);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        IGitUICommandsSource commandSource = Substitute.For<IGitUICommandsSource>();
        commandSource.UICommands.Returns(commands);
        RevisionGridControl revisionGrid = new() { UICommandsSource = commandSource };
        if (starting)
        {
            GitRevision bad = new(last);
            GitRevision good = new(first);
            revisionGrid._gridView.ItemsSource = new[] { bad, good };
            revisionGrid._gridView.SelectedItems!.Add(bad);
            revisionGrid._gridView.SelectedItems.Add(good);
            revisionGrid.GetSelectedRevisions().Select(revision => revision.ObjectId).Should().Equal(first, last);
        }

        using FormBisect form = new(revisionGrid);
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messageHost = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messageHost.Show(
            form,
            Arg.Any<string>(),
            Arg.Any<string>(),
            WinFormsShims.MessageBoxButtons.YesNo,
            WinFormsShims.MessageBoxIcon.Question,
            Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(WinFormsShims.DialogResult.Yes);
        WinFormsShims.ShimHost.MessageBoxHost = messageHost;
        List<FormProcess> processes = [];
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processes.Add(process);
            }
        });
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        using IDisposable closeProcess = DispatcherTimer.Run(() =>
        {
            if (processes.LastOrDefault() is { IsVisible: true } process)
            {
                if (process.GetOkButton().IsEnabled)
                {
                    process.GetOkButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= timeout)
                {
                    process.GetAbortButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        }, TimeSpan.FromMilliseconds(20));

        string obstruction = module.ResolveGitInternalPath(string.Format(obstructionName, current));
        string obstructionFile = starting ? Path.Combine(obstruction, "blocked") : obstruction;
        try
        {
            if (starting)
            {
                Directory.CreateDirectory(obstruction);
            }

            File.WriteAllText(obstructionFile, string.Empty);
            string? expectedStartError = null;
            if (starting)
            {
                ExecutionResult start = module.GitExecutable.Execute(Commands.StartBisect(), throwOnErrorExit: false);
                start.ExitedSuccessfully.Should().BeFalse();
                expectedStartError = start.AllOutput.Trim().ReplaceLineEndings("\n");
                expectedStartError.Should().NotBeEmpty();
            }

            form.Show();
            Button button = form.FindControl<Button>(buttonName)!;
            button.IsEnabled.Should().BeTrue();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            FormProcess rejected = processes[0];
            rejected.ErrorOccurred().Should().BeTrue();
            if (expectedStartError is not null)
            {
                rejected.GetOutputString().Trim().ReplaceLineEndings("\n").Should().Be(expectedStartError);
            }
            else
            {
                rejected.GetOutputString().Should().Contain(Path.GetFileName(obstruction));
            }

            form.IsVisible.Should().BeTrue();
            button.IsEnabled.Should().BeTrue();
            module.InTheMiddleOfBisect().Should().Be(!starting);
            module.GetCurrentCheckout().Should().Be(current);
            messageHost.ReceivedCalls().Should().BeEmpty();
            processes.Should().ContainSingle();

            File.Delete(obstructionFile);
            if (starting)
            {
                Directory.Delete(obstruction);
            }

            processes.Clear();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            processes.Should().HaveCount(starting ? 3 : 1);
            processes.Should().OnlyContain(process => !process.ErrorOccurred());
            form.IsVisible.Should().BeFalse();
            module.InTheMiddleOfBisect().Should().Be(!stopping);
            if (starting)
            {
                module.RevParse("refs/bisect/bad").Should().Be(last);
                module.RevParse($"refs/bisect/good-{first}").Should().Be(first);
            }
            else if (stopping)
            {
                module.GetCurrentCheckout().Should().Be(last);
            }
            else
            {
                string markedRef = obstructionName.Replace(".lock", string.Empty, StringComparison.Ordinal);
                module.RevParse(string.Format(markedRef, current)).Should().Be(current);
            }
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public void FormSparseWorkingCopy_should_construct_with_ui_commands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.Combine(Path.GetTempPath(), "ge-sparse"));
        module.ResolveGitInternalPath("info").Returns(Path.Combine(Path.GetTempPath(), "ge-sparse", ".git", "info"));
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns((string?)null);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSparseWorkingCopy form = new(commands);

        form.GetTestAccessor().Root.Should().NotBeNull();

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTest]
    public void FormSparseWorkingCopy_should_use_the_WinForms_native_client_minimum_and_load_rules()
    {
        string root = Path.Combine(Path.GetTempPath(), $"ge-sparse-{Guid.NewGuid():N}");
        string info = Path.Combine(root, ".git", "info");
        Directory.CreateDirectory(info);
        File.WriteAllText(Path.Combine(info, "sparse-checkout"), "/*");
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(root);
        module.ResolveGitInternalPath("info").Returns(info);
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns("true");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSparseWorkingCopy form = new(commands);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.MinWidth.Should().Be(784);
        form.MinHeight.Should().Be(561);
        form.GetTestAccessor().Editor.Should().NotBeNull();

        form.Close();
        Directory.Delete(root, recursive: true);
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormSparseWorkingCopy_should_apply_the_original_tooltip_timing(bool showTip, bool closeOwner)
    {
        using AppSettingsTestScope settings = new();
        string root = Path.Combine(Path.GetTempPath(), $"ge-sparse-tips-{Guid.NewGuid():N}");
        string info = Path.Combine(root, ".git", "info");
        Directory.CreateDirectory(info);
        File.WriteAllText(Path.Combine(info, "sparse-checkout"), "/*");
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(root);
        module.ResolveGitInternalPath("info").Returns(info);
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns("true");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());

        FormSparseWorkingCopy? form = null;
        try
        {
            form = new FormSparseWorkingCopy(commands);
            Control[] targets = form.GetLogicalDescendants().OfType<Control>()
                .Where(control => ToolTip.GetTip(control) is not null
                    && !control.GetLogicalAncestors().Any(ancestor => ancestor is GitUI.Editor.FileViewer))
                .ToArray();
            targets.Should().HaveCount(4);
            if (!showTip)
            {
                targets.Select(ToolTip.GetShowDelay).Should().Equal(100, 100, 100, 100);
                return;
            }

            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            CheckBox refresh = targets.OfType<CheckBox>().Should().ContainSingle().Subject;
            TaskCompletionSource<long> opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<long> closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            refresh.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToolTip.IsOpenProperty)
                {
                    if (ToolTip.GetIsOpen(refresh))
                    {
                        opening.TrySetResult(Stopwatch.GetTimestamp());
                    }
                    else if (opening.Task.IsCompleted)
                    {
                        closing.TrySetResult(Stopwatch.GetTimestamp());
                    }
                }
            };

            Point position = refresh.TranslatePoint(new Point(20, refresh.Bounds.Height / 2), form)!.Value;
            form.MouseMove(position);
            long opened = await opening.Task.WaitAsync(TimeSpan.FromSeconds(3));
            targets.Where(target => target != refresh).Select(ToolTip.GetShowDelay).Should().Equal(20, 20, 20);
            if (closeOwner)
            {
                form.Close();
                Dispatcher.UIThread.RunJobs();
                form.IsVisible.Should().BeFalse();
                ToolTip.GetIsOpen(refresh).Should().BeFalse();
                return;
            }

            Task winner = await Task.WhenAny(closing.Task, Task.Delay(TimeSpan.FromSeconds(3)));
            winner.Should().BeSameAs(closing.Task, "the original tooltip expires with the pointer stationary");
            long closed = await closing.Task;
            Stopwatch.GetElapsedTime(opened, closed).Should().BeGreaterThan(TimeSpan.FromMilliseconds(750));
            ToolTip.GetIsOpen(refresh).Should().BeFalse();
        }
        finally
        {
            form?.Close();
            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    public void FormSparseWorkingCopy_should_not_emit_translation_keys_of_its_own()
    {
        FormSparseWorkingCopy form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        // The form self-translates through the nested Globalized helper (XLF category "Globalized"),
        // so the form itself contributes no keys under a "FormSparseWorkingCopy" category.
        translation.DidNotReceiveWithAnyArgs().AddTranslationItem(default!, default!, default!, default!);
    }

    [Test]
    public void FormSparseWorkingCopyViewModel_should_describe_the_sparse_checkout_file()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.ResolveGitInternalPath("info").Returns(Path.Combine(Path.GetTempPath(), "ge-sparse-vm", ".git", "info"));
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns((string?)null);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSparseWorkingCopyViewModel model = new(commands);

        model.GetPathToSparseCheckoutFile().FullName.Should().EndWith("sparse-checkout");
        model.IsSparseCheckoutEnabled.Should().BeFalse();
    }

    [Test]
    public void FormSparseWorkingCopyViewModel_should_track_unsaved_changes()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.ResolveGitInternalPath("info").Returns(Path.Combine(Path.GetTempPath(), "ge-sparse-vm2", ".git", "info"));
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns("true");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormSparseWorkingCopyViewModel model = new(commands);

        model.IsSparseCheckoutEnabled.Should().BeTrue();
        model.IsWithUnsavedChanges().Should().BeFalse();

        model.SetRulesTextAsOnDisk("/*");
        model.RulesText = "/*";
        model.IsRulesTextChanged.Should().BeFalse();
        model.IsWithUnsavedChanges().Should().BeFalse();

        model.RulesText = "/docs";
        model.IsRulesTextChanged.Should().BeTrue();
        model.IsWithUnsavedChanges().Should().BeTrue();

        model.RulesText = "/*";
        model.IsWithUnsavedChanges().Should().BeFalse();

        model.IsSparseCheckoutEnabled = false;
        model.IsWithUnsavedChanges().Should().BeTrue();
    }

    [Test]
    public void FormSparseWorkingCopyViewModel_should_adjust_rules_when_disabling_sparse_checkout()
    {
        string root = Path.Combine(Path.GetTempPath(), $"ge-sparse-vm-{Guid.NewGuid():N}");
        string info = Path.Combine(root, ".git", "info");
        Directory.CreateDirectory(info);
        string sparseFile = Path.Combine(info, "sparse-checkout");
        File.WriteAllText(sparseFile, "/src\n#existing");
        IGitModule module = Substitute.For<IGitModule>();
        module.ResolveGitInternalPath("info").Returns(info);
        module.GetEffectiveSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout).Returns("true");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormSparseWorkingCopyViewModel model = new(commands)
        {
            IsRefreshWorkingCopyOnSave = false,
            RulesText = "/src\n#existing",
        };
        model.SetRulesTextAsOnDisk(model.RulesText);
        bool confirmationRaised = false;
        model.ComfirmAdjustingRulesOnDeactRequested += (sender, args) =>
        {
            confirmationRaised = true;
            args.IsCurrentRuleSetEmpty.Should().BeFalse();
        };

        model.IsSparseCheckoutEnabled = false;
        model.SaveChanges();

        confirmationRaised.Should().BeTrue();
        File.ReadAllText(sparseFile).Should().Be($"/*{Environment.NewLine}#/src{Environment.NewLine}#existing");
        module.Received(1).SetSetting(FormSparseWorkingCopyViewModel.SettingCoreSparseCheckout, "false");
        model.IsWithUnsavedChanges().Should().BeFalse();
        Directory.Delete(root, recursive: true);
    }

    private static void AssertBounds(Control? control, double x, double y, double width, double height)
    {
        control.Should().NotBeNull();
        control!.Bounds.Should().Be(new Avalonia.Rect(x, y, width, height));
    }
}
