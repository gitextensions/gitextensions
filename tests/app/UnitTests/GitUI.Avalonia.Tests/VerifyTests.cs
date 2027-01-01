using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class VerifyTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _closeProcessDialog;

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver resolver = new(fileSystem);
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(resolver);
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(new RepositoryDescriptionProvider(resolver));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.VerifyTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormVerify_should_construct_with_the_original_filters_and_context_actions()
    {
        FormVerify form = new();
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetPreviewRows();

        accessor.ShowCommits.IsChecked.Should().BeTrue();
        accessor.ShowOther.IsChecked.Should().BeFalse();
        accessor.NoReflogs.IsChecked.Should().BeTrue();
        accessor.Warnings.ItemCount.Should().Be(2);
        accessor.CreateTag.IsEnabled.Should().BeTrue();
        accessor.CreateBranch.IsEnabled.Should().BeTrue();
        accessor.SaveAs.IsEnabled.Should().BeFalse();
        accessor.Close.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormVerify_should_filter_rows_and_keep_at_least_one_object_kind_visible()
    {
        FormVerify form = new();
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetPreviewRows();

        accessor.ShowOther.IsChecked = true;
        accessor.Warnings.ItemCount.Should().Be(3);

        accessor.ShowCommits.IsChecked = false;
        accessor.Warnings.ItemCount.Should().Be(1);
        accessor.RawTypes.Should().ContainSingle().Which.Should().StartWith("dangling blob");
        accessor.SaveAs.IsEnabled.Should().BeTrue();

        accessor.ShowOther.IsChecked = false;
        accessor.ShowCommits.IsChecked.Should().BeTrue();
        accessor.Warnings.ItemCount.Should().Be(2);
    }

    [AvaloniaTest]
    public void FormVerify_should_build_fsck_options_sort_rows_and_select_the_filtered_set()
    {
        FormVerify form = new();
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetPreviewRows();
        accessor.FullCheck.IsChecked = true;
        accessor.Unreachable.IsChecked = true;

        accessor.Options.Should().Be(" --unreachable --full --no-reflogs");

        accessor.SortByType();
        accessor.RawTypes.Should().BeInAscendingOrder(StringComparer.Ordinal);

        accessor.SelectAll(selected: true);
        accessor.SelectedCount.Should().Be(2);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormVerify_should_select_all_from_mixed_and_clear_a_checked_header(bool keyboard)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseConsoleEmulatorForCommands.Value = false;
        GitModule module = CreateRepositoryWithUnreachableCommit();
        File.WriteAllText(Path.Combine(_workingDirectory, "content.txt"), "another unreachable change");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "another lost change".Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("reset --hard HEAD~1").Should().BeTrue();

        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        ListBox warnings = accessor.Warnings;
        CheckBox header = form.FindControl<CheckBox>("columnIsLostObjectSelected")!;

        form.Show();
        try
        {
            await WaitForWarningsAsync(warnings);
            warnings.ItemCount.Should().Be(2);
            Border date = form.FindControl<Border>("columnDate")!;
            Grid.GetColumn(((Grid)date.Parent!).Children.OfType<PathIcon>().Single()).Should().Be(1);
            ListBoxItem firstRow = warnings.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Subject;
            CheckBox rowCheckBox = firstRow.GetVisualDescendants().OfType<CheckBox>().Single();
            rowCheckBox.Classes.Should().Contain("gitextensions-grid-check");
            ((Grid)rowCheckBox.Parent!).Children.OfType<Border>().Where(item => !item.IsHitTestVisible).Should().HaveCount(6);
            Click(rowCheckBox);
            accessor.SelectedCount.Should().Be(1);
            header.IsChecked.Should().BeNull();

            ActivateHeader();
            accessor.SelectedCount.Should().Be(2);
            header.IsChecked.Should().BeTrue();

            ActivateHeader();
            accessor.SelectedCount.Should().Be(0);
            header.IsChecked.Should().BeFalse();
        }
        finally
        {
            form.Close();
        }

        void ActivateHeader()
        {
            if (keyboard)
            {
                header.Focus().Should().BeTrue();
                form.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
                form.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
            }
            else
            {
                Click(header);
            }
        }

        void Click(Control target)
        {
            form.UpdateLayout();
            Point point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, form)!.Value;
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaTest]
    public void FormVerify_should_open_the_selected_object_in_the_read_only_FormEdit_twin()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.ShowObject(Arg.Any<ObjectId>(), Arg.Any<bool>()).Returns("recovered object content");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormVerify form = new(commands);
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetPreviewRows();

        FormEdit? view = accessor.CreateCurrentItemView();
        view.Should().NotBeNull();
        using FormEdit actualView = view!;

        actualView.IsReadOnly.Should().BeTrue();
        actualView.FindControl<GitUI.Editor.FileViewer>("Viewer")!.GetText().Should().Be("recovered object content");
    }

    [AvaloniaTest]
    public void FormVerify_should_describe_an_unreadable_object_without_failing_the_read_only_view()
    {
        ExternalOperationException error = new(command: "git", arguments: "show", workingDirectory: Path.GetTempPath(), innerException: new Exception("fatal: bad object"));
        IGitModule module = Substitute.For<IGitModule>();
        module.ShowObject(Arg.Any<ObjectId>(), Arg.Any<bool>()).Returns(_ => throw error);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormVerify form = new(commands);
        try
        {
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.SetPreviewRows();
            FormEdit? view = accessor.CreateCurrentItemView();
            view.Should().NotBeNull();
            using FormEdit actualView = view!;
            actualView.IsReadOnly.Should().BeTrue();
            actualView.FindControl<GitUI.Editor.FileViewer>("Viewer")!.GetText().Should()
                .StartWith("Object could not be read. It may be corrupted or no longer available.")
                .And.Contain(error.Message);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormVerify_should_clear_the_preview_when_the_filter_has_no_objects()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            FileViewer viewer = form.FindControl<FileViewer>("fileViewer")!;
            await WaitForWarningsAsync(accessor.Warnings);
            viewer.GetText().Should().NotBeEmpty();

            accessor.ShowCommits.IsChecked = false;

            accessor.ShowOther.IsChecked.Should().BeTrue();
            accessor.Warnings.Items.Should().BeEmpty();
            viewer.GetText().Should().BeEmpty();
            accessor.CreateCurrentItemView().Should().BeNull();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormVerify_should_sort_completed_blob_types_without_losing_the_preview()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        WriteBlob("details.json", "{}");
        WriteBlob("details.cpp", "#include <stdio.h>");
        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.ShowOther.IsChecked = true;
            accessor.ShowCommits.IsChecked = false;
            accessor.Warnings.Items.Should().HaveCount(2);
            FileViewer viewer = form.FindControl<FileViewer>("fileViewer")!;
            object firstBlob = accessor.Warnings.Items[0]!;
            accessor.Warnings.SelectedItem = firstBlob;
            string expected = viewer.GetText();
            expected.Should().NotBeEmpty();
            accessor.SortByType();

            for (int attempt = 0; attempt < 100 && accessor.RawTypes.Any(rawType => !rawType.Contains("seemingly", StringComparison.Ordinal)); attempt++)
            {
                await Task.Delay(20);
            }

            accessor.RawTypes.Should().Equal("dangling blob (seemingly: cpp)", "dangling blob (seemingly: json)");
            accessor.Warnings.SelectedItem.Should().BeSameAs(firstBlob);
            viewer.GetText().Should().Be(expected);
        }
        finally
        {
            form.Close();
        }

        void WriteBlob(string fileName, string content)
        {
            string path = Path.Combine(module.WorkingDir, fileName);
            File.WriteAllText(path, content);
            string hash = module.GitExecutable.GetOutput(new GitArgumentBuilder("hash-object") { "-w", "--", path.Quote() }).Trim();
            ObjectId.TryParse(hash, out _).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormVerify_should_view_objects_only_when_double_clicking_a_data_column(bool useEmbeddedTerminal)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseConsoleEmulatorForCommands.Value = useEmbeddedTerminal;
        AppSettings.ConsoleEmulatorName.Value = "EmbeddedTerminal";
        GitModule module = CreateRepositoryWithUnreachableCommit();
        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        ListBox warnings = form.GetTestAccessor().Warnings;
        List<FormEdit> opened = [];
        string expected = module.ShowObject(module.RevParse("HEAD@{1}"), returnRaw: false)!;
        List<(string Text, string? Copied, bool Owned, bool RemainedReadOnly)> viewed = [];
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormEdit editor)
            {
                opened.Add(editor);
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(editor);
                        FileViewer viewer = editor.FindControl<FileViewer>("Viewer")!;
                        editor.UpdateLayout();
                        editor.ClickControl(viewer.TextEditor.TextArea);
                        editor.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
                        editor.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
                        string? copied = DispatcherPump.Wait(() => editor.Clipboard!.TryGetTextAsync());
                        editor.KeyTextInput("do not modify the lost object");
                        viewed.Add((viewer.GetText(), copied, ReferenceEquals(editor.Owner, form), editor.IsReadOnly));
                        editor.PressKey(Key.Escape, PhysicalKey.Escape);
                        if (editor.IsVisible)
                        {
                            editor.PressKey(Key.Escape, PhysicalKey.Escape);
                        }
                    }
                    finally
                    {
                        if (editor.IsVisible)
                        {
                            editor.Close();
                        }
                    }
                });
            }
        });

        form.Show();
        try
        {
            await WaitForWarningsAsync(warnings);
            ListBoxItem item = warnings.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Subject;
            Grid row = item.GetVisualDescendants().OfType<Grid>().Single(grid => grid.ColumnDefinitions.Count == 7);
            TextBlock subject = row.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == 3);

            DoubleClick(subject.TranslatePoint(new Rect(subject.Bounds.Size).Center, form)!.Value);
            opened.Should().ContainSingle().Which.IsReadOnly.Should().BeTrue();
            (string text, string? copied, bool owned, bool readOnly) = viewed.Should().ContainSingle().Which;
            text.Should().Be(expected).And.Contain("lost change");
            copied!.ReplaceLineEndings("\n").Should().Be(text.ReplaceLineEndings("\n"));
            owned.Should().BeTrue();
            readOnly.Should().BeTrue();
            warnings.SelectedItem.Should().NotBeNull();
            warnings.IsKeyboardFocusWithin.Should().BeTrue();
            File.ReadAllText(Path.Combine(_workingDirectory, "content.txt")).Should().Be("reachable");
            module.GetRefs(RefsFilter.Tags).Should().BeEmpty();

            Point checkboxColumn = row.TranslatePoint(new Point(1, row.Bounds.Height / 2), form)!.Value;
            DoubleClick(checkboxColumn);
            opened.Should().ContainSingle("the unchecked area of the selection column must not open a viewer");
        }
        finally
        {
            form.Close();
        }

        void DoubleClick(Point point)
        {
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaTest]
    public async Task FormVerify_should_route_the_original_shortcuts_with_the_context_menu_closed()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        ListBox warnings = form.GetTestAccessor().Warnings;
        int branchDialogs = 0;
        int tagDialogs = 0;
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormCreateBranch branch)
            {
                branchDialogs++;
                Dispatcher.UIThread.Post(branch.Close);
            }
            else if (window is FormCreateTag tag)
            {
                tagDialogs++;
                Dispatcher.UIThread.Post(tag.Close);
            }
        });

        form.Show();
        try
        {
            await WaitForWarningsAsync(warnings);
            form.FindControl<Button>("btnCloseDialog")!.Focus().Should().BeTrue();
            warnings.ContextMenu!.IsOpen.Should().BeFalse();

            form.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.Control);

            branchDialogs.Should().Be(1);
            form.FindControl<Button>("btnCloseDialog")!.Focus();
            form.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            tagDialogs.Should().Be(1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    public async Task FormVerify_should_start_Ctrl_S_in_the_repository_and_save_the_selected_blob()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        string originalPath = Path.Combine(_workingDirectory, "orphan.txt");
        string targetPath = Path.Combine(_workingDirectory, "recovered.txt");
        const string content = "An unattached blob";
        File.WriteAllText(originalPath, content);
        string blob = module.GitExecutable.GetOutput(new GitArgumentBuilder("hash-object") { "-w", "--", originalPath.Quote() }).Trim();
        ObjectId.TryParse(blob, out _).Should().BeTrue();

        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFolder repository = Substitute.For<IStorageFolder>();
        repository.Path.Returns(new Uri(Path.GetFullPath(module.WorkingDir)));
        storage.TryGetFolderFromPathAsync(Arg.Is<Uri>(uri =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(uri.LocalPath))
                == Path.TrimEndingDirectorySeparator(Path.GetFullPath(module.WorkingDir)))).Returns(repository);
        IStorageFile result = Substitute.For<IStorageFile>();
        result.Path.Returns(new Uri(targetPath));
        FilePickerSaveOptions? request = null;
        storage.SaveFilePickerAsync(Arg.Do<FilePickerSaveOptions>(options => request = options)).Returns(result);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        FormVerify form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.ShowOther.IsChecked = true;
            accessor.ShowCommits.IsChecked = false;
            await WaitForWarningsAsync(accessor.Warnings);
            accessor.RawTypes.Should().ContainSingle().Which.Should().StartWith("dangling blob");
            accessor.SortByType();
            form.FindControl<Button>("btnCloseDialog")!.Focus().Should().BeTrue();
            accessor.Warnings.ContextMenu!.IsOpen.Should().BeFalse();
            form.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);

            request.Should().NotBeNull();
            request!.SuggestedStartLocation.Should().BeSameAs(repository);
            request.SuggestedFileName.Should().Be($"LOST_FOUND_{blob}.txt");
            File.ReadAllText(targetPath).Should().Be(content);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task FormVerify_should_preserve_the_destination_if_the_blob_disappears_during_the_picker(bool pruned, bool dismissed)
    {
        using TranslationTestScope translation = new("");
        GitModule module = CreateRepositoryWithUnreachableCommit();
        const string content = "An unattached blob";
        const string previousExport = "an earlier export";
        string originalPath = Path.Combine(_workingDirectory, "orphan.txt");
        string targetPath = Path.Combine(_workingDirectory, "recovered.txt");
        File.WriteAllText(originalPath, content);
        File.WriteAllText(targetPath, previousExport);
        string blob = module.GitExecutable.GetOutput(new GitArgumentBuilder("hash-object") { "-w", "--", originalPath.Quote() }).Trim();
        ObjectId.TryParse(blob, out _).Should().BeTrue();
        string looseObject = Path.Combine(_workingDirectory, ".git", "objects", blob[..2], blob[2..]);
        File.Exists(looseObject).Should().BeTrue();

        int selections = 0;
        FormVerify? choosingForm = null;
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile result = Substitute.For<IStorageFile>();
        Uri targetUri = new(targetPath);
        result.Path.Returns(targetUri);
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(_ =>
        {
            ChooseDestination();
            return result;
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using ServiceContainer services = new(_serviceContainer);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo host = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = host.GetValue(null);
        using FormVerify form = new(new GitUICommands(services, module));
        choosingForm = form;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.ShowOther.IsChecked = true;
            accessor.ShowCommits.IsChecked = false;
            await WaitForWarningsAsync(accessor.Warnings);
            accessor.RawTypes.Should().ContainSingle().Which.Should().StartWith("dangling blob");
            form.FindControl<Button>("btnCloseDialog")!.Focus().Should().BeTrue();
            form.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);

            selections.Should().Be(1);
            File.ReadAllText(targetPath).Should().Be(pruned || dismissed ? previousExport : content);
            if (pruned)
            {
                messages.ReceivedWithAnyArgs(1).Show(default, default, default, default, default, default);
                messages.ReceivedCalls().Single().GetArguments()[1].Should().Be("Object could not be read. It may be corrupted or no longer available.");
            }
            else
            {
                messages.ReceivedCalls().Should().BeEmpty();
            }
        }
        finally
        {
            try
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
            finally
            {
                host.SetValue(null, previousHost);
            }
        }

        void ChooseDestination()
        {
            selections++;
            if (dismissed)
            {
                choosingForm!.Close();
            }

            if (pruned)
            {
                File.SetAttributes(looseObject, File.GetAttributes(looseObject) & ~FileAttributes.ReadOnly);
                File.Delete(looseObject);
                File.Exists(looseObject).Should().BeFalse();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("confirmed")]
    [TestCase("declined")]
    [TestCase("closed")]
    public async Task FormVerify_should_only_prune_from_its_accepted_and_open_dialog(string outcome)
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        string path = Path.Combine(_workingDirectory, "prune-test.txt");
        File.WriteAllText(path, "An unreachable loose blob.");
        string objectId = module.GitExecutable.GetOutput(new GitArgumentBuilder("hash-object") { "-w", "--", path.Quote() }).Trim();
        ObjectId.Parse(objectId).Should().NotBeNull();
        string looseObject = Path.Combine(module.ResolveGitInternalPath("objects"), objectId[..2], objectId[2..]);
        File.Exists(looseObject).Should().BeTrue();
        File.SetLastWriteTimeUtc(looseObject, DateTime.UtcNow.AddDays(-7));

        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        Button remove = form.FindControl<Button>("Remove")!;
        FieldInfo field = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = field.GetValue(null);
        int confirmations = 0;
        int pruneProcesses = 0;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess { ProcessArguments: "prune" })
            {
                pruneProcesses++;
            }
        });

        using IDisposable confirmation = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            if (++confirmations > 1)
            {
                dialog.AnswerMessageBox(accept: false);
                return;
            }

            form.ClickControl(remove);
            if (outcome == "closed")
            {
                form.Close();
            }
            else
            {
                dialog.AnswerMessageBox(outcome != "declined");
            }
        });

        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        try
        {
            form.Show();
            await WaitForWarningsAsync(form.GetTestAccessor().Warnings);

            form.ClickControl(remove);

            confirmations.Should().Be(1);
            pruneProcesses.Should().Be(outcome == "confirmed" ? 1 : 0);
            File.Exists(looseObject).Should().Be(outcome != "confirmed");
            form.IsVisible.Should().Be(outcome != "closed");
        }
        finally
        {
            form.Close();
            field.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public void FormVerify_should_preserve_readable_metadata_when_a_commit_is_missing_and_read_annotated_tags()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        ObjectId commit = module.RevParse("HEAD@{1}");
        module.GitExecutable.RunCommand("tag -a sample -m annotation -m body").Should().BeTrue();
        ObjectId tag = ObjectId.Parse(module.GitExecutable.GetOutput("rev-parse refs/tags/sample").Trim())!;
        module.GitExecutable.RunCommand("tag -d sample").Should().BeTrue();
        ObjectId missing = ObjectId.Random();
        string output = $"unreachable commit {commit}\nunreachable commit {missing}\nunreachable tag {tag}\n";

        IReadOnlyList<(string RawType, string ObjectId, string? Subject)> objects = FormVerifyTestSupport.Accessor.Parse(module, output);

        objects.Should().Contain(item => item.ObjectId == commit.ToString() && item.Subject == "lost change");
        objects.Should().Contain(item => item.ObjectId == tag.ToString() && item.Subject == "sample:annotation");
    }

    [AvaloniaTest]
    public async Task FormVerify_should_copy_the_selected_commit_and_its_parent()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        using FormVerify form = new(new GitUICommands(_serviceContainer, module));
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(form);
        FormVerifyTestSupport.Accessor accessor = form.GetTestAccessor();
        ListBox warnings = accessor.Warnings;
        form.Show();
        try
        {
            await WaitForWarningsAsync(warnings);
            warnings.SelectedIndex = accessor.RawTypes.ToList().FindIndex(type => type.EndsWith("commit", StringComparison.Ordinal));
            warnings.SelectedIndex.Should().BeGreaterThanOrEqualTo(0);
            await CopyAsync("copyHashToolStripMenuItem", module.RevParse("HEAD@{1}"));
            await CopyAsync("copyParentHashToolStripMenuItem", module.RevParse("HEAD"));
        }
        finally
        {
            form.Close();
        }

        async Task CopyAsync(string name, ObjectId expected)
        {
            MenuItem command = warnings.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == name);
            command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            (await form.Clipboard!.TryGetTextAsync()).Should().Be(expected.ToString());
        }
    }

    [AvaloniaTest]
    public void FormVerify_should_parse_unreachable_objects_from_a_real_repository()
    {
        GitModule module = CreateRepositoryWithUnreachableCommit();
        ObjectId unreachableCommit = module.RevParse("HEAD@{1}");
        string output = module.GitExecutable.GetOutput("fsck-objects --unreachable --no-reflogs");

        IReadOnlyList<(string RawType, string ObjectId, string? Subject)> objects = FormVerifyTestSupport.Accessor.Parse(module, output);

        objects.Should().Contain(item => item.RawType == "unreachable commit"
            && item.ObjectId == unreachableCommit.ToString()
            && item.Subject == "lost change");
        objects.Should().Contain(item => item.RawType == "unreachable blob");
        objects.Should().Contain(item => item.RawType == "unreachable tree");
    }

    [AvaloniaTest]
    public void FormVerify_should_emit_the_source_authored_layout_and_grid_contract()
    {
        FormVerify form = new();
        try
        {
            form.GetTestAccessor().SetPreviewRows();
            form.Width = 859;
            form.Height = 575;
            form.SizeToContent = SizeToContent.Manual;
            form.Show();
            Dispatcher.UIThread.RunJobs();

            CaptureSurface surface = new AvaloniaControlTreeReader(form, renderScale: 1)
                .ReadPrimary(form, new PixelSize(859, 575));
            IReadOnlyDictionary<string, CaptureNode> nodes = Flatten(surface.Root)
                .Where(node => node.FieldName is not null || node.Name is not null)
                .GroupBy(node => node.FieldName ?? node.Name!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            surface.Root.BoundsDip.Should().Be(new CaptureRectangleF { X = 0, Y = 0, Width = 859, Height = 575 });
            CaptureRectangleF top = nodes["panel2"].BoundsDip;
            top.Width.Should().Be(859);
            nodes["flowLayoutPanel1"].Padding.Dip.Should().Be(new CaptureThicknessF { Left = 5, Top = 5, Right = 5, Bottom = 5 });
            TextBlock instruction = form.FindControl<TextBlock>("label1")!;
            Control topPanel = form.FindControl<Control>("panel2")!;
            instruction.TranslatePoint(new Point(0, instruction.Bounds.Height), topPanel)!.Value.Y
                .Should().BeLessThanOrEqualTo(topPanel.Bounds.Height);
            nodes["splitContainer1"].BoundsDip.Should().Be(new CaptureRectangleF { X = 0, Y = top.Height, Width = 859, Height = 508 - top.Height });
            nodes["Warnings"].BoundsDip.Should().Be(new CaptureRectangleF { X = 0, Y = 0, Width = 700, Height = 508 - top.Height });
            nodes["Warnings"].ControlKind.Should().Be("dataGrid");
            nodes["Warnings"].Columns.Select(column => column.FieldName).Should().Equal(
                "columnIsLostObjectSelected",
                "columnDate",
                "columnType",
                "columnSubject",
                "columnAuthor",
                "columnHash",
                "columnParent");
            CheckBox fullCheck = form.GetTestAccessor().FullCheck;
            TextBlock caption = fullCheck.GetVisualDescendants().OfType<TextBlock>().Single();
            caption.TextLayout.TextLines.Should().Contain(line => line.Length > 0 && line.FirstTextSourceIndex > 0);
            caption.Bounds.Height.Should().BeGreaterThanOrEqualTo(caption.TextLayout.Height);
            caption.TranslatePoint(new Point(0, caption.Bounds.Height), topPanel)!.Value.Y
                .Should().BeLessThanOrEqualTo(topPanel.Bounds.Height);
            IReadOnlyList<CaptureColumn> columns = nodes["Warnings"].Columns;
            columns[0].WidthDip.Should().Be(20);
            columns[1].WidthDip.Should().BeGreaterThan(56);
            columns[2].WidthDip.Should().BeGreaterThan(58);
            columns[3].WidthDip.Should().BeGreaterThan(0);
            columns.Skip(4).Select(column => column.WidthDip).Should().Equal(150, 60, 60);
            nodes["fileViewer"].BoundsDip.Should().Be(new CaptureRectangleF { X = 706, Y = 0, Width = 153, Height = 508 - top.Height });
            nodes["panel1"].BoundsDip.Should().Be(new CaptureRectangleF { X = 0, Y = 514, Width = 859, Height = 61 });
            nodes["Remove"].BoundsDip.Should().Be(new CaptureRectangleF { X = 3, Y = 6, Width = 252, Height = 25 });
            nodes["btnRestoreSelectedObjects"].BoundsDip.Should().Be(new CaptureRectangleF { X = 298, Y = 21, Width = 317, Height = 25 });
            nodes["SaveObjects"].BoundsDip.Should().Be(new CaptureRectangleF { X = 647, Y = 6, Width = 208, Height = 25 });
            nodes["DeleteAllLostAndFoundTags"].BoundsDip.Should().Be(new CaptureRectangleF { X = 3, Y = 33, Width = 252, Height = 25 });
            nodes["btnCloseDialog"].BoundsDip.Should().Be(new CaptureRectangleF { X = 647, Y = 33, Width = 208, Height = 25 });
        }
        finally
        {
            form.Close();
        }

        static IEnumerable<CaptureNode> Flatten(CaptureNode root)
        {
            yield return root;
            foreach (CaptureNode child in root.Children)
            {
                foreach (CaptureNode descendant in Flatten(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    [AvaloniaTest]
    [TestCase("ShowOtherObjects", true)]
    [TestCase("ShowCommitsAndTags", false)]
    public async Task FormVerify_should_open_each_first_recovery_tooltip_immediately_and_delay_the_next(string name, bool verifyExpiry)
    {
        FormVerify form = new();
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            CheckBox option = form.FindControl<CheckBox>(name)!;
            Point position = option.TranslatePoint(new Point(20, option.Bounds.Height / 2), form)!.Value;
            form.MouseMove(position);

            ToolTip.GetShowDelay(option).Should().Be(0);
            ToolTip.GetIsOpen(option).Should().BeTrue();

            string otherName = name == "ShowOtherObjects" ? "ShowCommitsAndTags" : "ShowOtherObjects";
            CheckBox other = form.FindControl<CheckBox>(otherName)!;
            TaskCompletionSource<long> reopened = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<long> closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            long entered = 0;
            other.PointerEntered += (_, _) => entered = Stopwatch.GetTimestamp();
            other.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToolTip.IsOpenProperty)
                {
                    if (ToolTip.GetIsOpen(other))
                    {
                        reopened.TrySetResult(Stopwatch.GetTimestamp());
                    }
                    else if (reopened.Task.IsCompleted)
                    {
                        closed.TrySetResult(Stopwatch.GetTimestamp());
                    }
                }
            };

            ToolTip.GetShowDelay(other).Should().Be(100);
            Point next = other.TranslatePoint(new Point(20, other.Bounds.Height / 2), form)!.Value;
            form.MouseMove(next);
            long opened = await reopened.Task.WaitAsync(TimeSpan.FromSeconds(3));
            entered.Should().BePositive();
            // MouseMove pumps the dispatcher and can return after the tooltip timer fires.
            Stopwatch.GetElapsedTime(entered, opened).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(90));
            ToolTip.GetIsOpen(other).Should().BeTrue();
            ToolTip.GetIsOpen(option).Should().BeFalse();
            if (verifyExpiry)
            {
                long expired = await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
                Stopwatch.GetElapsedTime(opened, expired).Should().BeGreaterThan(TimeSpan.FromMilliseconds(4500));
                ToolTip.GetIsOpen(other).Should().BeFalse();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormVerify_should_use_the_existing_translation_keys_once()
    {
        FormVerify form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        ToolTip.GetTip(form.GetTestAccessor().ShowOther).Should().BeSameAs(form.FindControl<ToolTip>("toolTip"));
        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormVerify), "$this", "Text", "Verify database");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "btnCloseDialog", "Text", "Cancel");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "btnRestoreSelectedObjects", "Text", "Recover selected objects");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "DeleteAllLostAndFoundTags", "Text", "Delete all LOST_AND_FOUND tags");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "Remove", "Text", "Remove all dangling objects");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "SaveObjects", "Text", "Save objects to .git/lost-found");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "ShowCommitsAndTags", "Text", "Show commits and annotated tags");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "ShowOtherObjects", "Text", "Show blobs and trees");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "ShowOtherObjects", "toolTip", "To recover contents of files once staged but mistakenly deleted");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnDate", "HeaderText", "Date");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnType", "HeaderText", "Type");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnSubject", "HeaderText", "Subject");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnAuthor", "HeaderText", "Author");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnHash", "HeaderText", "Hash");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "columnParent", "HeaderText", "Parent(s) hashs");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "mnuLostObjectView", "Text", "View");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "mnuLostObjectsCreateTag", "Text", "Create tag");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "mnuLostObjectsCreateBranch", "Text", "Create branch");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "copyHashToolStripMenuItem", "Text", "Copy object hash");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "copyParentHashToolStripMenuItem", "Text", "Copy parent hash");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "saveAsToolStripMenuItem", "Text", "Save as...");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "_removeDanglingObjectsCaption", "Text", "Remove");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "_selectLostObjectsToRestoreCaption", "Text", "Restore lost objects");
        translation.Received(1).AddTranslationItem(nameof(FormVerify), "_seemingly", "Text", "seemingly");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    private static async Task WaitForWarningsAsync(ListBox warnings)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while ((warnings.SelectedItem is null || warnings.ContainerFromIndex(0) is null) && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        warnings.SelectedItem.Should().NotBeNull();
    }

    private GitModule CreateRepositoryWithUnreachableCommit()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        string filePath = Path.Combine(_workingDirectory, "content.txt");
        File.WriteAllText(filePath, "reachable");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "content.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        File.WriteAllText(filePath, "unreachable");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "lost change".Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("reset --hard HEAD~1").Should().BeTrue();
        return module;
    }
}
