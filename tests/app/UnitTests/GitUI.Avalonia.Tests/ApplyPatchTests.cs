using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class ApplyPatchTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _applyPatchIgnoreWhitespace;
    private bool _applyPatchSignOff;
    private bool _closeProcessDialog;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _applyPatchIgnoreWhitespace = AppSettings.ApplyPatchIgnoreWhitespace;
        _applyPatchSignOff = AppSettings.ApplyPatchSignOff;
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;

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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.ApplyPatchTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.ApplyPatchIgnoreWhitespace.Value = _applyPatchIgnoreWhitespace;
        AppSettings.ApplyPatchSignOff.Value = _applyPatchSignOff;
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(true)]
    [TestCase(false)]
    public void FormApplyPatch_should_browse_from_the_current_directory_and_keep_the_existing_path_on_cancel(bool select)
    {
        GitModule module = CreateRepository();
        string previousPath = Path.Combine(_workingDirectory, "previous.patch");
        string selectedPath = Path.Combine(_workingDirectory, "selected.patch");
        string currentPath = Environment.CurrentDirectory;
        IStorageFolder currentDirectory = Substitute.For<IStorageFolder>();
        currentDirectory.Path.Returns(new Uri(currentPath));
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(path =>
            string.Equals(Path.TrimEndingDirectorySeparator(path.LocalPath), currentPath, StringComparison.OrdinalIgnoreCase)))
            .Returns(currentDirectory);
        IStorageFile selectedFile = Substitute.For<IStorageFile>();
        selectedFile.Path.Returns(new Uri(selectedPath));
        FilePickerOpenOptions? request = null;
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(options => request = options))
            .Returns(Task.FromResult<IReadOnlyList<IStorageFile>>(select ? [selectedFile] : []));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormApplyPatch form = new(new GitUICommands(_serviceContainer, module));
        form.SetPatchFile(previousPath);
        try
        {
            form.Show();
            form.FindControl<Button>("BrowsePatch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            request.Should().NotBeNull();
            request!.SuggestedStartLocation.Should().BeSameAs(currentDirectory);
            request.FileTypeFilter!.Single().Patterns.Should().Equal("*.patch");
            form.FindControl<TextBox>("PatchFile")!.Text.Should().Be(select ? selectedPath : previousPath);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("accepted")]
    [TestCase("blocked edit")]
    [TestCase("blocked mode change")]
    [TestCase("closed")]
    public async Task FormApplyPatch_file_picker_should_block_source_input_and_cancel_when_closed(string change)
    {
        GitModule module = CreateRepository();
        string previousPath = Path.Combine(_workingDirectory, "previous.patch");
        string selectedPath = Path.Combine(_workingDirectory, "late.patch");
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable picker = InstallDeferredPatchPicker(selectedPath, opened, out Action<bool> reply);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
        using FormApplyPatch form = new(new GitUICommands(_serviceContainer, module));
        form.SetPatchFile(previousPath);
        form.Show();
        try
        {
            TextBox path = form.FindControl<TextBox>("PatchFile")!;
            form.FindControl<Button>("BrowsePatch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opened.Task.WaitAsync(deadline.Token);
            if (change == "blocked edit")
            {
                form.TypeText(path, "blocked");
                path.Text.Should().Be(previousPath);
            }
            else if (change == "blocked mode change")
            {
                form.ClickControl(form.PatchDirMode);
                form.PatchFileMode.IsChecked.Should().BeTrue();
            }
            else if (change == "closed")
            {
                form.Close();
            }

            reply(true);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            path.Text.Should().Be(change == "closed" ? previousPath : selectedPath);
        }
        finally
        {
            reply(false);
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormViewPatch_should_keep_the_file_opened_while_the_picker_is_pending()
    {
        GitModule module = CreateRepository();
        string latePatch = WritePatch("late");
        string currentPatch = WritePatch("current");
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable picker = InstallDeferredPatchPicker(latePatch, opened, out Action<bool> reply);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
        using FormViewPatch form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            form.FindControl<Button>("BrowsePatch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opened.Task.WaitAsync(deadline.Token);
            form.LoadPatch(currentPatch);
            form.GridChangedFiles.ItemCount.Should().Be(1);
            object? currentFile = form.GridChangedFiles.SelectedItem;

            reply(true);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            form.FindControl<TextBox>("PatchFileNameEdit")!.Text.Should().Be(currentPatch);
            form.GridChangedFiles.SelectedItem.Should().BeSameAs(currentFile);
            form.ChangesList.TextEditor.Text.Should().Contain("+current");
        }
        finally
        {
            reply(false);
            form.Close();
        }

        string WritePatch(string name)
        {
            string path = Path.Combine(_workingDirectory, name + ".patch");
            File.WriteAllText(path, $"diff --git a/{name}.txt b/{name}.txt\n--- a/{name}.txt\n+++ b/{name}.txt\n@@ -1 +1 @@\n-old\n+{name}\n");
            return path;
        }
    }

    private IDisposable InstallDeferredPatchPicker(string selectedPath, TaskCompletionSource opened, out Action<bool> reply)
    {
        Uri uri = new(selectedPath);
        IStorageFile file = Substitute.For<IStorageFile>();
        file.Path.Returns(uri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFileFromPathAsync(Arg.Any<Uri>()).Returns(file);
        TaskCompletionSource<IReadOnlyList<IStorageFile>> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(_ => opened.TrySetResult())).Returns(selection.Task);
        reply = accepted => selection.TrySetResult(accepted ? [file] : []);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        return FileRevealTests.InstallStorageFactory(factory);
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void Apply_should_require_a_path_for_the_selected_mode_when_the_other_field_has_a_value(bool fileMode)
    {
        using TranslationTestScope translation = new("");
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetRebaseDir().Returns(Path.Combine(_workingDirectory, "rebase-apply") + Path.DirectorySeparatorChar);
        module.GetPathForGitExecution(Arg.Any<string?>()).Returns(_ => throw new AssertionException("An empty patch path reached Git."));
        module.ApplyPatch(Arg.Any<string>(), Arg.Any<ArgumentString>()).Returns(_ => throw new AssertionException("An empty patch directory reached Git."));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        using FormApplyPatch form = new(commands);
        if (fileMode)
        {
            form.SetPatchDir(_workingDirectory);
            form.SetPatchFile(string.Empty);
        }
        else
        {
            form.SetPatchFile(Path.Combine(_workingDirectory, "previous.patch"));
            form.SetPatchDir(string.Empty);
        }

        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            form.PatchFileMode.IsChecked.Should().Be(fileMode);
            form.PatchDirMode.IsChecked.Should().Be(!fileMode);
            form.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            messages.Received(1).Show(form, "Please select a patch to apply", GitUI.TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);
            module.DidNotReceiveWithAnyArgs().GetPathForGitExecution(default);
            module.DidNotReceiveWithAnyArgs().ApplyPatch(default!, default);
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_construct_and_use_existing_translation_keys()
    {
        FormApplyPatch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "$this", "Text", "Apply patch");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "Abort", "Text", "A&bort patch");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "Apply", "Text", "Apply patch");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "PatchDirMode", "Text", "Patch &directory");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "PatchFileMode", "Text", "Patch &file");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "Skip", "Text", "S&kip patch");
        translation.Received(1).AddTranslationItem(nameof(FormApplyPatch), "_noFileSelectedText", "Text", "Please select a patch to apply");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => call.GetArguments())
            .Where(arguments => Equals(arguments[0], nameof(FormApplyPatch)))
            .Select(arguments => string.Join('.', arguments.Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each FormApplyPatch field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_switch_between_file_and_directory_sources()
    {
        GitModule module = CreateRepository();
        GitUICommands commands = new(_serviceContainer, module);
        FormApplyPatch form = new(commands);
        form.SetPatchDir(_workingDirectory);

        form.Show();

        form.PatchDirMode.IsChecked.Should().BeTrue();
        form.PatchDir.Text.Should().Be(_workingDirectory);
        form.PatchDir.IsEnabled.Should().BeTrue();
        form.BrowseDir.IsEnabled.Should().BeTrue();
        form.PatchFile.IsEnabled.Should().BeFalse();
        form.Apply.IsEnabled.Should().BeTrue();
        form.CaptureRenderedFrame().Should().NotBeNull();
        form.Close();
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_preserve_upstream_designer_button_states_on_load()
    {
        GitModule module = CreateRepository();
        GitUICommands commands = new(_serviceContainer, module);
        FormApplyPatch form = new(commands);

        form.Show();

        Dispatcher.UIThread.RunJobs();
        foreach (string name in new[] { "Status", "dateDataGridViewTextBoxColumn" })
        {
            Border header = form.PatchGrid.FindControl<Border>(name)!;
            TextBlock caption = header.Child.Should().BeOfType<TextBlock>().Which;
            caption.TextLayout.TextLines.Should().NotBeEmpty().And.OnlyContain(line => !line.HasCollapsed);
        }

        form.AddFiles.IsEnabled.Should().BeTrue("the unchanged WinForms load path leaves continuation buttons at their Designer defaults");
        form.Resolved.IsEnabled.Should().BeTrue();
        form.Mergetool.IsEnabled.Should().BeTrue();
        form.Skip.IsEnabled.Should().BeTrue();
        form.Abort.IsEnabled.Should().BeTrue();
        form.Close();
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_apply_a_real_raw_diff()
    {
        GitModule module = CreateRepository();
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "patched line\n");
        string patch = module.GitExecutable.GetOutput(new GitArgumentBuilder("diff"));
        string patchFile = Path.Combine(_workingDirectory, "change.patch");
        File.WriteAllText(patchFile, patch);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--", "tracked.txt" }).Should().BeTrue();

        GitUICommands commands = new(_serviceContainer, module);
        FormApplyPatch form = new(commands);
        form.SetPatchFile(patchFile);
        form.Show();

        form.Apply.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        File.ReadAllText(trackedFile).Should().Be("patched line\n");
        module.GitExecutable.GetOutput(new GitArgumentBuilder("diff")).Should().Contain("+patched line");
        form.IsVisible.Should().BeFalse("a completed patch application closes the dialog like WinForms");
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_keep_a_rejected_mailbox_directory_open_for_retry()
    {
        GitModule module = CreateRepository();
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        string patchDirectory = Directory.CreateDirectory(Path.Combine(_workingDirectory, "mailbox patches")).FullName;
        File.WriteAllText(trackedFile, "mailbox change\n");
        module.GitExecutable.RunCommand("commit --quiet -am mailbox-change").Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("format-patch") { "-1", "-o", patchDirectory.Quote() }).Should().BeTrue();
        string patchFile = Directory.GetFiles(patchDirectory).Should().ContainSingle().Subject;
        byte[] originalPatch = File.ReadAllBytes(patchFile);
        module.GitExecutable.RunCommand("switch --quiet -c apply-mailbox-base HEAD^").Should().BeTrue();
        File.WriteAllText(patchFile, "This file does not contain a Git mailbox patch.");

        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        using FormApplyPatch form = new(new GitUICommands(_serviceContainer, module));
        form.SetPatchDir(patchDirectory);
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();

            Action apply = () => form.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            apply.Should().NotThrow();

            form.IsVisible.Should().BeTrue();
            form.Apply.IsEnabled.Should().BeFalse();
            form.Abort.IsEnabled.Should().BeTrue();
            form.FindControl<TextBox>("PatchDir")!.Text.Should().Be(patchDirectory);
            module.InTheMiddleOfPatch().Should().BeTrue();
            File.ReadAllText(trackedFile).Should().Be("initial line\n");
            messages.Received(1).Show(form, Arg.Is<string>(text => text.Contains("git am --abort", StringComparison.Ordinal)),
                GitUI.TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);

            form.Abort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.InTheMiddleOfPatch().Should().BeFalse();
            form.Apply.IsEnabled.Should().BeTrue();

            File.WriteAllBytes(patchFile, originalPatch);
            apply();

            File.ReadAllText(trackedFile).Should().Be("mailbox change\n");
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_keep_a_rejected_file_open_for_retry()
    {
        GitModule module = CreateRepository();
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "patched line\n");
        string patch = module.GitExecutable.GetOutput(new GitArgumentBuilder("diff"));
        string patchFile = Path.Combine(_workingDirectory, "change.patch");
        File.WriteAllText(patchFile, patch);
        File.WriteAllText(trackedFile, "incompatible line\n");

        GitUICommands commands = new(_serviceContainer, module);
        using FormApplyPatch form = new(commands);
        form.SetPatchFile(patchFile);
        form.Show();

        string? failure = null;
        DateTime timeout = DateTime.UtcNow.AddSeconds(30);
        using (DispatcherTimer.Run(() =>
        {
            if (form.OwnedWindows.OfType<FormProcess>().SingleOrDefault() is not { } process)
            {
                return true;
            }

            if (process.FindControl<Button>("Ok") is { IsEnabled: true } ok)
            {
                failure = process.ErrorOccurred() ? process.GetOutputString() : null;
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return false;
            }

            if (DateTime.UtcNow >= timeout)
            {
                process.FindControl<Button>("Abort")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return false;
            }

            return true;
        }, TimeSpan.FromMilliseconds(20)))
        {
            form.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        failure.Should().Contain("tracked.txt");
        form.IsVisible.Should().BeTrue();
        form.Apply.IsEnabled.Should().BeTrue();
        form.FindControl<TextBox>("PatchFile")!.Text.Should().Be(patchFile);
        File.ReadAllText(trackedFile).Should().Be("incompatible line\n");
        module.InTheMiddleOfPatch().Should().BeFalse();

        File.WriteAllText(trackedFile, "initial line\n");
        form.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        File.ReadAllText(trackedFile).Should().Be("patched line\n");
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormApplyPatch_should_highlight_the_active_action_with_control_text(bool resolved)
    {
        GitModule module = CreateConflictedMailboxPatch();
        if (resolved)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "resolved\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        }

        module.InTheMiddleOfConflictedMerge().Should().Be(!resolved);
        using DialogThemeProbe palette = new();
        using FormApplyPatch form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        palette.Check(() => (resolved ? form.ContinuePanel : form.MergeToolPanel).Background, "GitExtensionsKnownColorControlTextBrush");
        palette.Check(() => (resolved ? form.MergeToolPanel : form.ContinuePanel).Background, "GitExtensionsTransparentBrush");
        foreach (Button action in new[] { form.Mergetool, form.Resolved })
        {
            Border face = action.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
            bool enabled = action == form.Resolved ? resolved : !resolved;
            action.IsEffectivelyEnabled.Should().Be(enabled);
            palette.Check(
                () => face.Background,
                enabled ? "GitExtensionsNativeButtonBackgroundBrush" : "GitExtensionsNativeButtonDisabledBackgroundBrush",
                action == form.Mergetool ? "GitExtensionsKnownColorControlDarkBrush" : null);
        }

        if (!resolved)
        {
            Border chrome = form.SolveMergeConflicts.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Name == "PART_NativeButtonChrome");
            palette.Check(() => chrome.Background, "GitExtensionsMergeConflictsBackgroundBrush");
            palette.Check(() => form.SolveMergeConflicts.Foreground, "GitExtensionsMergeConflictsForegroundBrush");
        }
    }

    [AvaloniaTest]
    public void FormApplyPatch_should_control_and_abort_a_real_conflicted_mailbox_patch()
    {
        GitModule module = CreateConflictedMailboxPatch();
        module.InTheMiddleOfPatch().Should().BeTrue();
        module.InTheMiddleOfConflictedMerge().Should().BeTrue();

        GitUICommands commands = new(_serviceContainer, module);
        FormApplyPatch form = new(commands);
        form.Show();

        form.Apply.IsEnabled.Should().BeFalse();
        form.PatchFileMode.IsEnabled.Should().BeFalse();
        form.AddFiles.IsEnabled.Should().BeTrue();
        form.Mergetool.IsEnabled.Should().BeTrue();
        form.Resolved.IsEnabled.Should().BeFalse();
        form.Skip.IsEnabled.Should().BeTrue();
        form.Abort.IsEnabled.Should().BeTrue();
        form.SolveMergeConflicts.IsVisible.Should().BeTrue();
        form.PatchGrid.PatchFiles.Should().ContainSingle(patchFile => patchFile.IsNext);
        form.CaptureRenderedFrame().Should().NotBeNull("the conflicted patch controller should render headlessly");

        form.Abort.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        module.InTheMiddleOfPatch().Should().BeFalse();
        module.InTheMiddleOfConflictedMerge().Should().BeFalse();
        File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).Should().Be("target line\n");
        form.PatchGrid.PatchFiles.Should().BeEmpty();
        form.Apply.IsEnabled.Should().BeTrue();
        form.Close();
    }

    [AvaloniaTest]
    public void Patch_grid_should_load_the_source_patch_list_when_shown()
    {
        GitModule module = CreateConflictedMailboxPatch();
        GitUICommands commands = new(_serviceContainer, module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        PatchGrid grid = new() { UICommandsSource = source };
        Window window = new() { Content = grid, Width = 800, Height = 300 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            PatchFile applying = grid.PatchFiles.Should().ContainSingle(patch => patch.IsNext).Subject;
            grid.FindControl<ListBox>("Patches")!.SelectedItem.Should().BeSameAs(applying);
        }
        finally
        {
            window.Close();
        }
    }

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        module.SetSetting("core.autocrlf", "false");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }

    private GitModule CreateConflictedMailboxPatch()
    {
        GitModule module = CreateRepository();
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");

        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "patch-source" }).Should().BeTrue();
        File.WriteAllText(trackedFile, "patch line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "patch change".Quote() }).Should().BeTrue();
        string mailboxPatch = module.GitExecutable.GetOutput(new GitArgumentBuilder("format-patch") { "-1", "--stdout" });
        string patchFile = Path.Combine(_workingDirectory, "mailbox.patch");
        File.WriteAllText(patchFile, mailboxPatch);

        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "main" }).Should().BeTrue();
        File.WriteAllText(trackedFile, "target line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "target change".Quote() }).Should().BeTrue();

        ExecutionResult result = module.GitExecutable.Execute(
            new GitArgumentBuilder("am") { "--3way", module.GetPathForGitExecution(patchFile).Quote() },
            throwOnErrorExit: false);
        result.ExitCode.Should().NotBe(0);
        return module;
    }
}
