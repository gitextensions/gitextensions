using System.ComponentModel.Design;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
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
public sealed class ArchiveTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(new GitDirectoryResolver(fileSystem));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.ArchiveTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("Success")]
    [TestCase("Missing revision")]
    [TestCase("No differential paths")]
    [TestCase("No explicit paths")]
    [TestCase("Blocked publication")]
    [TestCase("Cancel")]
    [TestCase("Dismissed while choosing")]
    [TestCase("Closed after Git succeeds")]
    [TestCase("Blocked revision change")]
    [TestCase("Blocked filter change")]
    [TestCase("Blocked format change")]
    [TestCase("Repeated activation")]
    public async Task FormArchive_should_preserve_an_existing_destination_until_Git_succeeds(string action)
    {
        using AppSettingsTestScope settings = new();
        bool closedAfterSuccess = action == "Closed after Git succeeds";
        AppSettings.CloseProcessDialog.Value = !closedAfterSuccess;
        GitModule module = CreateRepositoryWithTwoCommits();
        ObjectId targetRevision = action == "Missing revision"
            ? ObjectId.Parse("deadbeefdeadbeefdeadbeefdeadbeefdeadbeef")
            : module.GetCurrentCheckout();
        string destination = Path.Combine(_workingDirectory, "existing.zip");
        const string previousArchive = "an earlier archive";
        bool blockedDestination = action == "Blocked publication";
        string marker = Path.Combine(destination, "keep.txt");
        if (blockedDestination)
        {
            Directory.CreateDirectory(destination);
            File.WriteAllText(marker, previousArchive);
        }
        else
        {
            File.WriteAllText(destination, previousArchive);
        }

        Uri destinationUri = new(destination);
        int pickerCalls = 0;
        bool dismissed = action == "Dismissed while choosing";
        bool repeated = action == "Repeated activation";
        bool blockedInput = action.StartsWith("Blocked ", StringComparison.Ordinal) && !blockedDestination;
        FormArchive? choosingForm = null;

        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile output = Substitute.For<IStorageFile>();
        output.Path.Returns(destinationUri);
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(_ =>
        {
            PickerAccepted();
            return Task.FromResult(action == "Cancel" ? null : output);
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using ServiceContainer application = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(application);
        using ServiceContainer services = new(application);

        List<FormProcess> operations = [];
        int revisionChoosers = 0;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormChooseCommit chooser)
            {
                revisionChoosers++;
                Dispatcher.UIThread.Post(chooser.Close);
            }

            if (window is FormProcess process)
            {
                operations.Add(process);
                Button ok = process.FindControl<Button>("Ok")!;
                ok.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsEnabledProperty && ok.IsEnabled)
                    {
                        CloseProcessWhenReady();
                    }
                };
                if (ok.IsEnabled && process.ErrorOccurred())
                {
                    CloseProcessWhenReady();
                }

                void CloseProcessWhenReady()
                {
                    if (closedAfterSuccess || process.ErrorOccurred())
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            process.Close();
                            if (closedAfterSuccess)
                            {
                                choosingForm!.Close();
                            }
                        });
                    }
                }
            }
        });
        using FormArchive form = new(new GitUICommands(services, module)) { SelectedRevision = new GitRevision(targetRevision) };
        choosingForm = form;
        ArchiveControls controls = new(form);
        bool emptyFilter = action is "No differential paths" or "No explicit paths";
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            if (action == "No differential paths")
            {
                form.SetDiffSelectedRevision(form.SelectedRevision);
            }
            else if (action == "No explicit paths")
            {
                controls.PathFilter.IsChecked = true;
                controls.Paths.Text = "\r\n";
            }

            controls.Archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);

            if (emptyFilter)
            {
                File.ReadAllBytes(destination).Should().Equal(System.Text.Encoding.UTF8.GetBytes(previousArchive));
                pickerCalls.Should().Be(0);
                operations.Should().BeEmpty();
                form.IsVisible.Should().BeTrue();
                messages.Received(1).Show(
                    form,
                    action == "No differential paths" ? "No changes" : "Enter at least one path to archive.",
                    "Save archive as",
                    WinFormsShims.MessageBoxButtons.OK,
                    WinFormsShims.MessageBoxIcon.Exclamation,
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
                controls.PathFilter.IsChecked.Should().Be(action == "No explicit paths");
                controls.RevisionFilter.IsChecked.Should().Be(action == "No differential paths");
                return;
            }

            pickerCalls.Should().Be(1);
            revisionChoosers.Should().Be(0);
            if (dismissed)
            {
                File.ReadAllText(destination).Should().Be(previousArchive);
                operations.Should().BeEmpty();
                form.IsVisible.Should().BeFalse();
                Directory.EnumerateFiles(_workingDirectory, ".gitextensions-*.tmp").Should().BeEmpty();
                return;
            }

            if (closedAfterSuccess)
            {
                operations.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
                File.ReadAllText(destination).Should().Be(previousArchive);
                form.IsVisible.Should().BeFalse();
                Directory.EnumerateFiles(_workingDirectory, ".gitextensions-*.tmp").Should().BeEmpty();
                return;
            }

            if (blockedDestination)
            {
                File.ReadAllText(marker).Should().Be(previousArchive);
                operations.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
                form.IsVisible.Should().BeTrue();
                form.SelectedRevision!.ObjectId.Should().Be(targetRevision);
                messages.Received(1).Show(
                    form, Arg.Any<string>(), GitUI.TranslatedStrings.Error,
                    WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                    Arg.Any<WinFormsShims.MessageBoxDefaultButton>());

                File.Delete(marker);
                Directory.Delete(destination);
                controls.Archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);
                pickerCalls.Should().Be(2);
                operations.Should().HaveCount(2);
                operations[1].ErrorOccurred().Should().BeFalse();
                form.IsVisible.Should().BeFalse();
                Directory.EnumerateFiles(_workingDirectory, ".gitextensions-*.tmp").Should().BeEmpty();
                using ZipArchive retriedArchive = ZipFile.OpenRead(destination);
                retriedArchive.GetEntry("tracked.txt").Should().NotBeNull();
                return;
            }

            if (blockedInput || action is "Success" or "Repeated activation")
            {
                using ZipArchive archive = ZipFile.OpenRead(destination);
                ZipArchiveEntry entry = archive.GetEntry("tracked.txt")
                    ?? throw new AssertionException("The archive did not contain tracked.txt.");
                using StreamReader reader = new(entry.Open());
                (await reader.ReadToEndAsync()).Should().Be("second");
                operations.Should().ContainSingle().Which.ErrorOccurred().Should().BeFalse();
            }
            else
            {
                File.ReadAllText(destination).Should().Be(previousArchive);
                if (action == "Cancel")
                {
                    operations.Should().BeEmpty();
                }
                else
                {
                    operations.Should().ContainSingle().Which.ErrorOccurred().Should().BeTrue();
                    form.IsVisible.Should().BeTrue();
                    form.SelectedRevision!.ObjectId.Should().Be(targetRevision);

                    form.SelectedRevision = new GitRevision(module.GetCurrentCheckout());
                    controls.Archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);
                    pickerCalls.Should().Be(2);
                    operations.Should().HaveCount(2);
                    operations[1].ErrorOccurred().Should().BeFalse();
                    using ZipArchive retriedArchive = ZipFile.OpenRead(destination);
                    retriedArchive.GetEntry("tracked.txt").Should().NotBeNull();
                }
            }

            Directory.EnumerateFiles(_workingDirectory, ".gitextensions-*.tmp").Should().BeEmpty();
        }
        finally
        {
            hostField.SetValue(null, previousHost);
            foreach (FormProcess process in operations)
            {
                process.Close();
            }

            if (form.IsVisible)
            {
                form.Close();
            }
        }

        void PickerAccepted()
        {
            pickerCalls++;
            if (dismissed)
            {
                choosingForm!.Close();
            }
            else if (blockedInput || repeated)
            {
                FormArchive form = choosingForm!;
                ArchiveControls current = new(form);
                Control input = action switch
                {
                    "Blocked revision change" => form.FindControl<Button>("btnChooseRevision")!,
                    "Blocked filter change" => current.PathFilter,
                    "Blocked format change" => current.Tar,
                    _ => current.Archive,
                };
                form.ClickControl(input);
                current.PathFilter.IsChecked.Should().BeFalse();
                current.Zip.IsChecked.Should().BeTrue();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, "accept")]
    [TestCase(true, "accept")]
    [TestCase(false, "blocked filter")]
    [TestCase(true, "blocked filter")]
    [TestCase(false, "close")]
    [TestCase(true, "close")]
    public void FormArchive_should_keep_filter_input_blocked_during_revision_selection(bool comparison, string action)
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        GitRevision latest = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
        GitRevision previous = module.GetRevision(latest.ParentIds!.Single(), shortFormat: true, loadRefs: false);
        using ServiceContainer services = new();
        GitExtensions.ServiceContainerRegistry.RegisterServices(services);
        using FormArchive form = new(new GitUICommands(services, module)) { SelectedRevision = previous };
        form.SetDiffSelectedRevision(previous);
        ArchiveControls controls = new(form);
        Exception? pickerFailure = null;
        int accepted = 0;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormChooseCommit>((chooser, _) =>
            chooser.InvokeAndForget(async () =>
            {
                try
                {
                    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                    RevisionGridControl grid = chooser.FindControl<RevisionGridControl>("revisionGrid")!;
                    while (chooser.SelectedRevision?.ObjectId != previous.ObjectId)
                    {
                        await Task.Delay(20, deadline.Token);
                    }

                    grid.SetSelectedRevision(latest.ObjectId).Should().BeTrue();
                    while (chooser.SelectedRevision?.ObjectId != latest.ObjectId)
                    {
                        await Task.Delay(20, deadline.Token);
                    }

                    if (action == "close")
                    {
                        form.Close();
                        return;
                    }

                    if (action == "blocked filter")
                    {
                        form.ClickControl(controls.PathFilter);
                        controls.PathFilter.IsChecked.Should().BeFalse();
                    }

                    chooser.ClickControl(chooser.FindControl<Button>("btnOK")!);
                    accepted++;
                }
                catch (Exception exception)
                {
                    pickerFailure = exception;
                    chooser.Close();
                }
            }));

        form.Show();
        try
        {
            Button choose = comparison ? controls.ChooseDiffRevision : form.FindControl<Button>("btnChooseRevision")!;
            choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            pickerFailure.Should().BeNull();
            bool chose = action != "close";
            accepted.Should().Be(chose ? 1 : 0);
            form.SelectedRevision!.ObjectId.Should().Be(chose && !comparison ? latest.ObjectId : previous.ObjectId);
            controls.DiffHeader.Should().Be(chose && comparison ? latest.ObjectId.ToShortString() : previous.ObjectId.ToShortString());
            form.IsVisible.Should().Be(chose);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(594, 571)]
    [TestCase(720, 650)]
    public void FormArchive_should_anchor_the_save_action_and_format_group_to_the_footer(int width, int height)
    {
        using FormArchive form = new();
        Button save = form.FindControl<Button>("buttonArchiveRevision")!;
        HeaderedContentControl formats = form.FindControl<HeaderedContentControl>("groupBox1")!;
        Control panel = (Control)form.Content!;
        form.Content = null;
        panel.Measure(new Size(width, height));
        panel.Arrange(new Rect(0, 0, width, height));
        Control footer = (Control)save.Parent!;
        footer.Bounds.Bottom.Should().Be(height);
        save.Bounds.Right.Should().Be(width - 3);
        formats.Bounds.Right.Should().Be(save.Bounds.Left - 6);
        save.Bounds.Bottom.Should().Be(footer.Bounds.Height - 1);
        formats.Bounds.Bottom.Should().Be(save.Bounds.Bottom);
        save.IsDefault.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormArchive_should_keep_the_dynamic_revision_header_out_of_translation()
    {
        using FormArchive form = new();
        GitRevision revision = new(ObjectId.Parse("abcdef0123456789abcdef0123456789abcdef01"));
        form.SetDiffSelectedRevision(revision);
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.FindControl<HeaderedContentControl>("gbDiffRevision")!.Header.Should().Be(revision.ObjectId.ToShortString());
        translation.DidNotReceive().AddTranslationItem(nameof(FormArchive), "gbDiffRevision", "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    public void FormArchive_should_construct_with_zip_and_no_file_filter_selected()
    {
        FormArchive form = new();
        ArchiveControls accessor = new(form);

        accessor.Archive.Should().NotBeNull();
        accessor.PathFilter.IsChecked.Should().BeFalse();
        accessor.Paths.IsEnabled.Should().BeFalse();
        accessor.RevisionFilter.IsChecked.Should().BeFalse();
        accessor.ChooseDiffRevision.IsEnabled.Should().BeFalse();
        accessor.Tar.IsChecked.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormArchive_should_keep_path_and_revision_filters_mutually_exclusive()
    {
        FormArchive form = new();
        ArchiveControls accessor = new(form);

        accessor.PathFilter.IsChecked = true;

        accessor.Paths.IsEnabled.Should().BeTrue();
        accessor.RevisionFilter.IsChecked.Should().BeFalse();

        accessor.RevisionFilter.IsChecked = true;

        accessor.PathFilter.IsChecked.Should().BeFalse();
        accessor.Paths.IsEnabled.Should().BeFalse();
        accessor.ChooseDiffRevision.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormArchive_should_show_the_selected_comparison_revision()
    {
        GitRevision revision = new(ObjectId.Parse("1111111111111111111111111111111111111111"))
        {
            Author = "Archive Author",
            Subject = "Archive base",
        };
        FormArchive form = new();
        ArchiveControls accessor = new(form);

        form.SetDiffSelectedRevision(revision);

        accessor.RevisionFilter.IsChecked.Should().BeTrue();
        accessor.DiffHeader.Should().Be(revision.ObjectId.ToShortString());
        accessor.DiffAuthor.Should().Be(revision.Author);
        accessor.DiffMessage.Should().Be(revision.Subject);
    }

    [AvaloniaTest]
    public void FormArchive_should_build_platform_agnostic_path_arguments_and_picker_options()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        GitRevision revision = new(ObjectId.Parse("2222222222222222222222222222222222222222"));
        FormArchive form = new(commands) { SelectedRevision = revision };
        ArchiveControls accessor = new(form);
        form.SetPathArgument("first path.txt\r\nsecond.txt\nthird path.txt");

        string pathArgument = accessor.GetPathArgument();
        FilePickerSaveOptions zipOptions = accessor.CreateSaveFileOptions();

        pathArgument.Should().Be("\"first path.txt\" \"second.txt\" \"third path.txt\"");
        zipOptions.Title.Should().Be("Save archive as");
        zipOptions.DefaultExtension.Should().Be("zip");
        zipOptions.FileTypeChoices.Should().ContainSingle().Which.Patterns.Should().Equal("*.zip");
        accessor.Tar.IsChecked = true;
        accessor.CreateSaveFileOptions().DefaultExtension.Should().Be("tar");
        accessor.BuildArchiveArguments(Path.Combine(_workingDirectory, "archive output.tar"))
            .Should().Contain("archive --format=\"tar\"")
            .And.Contain($"--output \"{Path.Combine(_workingDirectory, "archive output.tar")}\"");
    }

    [AvaloniaTest]
    public void FormArchive_should_filter_changed_paths_and_exclude_deleted_files()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        GitRevision current = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
        GitRevision parent = module.GetRevision(current.ParentIds!.Single(), shortFormat: true, loadRefs: false);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormArchive form = new(commands) { SelectedRevision = current };
        form.SetDiffSelectedRevision(parent);

        string pathArgument = GetPathArgumentFromGui(form);

        pathArgument.Should().Contain("\"tracked.txt\"");
        pathArgument.Should().Contain("\"added.txt\"");
        pathArgument.Should().NotContain("deleted.txt");
    }

    [AvaloniaTest]
    public void FormArchive_should_create_a_real_filtered_zip_archive()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        GitRevision current = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormArchive form = new(commands) { SelectedRevision = current };
        form.SetPathArgument("tracked.txt");
        string archivePath = Path.Combine(_workingDirectory, "filtered archive.zip");
        string arguments = BuildArchiveArguments(form, archivePath);

        module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);

        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        archive.Entries.Select(entry => entry.FullName).Should().Equal("tracked.txt");
    }

    [AvaloniaTest]
    [TestCase("-notes.txt", false)]
    [TestCase("-notes.txt", true)]
    [TestCase("notes[old].txt", true)]
    public void FormArchive_should_preserve_the_selected_filename(string fileName, bool compareRevisions)
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        File.WriteAllText(Path.Combine(_workingDirectory, "noteso.txt"), "unselected");
        module.GitExecutable.RunCommand("add -- noteso.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m unselected").Should().BeTrue();
        ObjectId previous = module.GetCurrentCheckout();
        File.WriteAllText(Path.Combine(_workingDirectory, fileName), "selected");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName }).Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m selected").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormArchive form = new(commands) { SelectedRevision = new GitRevision(module.GetCurrentCheckout()) };
        if (compareRevisions)
        {
            form.SetDiffSelectedRevision(new GitRevision(previous));
        }
        else
        {
            form.SetPathArgument(fileName);
        }

        string archivePath = Path.Combine(_workingDirectory, "filtered archive.zip");
        string arguments = BuildArchiveArguments(form, archivePath);
        module.GitExecutable.RunCommand(arguments, throwOnErrorExit: false).Should().BeTrue();

        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        archive.Entries.Select(entry => entry.FullName).Should().Equal(fileName);
    }

    [AvaloniaTest]
    public void FormArchive_should_use_the_existing_translation_keys_once()
    {
        FormArchive form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormArchive), "$this", "Text", "Archive");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "_noRevisionSelected", "Text", "You need to choose a target revision.");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "_saveFileDialogCaption", "Text", "Save archive as");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "_saveFileDialogFilterTar", "Text", "Tar file (*.tar)");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "_saveFileDialogFilterZip", "Text", "Zip file (*.zip)");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "buttonArchiveRevision", "Text", "Save as...");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "checkBoxPathFilter", "Text", "Archive specific paths only");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "checkboxRevisionFilter", "Text", "Take the files that have changed from the revision above to this one and archive only those");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "groupBox1", "Text", "Archive format");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "groupBox2", "Text", "Filter files");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "label1", "Text", "This revision will be archived:");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "label2", "Text", "Choose another\nrevision:");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "label4", "Text", "separate each new path by new line");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "labelAuthorCaption", "Text", "Author:");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "labelDateCaption", "Text", "Commit date:");
        translation.Received(1).AddTranslationItem(nameof(FormArchive), "lblChooseDiffRevision", "Text", "Choose revision to \ncompare with first:");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    private static string BuildArchiveArguments(FormArchive form, string fileName)
        => BuildArchiveArguments(
            null!,
            fileName,
            form.SelectedRevision!.Guid,
            CreateSaveFileOptions(form).DefaultExtension!,
            GetPathArgumentFromGui(form),
            new ArchiveControls(form).RevisionFilter.IsChecked == true);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "BuildArchiveArguments")]
    private static extern string BuildArchiveArguments(
        FormArchive form, string fileName, string revision, string format, string pathArgument, bool compareRevisions);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CreateSaveFileOptions")]
    private static extern FilePickerSaveOptions CreateSaveFileOptions(FormArchive form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetPathArgumentFromGui")]
    private static extern string GetPathArgumentFromGui(FormArchive form);

    private readonly struct ArchiveControls(FormArchive form)
    {
        public Button Archive => form.FindControl<Button>("buttonArchiveRevision")!;
        public Button ChooseDiffRevision => form.FindControl<Button>("btnDiffChooseRevision")!;
        public CheckBox PathFilter => form.FindControl<CheckBox>("checkBoxPathFilter")!;
        public CheckBox RevisionFilter => form.FindControl<CheckBox>("checkboxRevisionFilter")!;
        public TextBox Paths => form.FindControl<TextBox>("textBoxPaths")!;
        public RadioButton Zip => form.FindControl<RadioButton>("_NO_TRANSLATE_radioButtonFormatZip")!;
        public RadioButton Tar => form.FindControl<RadioButton>("_NO_TRANSLATE_radioButtonFormatTar")!;
        public string? DiffAuthor => form.FindControl<TextBlock>("labelAuthor")!.Text;
        public object? DiffHeader => form.FindControl<HeaderedContentControl>("gbDiffRevision")!.Header;
        public string? DiffMessage => form.FindControl<TextBlock>("labelMessage")!.Text;

        public string BuildArchiveArguments(string fileName) => ArchiveTests.BuildArchiveArguments(form, fileName);
        public FilePickerSaveOptions CreateSaveFileOptions() => ArchiveTests.CreateSaveFileOptions(form);
        public string GetPathArgument() => GetPathArgumentFromGui(form);
    }

    private GitModule CreateRepositoryWithTwoCommits()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "first");
        File.WriteAllText(Path.Combine(_workingDirectory, "deleted.txt"), "remove me");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt", "deleted.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "second");
        File.WriteAllText(Path.Combine(_workingDirectory, "added.txt"), "added");
        File.Delete(Path.Combine(_workingDirectory, "deleted.txt"));
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "archive target".Quote() }).Should().BeTrue();
        return module;
    }
}
