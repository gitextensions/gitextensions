using System.ComponentModel.Design;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CommitAndPatchDetailTests
{
    private const string SamplePatch =
        "diff --git a/second.txt b/second.txt\n" +
        "new file mode 100644\n" +
        "index 0000000..3e75765\n" +
        "--- /dev/null\n" +
        "+++ b/second.txt\n" +
        "@@ -0,0 +1 @@\n" +
        "+second\n" +
        "diff --git a/tracked.txt b/tracked.txt\n" +
        "index 5dfcbbf..466b0cc 100644\n" +
        "--- a/tracked.txt\n" +
        "+++ b/tracked.txt\n" +
        "@@ -1 +1 @@\n" +
        "-before\n" +
        "+after\n";

    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CommitPatch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Detail_surfaces_should_construct_with_the_original_control_names()
    {
        FormCommitDiff commitForm = new();
        FormViewPatch patchForm = new();

        commitForm.FindControl<CommitDiff>("CommitDiff").Should().NotBeNull();
        patchForm.FindControl<ListBox>("GridChangedFiles").Should().NotBeNull();
        patchForm.FindControl<FileViewer>("ChangesList").Should().NotBeNull();
        patchForm.FindControl<TextBox>("PatchFileNameEdit").Should().NotBeNull();
        patchForm.FindControl<Button>("BrowsePatch").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormViewPatch_should_reserve_the_splitter_between_the_grid_and_the_unframed_viewer()
    {
        using FormViewPatch form = new();
        form.Show();
        try
        {
            form.UpdateLayout();
            Grid split = form.FindControl<Grid>("splitContainer1")!;
            Control frame = split.Children.OfType<Border>().Single();
            GridSplitter splitter = split.Children.OfType<GridSplitter>().Single();
            frame.Classes.Should().Contain("gitextensions-grid-frame");
            splitter.Bounds.Y.Should().Be(frame.Bounds.Bottom);
            splitter.Bounds.Height.Should().Be(6);
            form.ChangesList.Bounds.Y.Should().Be(splitter.Bounds.Bottom);
            form.ChangesList.Bounds.X.Should().Be(0);
            form.ChangesList.Bounds.Right.Should().Be(split.Bounds.Width);
            form.ChangesList.Bounds.Bottom.Should().Be(split.Bounds.Height);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormViewPatch_should_use_existing_translation_keys_once()
    {
        FormViewPatch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "$this", "Text", "View patch file");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "BrowsePatch", "Text", "Browse");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "File", "HeaderText", "Type");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "FileNameA", "HeaderText", "Filename");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "_patchFileFilterString", "Text", "Patch file (*.Patch)");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "_patchFileFilterTitle", "Text", "Select patch file");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "labelPatch", "Text", "Patch");
        translation.Received(1).AddTranslationItem(nameof(FormViewPatch), "typeDataGridViewTextBoxColumn", "HeaderText", "Change");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => call.GetArguments())
            .Where(arguments => Equals(arguments[0], nameof(FormViewPatch)))
            .Select(arguments => string.Join('.', arguments.Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void FormCommitDiff_should_use_the_existing_title_translation_key_once()
    {
        FormCommitDiff form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCommitDiff), "$this", "Text", "Diff");
    }

    [AvaloniaTest]
    public void FormViewPatch_should_parse_files_and_show_the_selected_fixed_patch()
    {
        GitModule module = CreateRepository(out _);
        GitUICommands commands = new(_serviceContainer, module);
        FormViewPatch form = new(commands);

        form.GetTestAccessor().LoadPatchText(SamplePatch);

        form.GetTestAccessor().Patches.Should().HaveCount(2);
        form.GridChangedFiles.SelectedItem.Should().Be(form.GetTestAccessor().Patches[0]);
        form.ChangesList.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.FixedDiff);
        form.ChangesList.TextEditor.Text.Should().Contain("+second");
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    public async Task FormViewPatch_should_start_browse_in_the_current_directory_and_load_the_selected_patch()
    {
        GitModule module = CreateRepository(out _);
        string patchPath = Path.Combine(_workingDirectory, "sample.patch");
        File.WriteAllText(patchPath, SamplePatch);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFolder currentDirectory = Substitute.For<IStorageFolder>();
        currentDirectory.Path.Returns(new Uri(Environment.CurrentDirectory));
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(uri =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(uri.LocalPath))
                == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.CurrentDirectory)))).Returns(currentDirectory);
        IStorageFile patchFile = Substitute.For<IStorageFile>();
        patchFile.Path.Returns(new Uri(patchPath));
        FilePickerOpenOptions? request = null;
        storage.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(options => request = options))
            .Returns(Task.FromResult<IReadOnlyList<IStorageFile>>([patchFile]));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        FormViewPatch form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            form.FindControl<Button>("BrowsePatch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => form.GridChangedFiles.ItemCount == 2);

            request!.SuggestedStartLocation.Should().BeSameAs(currentDirectory);
            request.FileTypeFilter!.Single().Patterns.Should().Equal("*.patch");
            form.ChangesList.TextEditor.Text.Should().Contain("+second");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormViewPatch_should_keep_the_selected_patch_when_the_filename_header_reorders_rows()
    {
        GitModule module = CreateRepository(out _);
        using FormViewPatch form = new(new GitUICommands(_serviceContainer, module));
        form.GetTestAccessor().LoadPatchText(SamplePatch);
        Patch[] originalOrder = form.GridChangedFiles.Items.Cast<Patch>().ToArray();
        originalOrder.Should().HaveCount(2);
        Patch selectedPatch = originalOrder[1];
        form.GridChangedFiles.SelectedItem = selectedPatch;

        form.Show();
        try
        {
            form.UpdateLayout();
            Border header = form.FindControl<Border>("FileNameA")!;
            Point position = header.TranslatePoint(new Point(8, header.Bounds.Height / 2), form)!.Value;

            form.MouseDown(position, MouseButton.Left, RawInputModifiers.None);
            form.MouseUp(position, MouseButton.Left, RawInputModifiers.None);
            form.GridChangedFiles.Items.Cast<Patch>().Should().Equal(originalOrder.OrderBy(patch => patch.FileNameA, StringComparer.Ordinal));
            form.GridChangedFiles.SelectedItem.Should().BeSameAs(selectedPatch);

            form.MouseDown(position, MouseButton.Left, RawInputModifiers.None);
            form.MouseUp(position, MouseButton.Left, RawInputModifiers.None);
            form.GridChangedFiles.Items.Cast<Patch>().Should().Equal(originalOrder.OrderByDescending(patch => patch.FileNameA, StringComparer.Ordinal));
            form.GridChangedFiles.SelectedItem.Should().BeSameAs(selectedPatch);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormCommitDiff_should_show_real_commit_files_details_and_title()
    {
        GitModule module = CreateRepository(out ObjectId headId);
        GitUICommands commands = new(_serviceContainer, module);
        FormCommitDiff form = new(commands, headId);
        form.Show();
        try
        {
            CommitDiff commitDiff = form.CommitDiff;

            await WaitUntilAsync(() => !string.IsNullOrEmpty(commitDiff.FileViewer.TextEditor.Text));

            commitDiff.FileStatusList.AllItems.Should().ContainSingle();
            commitDiff.FileStatusList.SelectedItem!.Item.Name.Should().Be("tracked.txt");
            commitDiff.CommitInformation.Revision!.ObjectId.Should().Be(headId);
            form.Text.Should().StartWith("Diff - " + headId.ToShortString());
            commitDiff.FileViewer.TextEditor.Text.Should().Contain("+after");
            form.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCommitDiff_should_leave_control_colored_splitter_gaps_between_borderless_panels()
    {
        AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        using FormCommitDiff form = new();
        form.Show();
        try
        {
            form.UpdateLayout();

            CommitDiff detail = form.CommitDiff;
            Grid rows = detail.FindControl<Grid>("splitContainer1")!;
            Grid columns = detail.FindControl<Grid>("splitContainer2")!;
            rows.TryFindResource("GitExtensionsKnownColorControlBrush", form.ActualThemeVariant, out object? controlBrush).Should().BeTrue();
            rows.Background.Should().BeSameAs(controlBrush);
            detail.CommitInformation.Bounds.Height.Should().Be(200);
            (columns.Bounds.Top - detail.CommitInformation.Bounds.Bottom).Should().Be(6);
            detail.FileStatusList.Bounds.Left.Should().Be(0);
            (detail.FileViewer.Bounds.Left - detail.FileStatusList.Bounds.Right).Should().Be(6);
            detail.FileViewer.Bounds.Right.Should().Be(columns.Bounds.Width);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCommitDiff_should_dispose_its_file_diff_sequence_when_closed()
    {
        using FormCommitDiff form = new();
        form.Show();
        CancellationTokenSequence sequence = (CancellationTokenSequence)typeof(CommitDiff).GetField(
            "_viewChangesSequence", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form.CommitDiff)!;
        CancellationToken token = sequence.Next();

        form.Close();

        token.IsCancellationRequested.Should().BeTrue();
        Assert.Throws<OperationCanceledException>(() => sequence.Next());
    }

    [AvaloniaTest]
    public void PatchGrid_double_click_should_route_commits_and_patch_files_to_the_shared_commands()
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitModule module = Substitute.For<IGitModule>();
        commands.Module.Returns(module);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        PatchGrid patchGrid = new() { UICommandsSource = source };

        PatchFile commit = new() { ObjectId = ObjectId.Random() };
        patchGrid.Patches.ItemsSource = new[] { commit };
        patchGrid.Patches.SelectedItem = commit;
        OpenSelectedPatch(patchGrid, patchGrid.Patches, EventArgs.Empty);

        commands.Received(1).StartFormCommitDiff(commit.ObjectId);

        PatchFile patch = new() { FullName = "0001-change.patch" };
        patchGrid.Patches.ItemsSource = new[] { patch };
        patchGrid.Patches.SelectedItem = patch;
        OpenSelectedPatch(patchGrid, patchGrid.Patches, EventArgs.Empty);

        commands.Received(1).StartViewPatchDialog(patch.FullName);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Patches_DoubleClick")]
    private static extern void OpenSelectedPatch(PatchGrid patchGrid, object sender, EventArgs e);

    private GitModule CreateRepository(out ObjectId headId)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "before\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "before" }).Should().BeTrue();

        File.WriteAllText(trackedFile, "after\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "after" }).Should().BeTrue();
        headId = module.GetCurrentCheckout();
        return module;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the condition should be met within the timeout");
    }
}
