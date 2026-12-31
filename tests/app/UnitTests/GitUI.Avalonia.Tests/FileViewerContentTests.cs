using System.ComponentModel.Design;
using System.IO.Abstractions;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Blame;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Hotkey;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FileViewerContentTests
{
    private const string HunkFileName = "hunks.txt";
    private GitUICommands _commands = null!;
    private GitModule _module = null!;
    private ServiceContainer _serviceContainer = null!;
    private IGitUICommandsSource _source = null!;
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
        _serviceContainer.AddService<IAppTitleGenerator>(new AppTitleGenerator(repositoryDescriptionProvider));
        _serviceContainer.AddService<ILinkFactory>(new LinkFactory());
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.FileViewer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
        _module = new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        _module.SetSetting("user.name", "Avalonia Test");
        _module.SetSetting("user.email", "avalonia@example.com");

        _commands = new GitUICommands(_serviceContainer, _module);
        _source = Substitute.For<IGitUICommandsSource>();
        _source.UICommands.Returns(_commands);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FileViewer_should_resume_post_settings_after_reattachment_and_unsubscribe_on_dispose()
    {
        using AppSettingsTestScope settings = new();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(_module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _commands.GetService(call.Arg<Type>()));
        using FormEditor editor = new(commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        Grid layout = editor.FindControl<Grid>("tableLayoutPanel1")!;
        try
        {
            editor.Show();
            PublishRuler(89);
            viewer.VRulerPosition.Should().Be(89);

            layout.Children.Remove(viewer);
            Dispatcher.UIThread.RunJobs();
            PublishRuler(90);
            viewer.VRulerPosition.Should().Be(89);

            layout.Children.Add(viewer);
            Dispatcher.UIThread.RunJobs();
            PublishRuler(103);
            viewer.VRulerPosition.Should().Be(103);

            ((IDisposable)viewer).Dispose();
            PublishRuler(105);
            viewer.VRulerPosition.Should().Be(103);
        }
        finally
        {
            editor.Close();
        }

        void PublishRuler(int position)
        {
            AppSettings.DiffVerticalRulerPosition.Value = position;
            commands.PostSettings += Raise.Event<EventHandler<GitUIPostActionEventArgs>>(commands, new GitUIPostActionEventArgs(null, commands, actionDone: true));
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_populate_encoding_choices_and_size_the_dropdown_on_runtime_load()
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        ComboBox encodings = viewer.FindControl<ComboBox>("encodingToolStripComboBox")!;
        encodings.Items.Should().BeEmpty("the original adds the choices in OnRuntimeLoad");

        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();

            encodings.Items.Should().Contain(Encoding.Unicode.EncodingName);
            encodings.SelectedItem.Should().BeNull();
            encodings.Should().BeOfType<ToolbarComboBox>().Which.DropDownWidth.Should().BeInRange(50, 250);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_publish_copy_availability_before_its_context_menu_opens(bool selectText)
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        ContextMenu menu = viewer.FindControl<ContextMenu>("contextMenu")!;
        MenuItem copy = viewer.FindControl<MenuItem>("copyToolStripMenuItem")!;
        object? openingSender = null;
        bool? copyEnabledOnOpening = null;
        viewer.ContextMenuOpening += (sender, args) =>
        {
            openingSender = sender;
            copyEnabledOnOpening = copy.IsEnabled;
            args.Cancel = true;
        };

        try
        {
            editor.Show();
            await viewer.ViewTextAsync("selection.txt", "some selected text");
            viewer.TextEditor.Select(0, selectText ? 4 : 0);
            Dispatcher.UIThread.RunJobs();
            viewer.TextEditor.ContextMenu.Should().BeSameAs(menu);

            Point point = viewer.TextEditor.TextArea.TextView.TranslatePoint(new Point(20, 8), editor)!.Value;
            editor.MouseMove(point, RawInputModifiers.None);
            editor.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
            editor.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            copyEnabledOnOpening.Should().Be(selectText);
            openingSender.Should().BeSameAs(menu);
            menu.IsOpen.Should().BeFalse();
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FileViewer_should_publish_only_the_scroll_axis_that_changes(bool horizontal, bool useWheel)
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        string text = string.Join('\n', Enumerable.Repeat(new string('w', 300), 100));
        try
        {
            editor.Show();
            await viewer.ViewTextAsync("scroll.txt", text);
            editor.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            viewer.TextEditor.Text.Should().Be(text);
            viewer.HScrollPosition.Should().Be(0);
            viewer.VScrollPosition.Should().Be(0);
            int horizontalChanges = 0;
            int verticalChanges = 0;
            viewer.HScrollPositionChanged += (_, _) => horizontalChanges++;
            viewer.VScrollPositionChanged += (_, _) => verticalChanges++;

            if (useWheel)
            {
                Point point = viewer.TextEditor.TextArea.TextView.TranslatePoint(new Point(20, 8), editor)!.Value;
                editor.MouseWheel(point, horizontal ? new Vector(-1, 0) : new Vector(0, -1), RawInputModifiers.None);
            }
            else if (horizontal)
            {
                viewer.HScrollPosition = 48;
            }
            else
            {
                viewer.VScrollPosition = 48;
            }

            editor.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            int changedOffset = horizontal ? viewer.HScrollPosition : viewer.VScrollPosition;
            if (useWheel)
            {
                changedOffset.Should().BePositive();
            }
            else
            {
                changedOffset.Should().Be(48);
            }

            (horizontal ? viewer.VScrollPosition : viewer.HScrollPosition).Should().Be(0);
            horizontalChanges.Should().Be(horizontal ? 1 : 0);
            verticalChanges.Should().Be(horizontal ? 0 : 1);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public async Task FileViewer_should_land_at_the_source_offset_when_scrolling_to_the_previous_file(bool longPatch)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AutomaticContinuousScroll.Value = false;
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        File.WriteAllText(Path.Combine(_workingDirectory, "first.txt"),
            string.Concat(Enumerable.Range(1, 100).Select(line => $"first file line {line}\n")));
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "first.txt" }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "first" }).Should().BeTrue();
        ObjectId first = _module.GetCurrentCheckout();

        int addedLines = longPatch ? 100 : 1;
        string lastLine = $"+first file line {100 + addedLines}";
        File.AppendAllText(Path.Combine(_workingDirectory, "first.txt"),
            string.Concat(Enumerable.Range(101, addedLines).Select(line => $"first file line {line}\n")));
        File.WriteAllText(Path.Combine(_workingDirectory, "second.txt"), "second file\n");
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "." }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "second" }).Should().BeTrue();

        using FormDiff form = new(_commands, first, _module.GetCurrentCheckout(), "Base", "Compare");
        FileStatusList files = form.FindControl<FileStatusList>("DiffFiles")!;
        FileViewer viewer = form.FindControl<FileViewer>("DiffText")!;
        try
        {
            form.Show();
            await WaitUntilAsync(() => viewer.GetText().Contains(lastLine, StringComparison.Ordinal));
            files.SelectNextVisibleItem();
            await WaitUntilAsync(() => viewer.GetText().Contains("second file", StringComparison.Ordinal));
            form.UpdateLayout();
            viewer.VScrollPosition.Should().Be(0);

            TextView textView = viewer.TextEditor.TextArea.TextView;
            Point point = textView.TranslatePoint(new Point(20, 8), form)!.Value;
            form.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Alt);
            await WaitUntilAsync(() => viewer.GetText().Contains(lastLine, StringComparison.Ordinal));
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            files.SelectedFileStatusItem!.Item.Name.Should().Be("first.txt");
            ScrollViewer scrollViewer = textView.FindAncestorOfType<ScrollViewer>()!;
            if (longPatch)
            {
                double expectedOffset = scrollViewer.ScrollBarMaximum.Y - 300;
                expectedOffset.Should().BePositive();
                scrollViewer.Offset.Y.Should().BeApproximately(expectedOffset, 1);
                textView.VisualLines.Should().Contain(line => line.FirstDocumentLine.LineNumber == textView.Document.LineCount - 1);
            }
            else
            {
                scrollViewer.ScrollBarMaximum.Y.Should().Be(0);
                scrollViewer.Offset.Y.Should().Be(0);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task BlameControl_should_refresh_the_author_tip_under_a_stationary_pointer(bool scrollAuthorPane)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = false;
        string path = Path.Combine(_workingDirectory, "blame.txt");
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 4).Select(line => $"original line {line}\n")));
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "blame.txt" }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "original-author-change" }).Should().BeTrue();
        File.AppendAllText(path, string.Concat(Enumerable.Range(5, 96).Select(line => $"new line {line}\n")));
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "blame.txt" }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "later-author-change" }).Should().BeTrue();

        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        File.Exists(Path.Combine(module.WorkingDirGitDir, "HEAD")).Should().BeTrue();
        GitUICommands commands = new(_serviceContainer, module);
        GitRevision revision = module.GetRevision();
        using FormBlame form = new(commands, "blame.txt", revision, initialLine: 1);
        BlameControl control = form.FindControl<BlameControl>("blameControl1")!;
        FileViewer author = control.BlameAuthor;
        FileViewer file = control.BlameFile;
        TaskCompletionSource textLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        file.TextLoaded += FileTextLoaded;
        try
        {
            form.Show();
            if (!file.GetText().Contains("new line 100", StringComparison.Ordinal))
            {
                await textLoaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            file.GetText().Should().Contain("new line 100");
            form.UpdateLayout();
            TextView textView = author.TextEditor.TextArea.TextView;
            Point textPoint = new(2, textView.DefaultLineHeight * 3.5);
            Point point = textView.TranslatePoint(textPoint, form)!.Value;
            int authorY = (int)textView.TranslatePoint(textPoint, author)!.Value.Y;
            form.MouseMove(point, RawInputModifiers.None);
            author.IsPointerOver.Should().BeTrue();
            author.GetLineFromVisualPosY(authorY).Should().Be(3);
            ToolTip.GetTip(author).Should().BeOfType<string>().Which.Should().Contain("original-author-change");
            ToolTip.GetIsOpen(author).Should().BeTrue("the original explicitly shows the author tooltip");
            double firstTooltipY = ToolTip.GetVerticalOffset(author);
            form.MouseMove(point + new Vector(0, -5), RawInputModifiers.None);
            ToolTip.GetVerticalOffset(author).Should().Be(firstTooltipY);
            form.MouseMove(point + new Vector(0, -6), RawInputModifiers.None);
            ToolTip.GetVerticalOffset(author).Should().Be(firstTooltipY - 6);
            form.MouseMove(point, RawInputModifiers.None);

            if (scrollAuthorPane)
            {
                form.MouseWheel(point, new Vector(0, -4), RawInputModifiers.None);
            }
            else
            {
                file.VScrollPosition = (int)Math.Ceiling(textView.Bounds.Height + textView.DefaultLineHeight);
            }

            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            author.IsPointerOver.Should().BeTrue();
            author.VScrollPosition.Should().BePositive();
            file.VScrollPosition.Should().Be(author.VScrollPosition);
            author.GetLineFromVisualPosY(authorY).Should().BeInRange(4, 99);
            ToolTip.GetTip(author).Should().BeOfType<string>().Which.Should().Contain("later-author-change");
            form.MouseMove(file.TranslatePoint(new Point(20, 20), form)!.Value, RawInputModifiers.None);
            ToolTip.GetIsOpen(author).Should().BeFalse();
        }
        catch (TimeoutException ex)
        {
            int? lines = control.GetTestAccessor().Blame?.Lines.Count;
            throw new TimeoutException($"Blame for {revision.ObjectId} did not publish the expected file. Parsed lines {lines?.ToString() ?? "unavailable"}, file text length {file.GetText().Length}, author text length {author.GetText().Length}.", ex);
        }
        finally
        {
            file.TextLoaded -= FileTextLoaded;
            form.Close();
        }

        return;

        void FileTextLoaded(object? sender, EventArgs e)
        {
            if (file.GetText().Contains("new line 100", StringComparison.Ordinal))
            {
                textLoaded.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_clear_a_selection_before_raising_EscapePressed()
    {
        using FileViewer viewer = CreateViewer();
        viewer.IsReadOnly = false;
        Window editor = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            editor.Show();
            await viewer.ViewTextAsync("selection.txt", "first\nsecond");
            editor.UpdateLayout();
            Point point = viewer.TextEditor.TextArea.TextView.TranslatePoint(new Point(8, 6), editor)!.Value;
            editor.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            editor.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
            viewer.TextEditor.Select(0, 5);
            viewer.TextEditor.SelectedText.Should().Be("first");
            int escapeCount = 0;
            viewer.EscapePressed += () => escapeCount++;

            editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            editor.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            escapeCount.Should().Be(0);
            viewer.TextEditor.SelectionLength.Should().Be(0);

            editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            editor.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            escapeCount.Should().Be(1);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(12, 6)]
    [TestCase(30, 6)]
    [TestCase(200, 1)]
    public void FileViewer_should_navigate_to_the_first_right_side_diff_line_at_or_after_the_requested_line(int requestedLine, int expectedDocumentLine)
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        try
        {
            editor.Show();
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -30,2 +30,2 @@\n-before\n+after\n context\n");

            viewer.GoToLine(requestedLine);

            viewer.TextEditor.TextArea.Caret.Line.Should().Be(expectedDocumentLine);
            viewer.TextEditor.TextArea.Caret.Column.Should().Be(1);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_use_F3_to_search_when_a_query_exists(bool hasQuery)
    {
        using AppSettingsTestScope settings = new();
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        try
        {
            editor.Show();
            int difftoolRequests = 0;
            await viewer.ViewTextAsync("search.txt", "first target last", openWithDifftool: () => difftoolRequests++);

            if (hasQuery)
            {
                viewer.Find(replace: false);
                FindAndReplaceForm find = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
                find.FindControl<TextBox>("txtLookFor")!.Text = "target";
                find.FindControl<Button>("btnCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                find.IsVisible.Should().BeFalse();
            }

            editor.UpdateLayout();
            Point point = viewer.TextEditor.TextArea.TextView.TranslatePoint(new Point(5, 8), editor)!.Value;
            editor.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            editor.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
            editor.KeyPress(Key.F3, RawInputModifiers.None, PhysicalKey.F3, keySymbol: null);
            editor.KeyRelease(Key.F3, RawInputModifiers.None, PhysicalKey.F3, keySymbol: null);
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);

            difftoolRequests.Should().Be(hasQuery ? 0 : 1);
            viewer.TextEditor.SelectedText.Should().Be(hasQuery ? "target" : string.Empty);
            viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated.Should().Be(hasQuery);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false, true)]
    [TestCase(false, true, true)]
    [TestCase(true, false, true)]
    [TestCase(true, true, true)]
    [TestCase(true, false, false)]
    public async Task FileViewer_should_handle_change_hotkeys_only_when_the_action_is_available(bool showPatch, bool backward, bool actionEnabled)
    {
        using AppSettingsTestScope settings = new();
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        try
        {
            editor.Show();
            if (showPatch)
            {
                viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,2 +1,2 @@\n-old\n+new\n context\n@@ -8,2 +8,2 @@\n-before\n+after\n context\n");
            }
            else
            {
                await viewer.ViewTextAsync("file.txt", "first\nsecond");
            }

            editor.UpdateLayout();
            Point point = viewer.TextEditor.TextArea.TextView.TranslatePoint(new Point(5, 8), editor)!.Value;
            editor.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            editor.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
            Key key = backward ? Key.Up : Key.Down;
            PhysicalKey physicalKey = backward ? PhysicalKey.ArrowUp : PhysicalKey.ArrowDown;
            Button changeButton = viewer.FindControl<Button>(backward ? "previousChangeButton" : "nextChangeButton")!;
            changeButton.IsEnabled = actionEnabled;
            int bubbledKeys = 0;
            editor.KeyDown += (_, e) =>
            {
                if (e.Key == key)
                {
                    bubbledKeys++;
                }
            };
            int initialLine = backward ? 9 : 5;
            if (showPatch)
            {
                viewer.TextEditor.TextArea.Caret.Position = new TextViewPosition(initialLine, 1);
            }

            editor.KeyPress(key, RawInputModifiers.Alt, physicalKey, keySymbol: null);
            editor.KeyRelease(key, RawInputModifiers.Alt, physicalKey, keySymbol: null);

            bool actionAvailable = showPatch && actionEnabled;
            bubbledKeys.Should().Be(actionAvailable ? 0 : 1);
            if (showPatch)
            {
                int finalLine = viewer.TextEditor.TextArea.Caret.Line;
                if (actionAvailable)
                {
                    (backward ? finalLine < initialLine : finalLine > initialLine).Should().BeTrue();
                }
                else
                {
                    finalLine.Should().Be(initialLine);
                }
            }
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_consume_replace_hotkey_in_the_focused_editor(bool readOnly)
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            await viewer.ViewTextAsync("replace.txt", "first\nsecond");
            viewer.IsReadOnly = readOnly;
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            int editorKeys = 0;
            viewer.TextEditor.TextArea.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.H)
                {
                    editorKeys++;
                }
            }, RoutingStrategies.Tunnel);

            owner.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.H, keySymbol: null);
            owner.KeyRelease(Key.H, RawInputModifiers.Control, PhysicalKey.H, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            editorKeys.Should().Be(0);
            viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated.Should().Be(!readOnly);
            if (!readOnly)
            {
                viewer.GetAvaloniaTestAccessor().FindAndReplaceForm.IsVisible.Should().BeTrue();
            }
        }
        finally
        {
            if (viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated)
            {
                viewer.GetAvaloniaTestAccessor().FindAndReplaceForm.Close();
            }

            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("enter")]
    [TestCase("ok")]
    [TestCase("escape")]
    [TestCase("cancel")]
    public async Task Go_to_line_input_should_move_only_on_confirmation_and_reopen_at_the_effective_line(string route)
    {
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 560, Height = 320, Content = viewer };
        owner.Show();
        try
        {
            await viewer.ViewTextAsync("lines.txt", "first\nsecond\nthird\nfourth");
            bool confirm = route is "enter" or "ok";
            int opening = 0;
            Exception? failure = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormGoToLine>((dialog, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        dialog.Owner.Should().BeSameAs(owner);
                        NumericUpDown number = dialog.FindControl<NumericUpDown>("_NO_TRANSLATE_LineNumberUpDown")!;
                        Button accept = dialog.FindControl<Button>("okBtn")!;
                        TextBox editor = number.GetVisualDescendants().OfType<TextBox>().Single();
                        Button cancel = dialog.FindControl<Button>("cancelBtn")!;
                        accept.IsDefault.Should().BeTrue();
                        number.Value.Should().Be(1, "the original chooser starts at line one each time");
                        if (opening++ == 0)
                        {
                            number.IsKeyboardFocusWithin.Should().BeTrue();
                            editor.SelectedText.Should().Be("1");
                            dialog.KeyTextInput("3");
                            dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                            cancel.IsFocused.Should().BeTrue("focus after the number was {0}", (dialog.FocusManager?.GetFocusedElement() as Control)?.Name);
                            dialog.PressKey(Key.Tab, PhysicalKey.Tab);
                            accept.IsFocused.Should().BeTrue();
                            dialog.ClickControl(editor);
                            if (route is "ok" or "cancel")
                            {
                                dialog.ClickControl(confirm ? accept : cancel);
                            }
                            else
                            {
                                dialog.PressKey(confirm ? Key.Enter : Key.Escape, confirm ? PhysicalKey.Enter : PhysicalKey.Escape);
                            }
                        }
                        else
                        {
                            dialog.PressKey(Key.Escape, PhysicalKey.Escape);
                        }

                        dialog.IsVisible.Should().BeFalse();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        dialog.Close();
                    }
                }));
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            owner.PressKey(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            failure.Should().BeNull();
            viewer.CurrentFileLine.Should().Be(confirm ? 3 : 1);
            viewer.TextEditor.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
            owner.PressKey(Key.G, PhysicalKey.G, RawInputModifiers.Control);
            failure.Should().BeNull();
            opening.Should().Be(2);
            viewer.CurrentFileLine.Should().Be(confirm ? 3 : 1);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_update_the_appearance_and_replace_items_before_the_first_menu_opening()
    {
        using FileViewer viewer = CreateViewer();
        MenuItem replace = viewer.FindControl<MenuItem>("replaceToolStripMenuItem")!;
        viewer.FindControl<MenuItem>("diffAppearanceToolStripMenuItem")!.IsVisible.Should().BeFalse();
        replace.IsVisible.Should().BeFalse();
        viewer.IsReadOnly = false;
        replace.IsVisible.Should().BeTrue();
        viewer.IsReadOnly = true;
        replace.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_route_control_c_after_configured_hotkeys(bool overrideCopy)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.SerializedHotkeys.Value = string.Empty;
        if (overrideCopy)
        {
            HotkeyCommand command = new((int)FileViewer.Command.TreatFileAsText, nameof(FileViewer.Command.TreatFileAsText))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.C,
            };
            HotkeySettingsTestSupport.CreateManagerWithoutUserScripts().SaveSettings([new HotkeySettings(FileViewer.HotkeySettingsName, command)]);
        }

        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 565, Height = 320, Content = viewer };
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            const string selection = "-before\n+after";
            const string patch = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n" + selection + "\n";
            viewer.ViewPatch(patch);
            owner.UpdateLayout();
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            viewer.TextEditor.Select(patch.IndexOf(selection, StringComparison.Ordinal), selection.Length);
            int copies = 0;
            viewer.GetTestAccessor().CopyToolStripMenuItem.Click += (_, _) => copies++;
            owner.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            copies.Should().Be(overrideCopy ? 0 : 1);
            viewer.GetExtraDiffArguments().ToString().Contains("--text", StringComparison.Ordinal).Should().Be(overrideCopy);
            if (!overrideCopy)
            {
                string? text = await owner.Clipboard!.TryGetTextAsync();
                (text?.ReplaceLineEndings("\n")).Should().Be("before\nafter");
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task File_viewer_copy_commands_should_put_the_patch_or_the_selected_version_on_the_clipboard()
    {
        using FormEditor owner = new(_commands, fileName: null, showWarning: false);
        FileViewer viewer = owner.FindControl<FileViewer>("fileViewer")!;
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            const string patch = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-before\n+after\n";
            viewer.ViewPatch(patch);
            owner.UpdateLayout();
            await CopyAsync("copyPatchToolStripMenuItem", patch);

            const string selection = "-before\n+after";
            viewer.TextEditor.Select(viewer.TextEditor.Text.IndexOf(selection, StringComparison.Ordinal), selection.Length);
            await CopyAsync("copyNewVersionToolStripMenuItem", "after");
            await CopyAsync("copyOldVersionToolStripMenuItem", "before");
            await CopyAsync("copyPatchToolStripMenuItem", selection);
        }
        finally
        {
            owner.Close();
        }

        async Task CopyAsync(string name, string expected)
        {
            viewer.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            string? actual = await owner.Clipboard!.TryGetTextAsync();
            (actual?.ReplaceLineEndings("\n")).Should().Be(expected);
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_route_the_editor_context_menu_to_the_host_override()
    {
        using FileViewer viewer = CreateViewer();
        ContextMenu defaultMenu = viewer.FindControl<ContextMenu>("contextMenu")!;
        ContextMenu hostMenu = new() { Items = { new MenuItem { Header = "Host action" } } };
        viewer.ContextMenu = hostMenu;
        using InitializedTestForm owner = new() { Width = 565, Height = 320, Content = viewer };
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            viewer.ViewPatch("@@ -1 +1 @@\n-before\n+after\n");
            owner.UpdateLayout();
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            hostMenu.IsOpen.Should().BeTrue();
            defaultMenu.IsOpen.Should().BeFalse();
            hostMenu.Close();

            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            viewer.TextEditor.Select(0, 2);
            int copies = 0;
            viewer.GetTestAccessor().CopyToolStripMenuItem.Click += (_, _) => copies++;
            owner.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            copies.Should().Be(0);
        }
        finally
        {
            defaultMenu.Close();
            hostMenu.Close();
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void File_viewer_should_open_context_menu_on_shift_f10_press_and_apps_release()
    {
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 565, Height = 320, Content = viewer };
        owner.Show();
        try
        {
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-before\n+after\n");
            owner.UpdateLayout();
            ContextMenu menu = viewer.FindControl<ContextMenu>("contextMenu")!;
            int openings = 0;
            menu.Opening += (_, _) => openings++;
            foreach (Key key in new[] { Key.F10, Key.Apps })
            {
                viewer.TextEditor.TextArea.Focus().Should().BeTrue();
                PhysicalKey physical = key == Key.F10 ? PhysicalKey.F10 : PhysicalKey.ContextMenu;
                RawInputModifiers modifiers = key == Key.F10 ? RawInputModifiers.Shift : RawInputModifiers.None;
                int previous = openings;
                owner.KeyPress(key, modifiers, physical, keySymbol: null);
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().Be(key == Key.F10);
                openings.Should().Be(previous + (key == Key.F10 ? 1 : 0));
                TopLevel root = menu.IsOpen ? TopLevel.GetTopLevel(menu)! : owner;
                root.KeyRelease(key, modifiers, physical, keySymbol: null);
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeTrue();
                openings.Should().Be(previous + 1);
                menu.Close();
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task File_viewer_input_should_copy_selected_text_scroll_and_reset_for_a_different_document()
    {
        string first = Path.Combine(_workingDirectory, "many-lines.txt");
        string second = Path.Combine(_workingDirectory, "short-file.txt");
        const string lastLine = "final chosen line";
        File.WriteAllText(first, string.Join('\n', Enumerable.Range(1, 80).Select(line => $"line {line}")) + "\n" + lastLine);
        File.WriteAllText(second, "other file");
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 565, Height = 320, Content = viewer };
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(owner);
        owner.Show();
        try
        {
            await viewer.ViewFileAsync(first);
            owner.UpdateLayout();
            owner.ClickControl(viewer.TextEditor.TextArea);
            owner.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            owner.PressKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Shift);
            viewer.TextEditor.SelectedText.Should().Be(lastLine);
            owner.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);
            (await owner.Clipboard!.TryGetTextAsync()).Should().Be(lastLine);

            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            MenuItem copy = viewer.FindControl<MenuItem>("copyToolStripMenuItem")!;
            TopLevel popup = TopLevel.GetTopLevel(copy)!;
            Point menuHit = copy.TranslatePoint(new Rect(copy.Bounds.Size).Center, popup)!.Value;
            popup.MouseDown(menuHit, MouseButton.Left);
            popup.MouseUp(menuHit, MouseButton.Left);
            (await owner.Clipboard!.TryGetTextAsync()).Should().Be(lastLine);

            TextView text = viewer.TextEditor.TextArea.TextView;
            owner.PressKey(Key.Home, PhysicalKey.Home);
            viewer.TextEditor.SelectedText.Should().BeEmpty();
            Point start = AtColumn(1);
            Point stop = AtColumn(6);
            owner.MouseMove(start);
            owner.MouseDown(start, MouseButton.Left);
            owner.MouseMove(stop, RawInputModifiers.LeftMouseButton);
            owner.MouseUp(stop, MouseButton.Left);
            viewer.TextEditor.SelectedText.Should().Be("final");
            double offset = text.ScrollOffset.Y;
            offset.Should().BeGreaterThan(0);
            Point wheel = text.TranslatePoint(new Rect(text.Bounds.Size).Center, owner)!.Value;
            owner.MouseWheel(wheel, new Vector(0, 2));
            Dispatcher.UIThread.RunJobs();
            text.ScrollOffset.Y.Should().BeLessThan(offset);
            await viewer.ViewFileAsync(second);
            viewer.GetText().Should().Be("other file");
            viewer.CurrentFileLine.Should().Be(1);
            viewer.TextEditor.SelectedText.Should().BeEmpty();

            Point AtColumn(int column)
            {
                Point document = text.GetVisualPosition(new TextViewPosition(81, column), VisualYPosition.LineMiddle);
                return text.TranslatePoint(document - text.ScrollOffset, owner)!.Value;
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task FileViewer_should_follow_menu_availability_for_the_go_to_line_hotkey(bool enabled, bool visible)
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            await viewer.ViewTextAsync("lines.txt", "first\nsecond\nthird");
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            MenuItem action = viewer.FindControl<MenuItem>("goToLineToolStripMenuItem")!;
            action.IsEnabled = enabled;
            action.IsVisible = visible;

            int editorKeys = 0;
            viewer.TextEditor.TextArea.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.G)
                {
                    editorKeys++;
                }
            }, RoutingStrategies.Tunnel);

            int opened = 0;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormGoToLine dialog)
                {
                    dialog.Opened += (_, _) =>
                    {
                        opened++;
                        dialog.FindControl<NumericUpDown>("_NO_TRANSLATE_LineNumberUpDown")!.Value = 2;
                        Button accept = dialog.FindControl<Button>("okBtn")!;
                        Dispatcher.UIThread.Post(() => accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    };
                }
            });

            owner.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, keySymbol: null);
            owner.KeyRelease(Key.G, RawInputModifiers.Control, PhysicalKey.G, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            bool available = enabled && visible;
            editorKeys.Should().Be(available ? 0 : 1);
            opened.Should().Be(available ? 1 : 0);
            viewer.CurrentFileLine.Should().Be(available ? 2 : 1);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(MouseButton.Left, false)]
    [TestCase(MouseButton.Right, false)]
    [TestCase(null, false)]
    [TestCase(MouseButton.Left, true)]
    [TestCase(MouseButton.Right, true)]
    public void FileViewer_should_apply_the_original_diff_appearance_header_action(MouseButton? button, bool releaseOutside)
    {
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 720, Height = 420, Content = viewer };
        ContextMenu? menu = null;
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.GitWordDiff;
            window.Show();
            viewer.ViewPatch("diff --git a/file.txt b/file.txt\n--- a/file.txt\n+++ b/file.txt\n@@ -1 +1 @@\n-before\n+after\n");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            menu = viewer.TextEditor.ContextMenu!;
            menu.Open(viewer.TextEditor);
            Dispatcher.UIThread.RunJobs();

            MenuItem appearance = viewer.FindControl<MenuItem>("diffAppearanceToolStripMenuItem")!;
            appearance.IsEffectivelyVisible.Should().BeTrue();
            TopLevel popup = TopLevel.GetTopLevel(appearance)!;
            int changes = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => changes++;
            if (button is MouseButton selectedButton)
            {
                Point center = new(appearance.Bounds.Width / 2, appearance.Bounds.Height / 2);
                Point point = appearance.TranslatePoint(center, popup)!.Value;
                popup.MouseMove(point, RawInputModifiers.None);
                AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
                popup.MouseDown(point, selectedButton, RawInputModifiers.None);
                AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
                bool openedOnPress = appearance.IsSubMenuOpen;
                Point releasePoint = point;
                if (releaseOutside)
                {
                    releasePoint = new Point(-8, point.Y);
                    RawInputModifiers pressed = selectedButton == MouseButton.Left
                        ? RawInputModifiers.LeftMouseButton : RawInputModifiers.RightMouseButton;
                    popup.MouseMove(releasePoint, pressed);
                }

                popup.MouseUp(releasePoint, selectedButton, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                if (releaseOutside)
                {
                    AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
                    changes.Should().Be(0);
                    return;
                }

                AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.Patch);
                openedOnPress.Should().BeTrue();
                changes.Should().Be(1);
            }
            else
            {
                appearance.Focus(NavigationMethod.Tab).Should().BeTrue();
                popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
                popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
                Dispatcher.UIThread.RunJobs();

                AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
                changes.Should().Be(0);
            }

            appearance.IsSubMenuOpen.Should().BeTrue();
            menu.IsOpen.Should().BeTrue();

            if (button == MouseButton.Left)
            {
                MenuItem wordDiff = viewer.FindControl<MenuItem>("showGitWordColoringToolStripMenuItem")!;
                TopLevel submenu = TopLevel.GetTopLevel(wordDiff)!;
                Point wordDiffCenter = new(wordDiff.Bounds.Width / 2, wordDiff.Bounds.Height / 2);
                Point wordDiffPoint = wordDiff.TranslatePoint(wordDiffCenter, submenu)!.Value;
                submenu.MouseMove(wordDiffPoint, RawInputModifiers.None);
                submenu.MouseDown(wordDiffPoint, MouseButton.Left, RawInputModifiers.None);
                submenu.MouseUp(wordDiffPoint, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();

                AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
                changes.Should().Be(2);
                menu.IsOpen.Should().BeFalse();
            }
        }
        finally
        {
            menu?.Close();
            AppSettings.DiffDisplayAppearance.Value = originalAppearance;
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_only_toggle_word_diff_when_the_original_menu_action_is_enabled(bool showPatch)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            if (showPatch)
            {
                viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-old\n+new\n");
            }
            else
            {
                await viewer.ViewTextAsync("ordinary.txt", "first\nsecond");
            }

            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            MenuItem action = viewer.FindControl<MenuItem>("showGitWordColoringToolStripMenuItem")!;
            action.IsEnabled.Should().Be(showPatch);
            int notifications = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => notifications++;

            owner.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, keySymbol: null);
            owner.KeyRelease(Key.D, RawInputModifiers.Control, PhysicalKey.D, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            AppSettings.DiffDisplayAppearance.Value.Should().Be(showPatch ? DiffDisplayAppearance.GitWordDiff : DiffDisplayAppearance.Patch);
            notifications.Should().Be(showPatch ? 1 : 0);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(DiffDisplayAppearance.GitWordDiff)]
    [TestCase(DiffDisplayAppearance.Difftastic)]
    public void FileViewer_should_refresh_the_appearance_checks_on_a_new_view(DiffDisplayAppearance appearance)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseGitColoring.Value = false;
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        using FileViewer viewer = CreateViewer();
        const string patch = "@@ -1 +1 @@\n-old\n+new\n";
        viewer.ViewPatch(patch);
        AppSettings.DiffDisplayAppearance.Value = appearance;
        viewer.ViewPatch(patch);
        viewer.FindControl<MenuItem>("showPatchToolStripMenuItem")!.IsChecked.Should().BeFalse();
        viewer.FindControl<MenuItem>("showDifftasticToolStripMenuItem")!.IsChecked.Should().Be(appearance == DiffDisplayAppearance.Difftastic);
        viewer.FindControl<MenuItem>("showGitWordColoringToolStripMenuItem")!.IsChecked.Should().Be(appearance == DiffDisplayAppearance.GitWordDiff);
        viewer.PatchUseGitColoring.Should().Be(appearance == DiffDisplayAppearance.GitWordDiff);

        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        viewer.ViewPatch(patch);
        viewer.FindControl<MenuItem>("showPatchToolStripMenuItem")!.IsChecked.Should().BeTrue();
        viewer.PatchUseGitColoring.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FileViewer_should_reject_an_unknown_ignore_whitespace_setting()
    {
        using AppSettingsTestScope settings = new();
        IgnoreWhitespaceKind previous = AppSettings.IgnoreWhitespaceKind.Value;
        try
        {
            AppSettings.RememberIgnoreWhiteSpacePreference.Value = true;
            AppSettings.IgnoreWhitespaceKind.Value = (IgnoreWhitespaceKind)99;
            Action construct = () =>
            {
                using FileViewer viewer = CreateViewer();
            };
            construct.Should().Throw<NotSupportedException>().WithMessage("Unsupported value for IgnoreWhitespaceKind: 99");
        }
        finally
        {
            AppSettings.IgnoreWhitespaceKind.Value = previous;
        }
    }

    [AvaloniaTest]
    [TestCase("showEntireFileToolStripMenuItem")]
    [TestCase("showPatchToolStripMenuItem")]
    [TestCase("showGitWordColoringToolStripMenuItem")]
    [TestCase("showDifftasticToolStripMenuItem")]
    public void FileViewer_should_only_persist_whitespace_on_a_whitespace_action(string action)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.IgnoreWhitespaceKind.Value = IgnoreWhitespaceKind.None;
        AppSettings.RememberIgnoreWhiteSpacePreference.Value = true;
        using FileViewer first = CreateViewer();
        using FileViewer second = CreateViewer();
        second.GetTestAccessor().IgnoreAllWhitespacesMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.IgnoreWhitespaceKind.Value.Should().Be(IgnoreWhitespaceKind.AllSpace);
        first.FindControl<MenuItem>(action)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.IgnoreWhitespaceKind.Value.Should().Be(IgnoreWhitespaceKind.AllSpace);
        first.GetTestAccessor().IgnoreWhitespace.Should().Be(IgnoreWhitespaceKind.None);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Diff_option_shortcuts_should_reload_the_same_context_and_whitespace_preferences(bool rememberContext)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.ShowEntireFile.Value = false;
        AppSettings.RememberShowEntireFilePreference.Value = true;
        AppSettings.IgnoreWhitespaceKind.Value = IgnoreWhitespaceKind.None;
        AppSettings.RememberIgnoreWhiteSpacePreference.Value = true;
        AppSettings.RememberNumberOfContextLines.Value = rememberContext;
        AppSettings.NumberOfContextLines = 3;
        const string patch = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-old\n+new\n";
        string arguments;
        using (FileViewer viewer = CreateViewer())
        using (InitializedTestForm owner = new() { Width = 590, Height = 320, Content = viewer })
        {
            owner.Show();
            try
            {
                viewer.ViewPatch(patch);
                viewer.TextEditor.TextArea.Focus().Should().BeTrue();
                owner.PressKey(Key.OemPlus, PhysicalKey.Equal, RawInputModifiers.Control);
                viewer.GetExtraDiffArguments().ToString().Should().Contain("--unified=4");
                owner.PressKey(Key.W, PhysicalKey.W, RawInputModifiers.Control | RawInputModifiers.Shift);
                viewer.GetExtraDiffArguments().ToString().Should().Contain("--ignore-all-space");
                owner.PressKey(Key.E, PhysicalKey.E, RawInputModifiers.Control);
                arguments = viewer.GetExtraDiffArguments().ToString();
                arguments.Should().Contain("--unified=9000").And.Contain("--ignore-all-space");
            }
            finally
            {
                owner.Close();
            }
        }

        using FileViewer reopened = CreateViewer();
        using InitializedTestForm secondOwner = new() { Width = 590, Height = 320, Content = reopened };
        secondOwner.Show();
        try
        {
            reopened.ViewPatch(patch);
            reopened.GetExtraDiffArguments().ToString().Should().Be(arguments);
            reopened.TextEditor.TextArea.Focus().Should().BeTrue();
            secondOwner.PressKey(Key.E, PhysicalKey.E, RawInputModifiers.Control);
            reopened.GetExtraDiffArguments().ToString().Should()
                .Contain(rememberContext ? "--unified=4" : "--unified=3").And.Contain("--ignore-all-space");
        }
        finally
        {
            secondOwner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("increaseNumberOfLinesToolStripMenuItem", Key.OemPlus, PhysicalKey.Equal, RawInputModifiers.Control)]
    [TestCase("decreaseNumberOfLinesToolStripMenuItem", Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control)]
    [TestCase("showEntireFileToolStripMenuItem", Key.E, PhysicalKey.E, RawInputModifiers.Control)]
    [TestCase("ignoreAllWhitespaceChangesToolStripMenuItem", Key.W, PhysicalKey.W, RawInputModifiers.Control | RawInputModifiers.Shift)]
    public void FileViewer_diff_shortcut_should_invoke_the_available_context_menu_action(
        string menuItemName, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.ShowEntireFile.Value = false;
        AppSettings.NumberOfContextLines = 3;
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-old\n+new\n");
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            MenuItem action = viewer.FindControl<MenuItem>(menuItemName)!;
            action.IsVisible.Should().BeTrue();
            int clicks = 0;
            int notifications = 0;
            action.Click += (_, _) => clicks++;
            viewer.ExtraDiffArgumentsChanged += (_, _) => notifications++;
            string originalArguments = viewer.GetExtraDiffArguments().ToString();

            action.IsEnabled = false;
            PressShortcut();
            clicks.Should().Be(0);
            notifications.Should().Be(0);
            viewer.GetExtraDiffArguments().ToString().Should().Be(originalArguments);

            action.IsEnabled = true;
            PressShortcut();
            clicks.Should().Be(1);
            notifications.Should().Be(1);
            viewer.GetExtraDiffArguments().ToString().Should().NotBe(originalArguments);
        }
        finally
        {
            owner.Close();
        }

        void PressShortcut()
        {
            owner.KeyPress(key, modifiers, physicalKey, keySymbol: null);
            owner.KeyRelease(key, modifiers, physicalKey, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    [TestCase("showSyntaxHighlightingToolStripMenuItem", Key.X, PhysicalKey.X, RawInputModifiers.None, false)]
    [TestCase("showDifftasticToolStripMenuItem", Key.T, PhysicalKey.T, RawInputModifiers.Control, false)]
    [TestCase("treatAllFilesAsTextToolStripMenuItem", Key.B, PhysicalKey.B, RawInputModifiers.Control, true)]
    public async Task FileViewer_display_shortcut_should_invoke_the_available_context_menu_action(
        string menuItemName, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers, bool configureTreatAsText)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.SerializedHotkeys.Value = string.Empty;
        if (configureTreatAsText)
        {
            HotkeyCommand command = new((int)FileViewer.Command.TreatFileAsText, nameof(FileViewer.Command.TreatFileAsText))
            {
                KeyData = GitExtensions.Shims.WinForms.Keys.Control | GitExtensions.Shims.WinForms.Keys.B,
            };
            HotkeySettingsTestSupport.CreateManagerWithoutUserScripts().SaveSettings([new HotkeySettings(FileViewer.HotkeySettingsName, command)]);
        }

        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-old\n+new\n");
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(timeout.Token);
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            MenuItem action = viewer.FindControl<MenuItem>(menuItemName)!;
            action.IsVisible.Should().BeTrue();
            bool initialChecked = action.IsChecked;
            int clicks = 0;
            int notifications = 0;
            action.Click += (_, _) => clicks++;
            viewer.ExtraDiffArgumentsChanged += (_, _) => notifications++;

            action.IsEnabled = false;
            PressShortcut();
            clicks.Should().Be(0);
            notifications.Should().Be(0);
            action.IsChecked.Should().Be(initialChecked);

            action.IsEnabled = true;
            PressShortcut();
            clicks.Should().Be(1);
            notifications.Should().Be(1);
            action.IsChecked.Should().Be(!initialChecked);
        }
        finally
        {
            owner.Close();
        }

        void PressShortcut()
        {
            owner.KeyPress(key, modifiers, physicalKey, keySymbol: null);
            owner.KeyRelease(key, modifiers, physicalKey, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_publish_the_clicked_blame_line_without_requiring_a_caret_move()
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        try
        {
            editor.Show();
            await viewer.ViewTextAsync("selection.txt", "first\nsecond\nthird");
            Dispatcher.UIThread.RunJobs();

            List<int> selected = [];
            viewer.SelectedLineChanged += (_, args) => selected.Add(args.SelectedLine);
            viewer.GoToLine(2);
            viewer.TextEditor.TextArea.Caret.Line.Should().Be(2);
            selected.Should().BeEmpty("the source reports a mouse selection, not a caret move");

            TextView view = viewer.TextEditor.TextArea.TextView;
            VisualLine line = view.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == 2);
            Point point = view.TranslatePoint(new Point(8, line.VisualTop + (line.Height / 2)), editor)!.Value;
            editor.MouseMove(point, RawInputModifiers.None);
            editor.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            editor.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            selected.Should().Equal(1);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    public async Task ViewTextAsync_should_select_fixed_diff_and_bounded_binary_hex_modes()
    {
        FileViewer viewer = CreateViewer();
        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();
        int loaded = 0;
        viewer.TextLoaded += (_, _) => loaded++;

        await viewer.ViewTextAsync("change.patch", "@@ -1 +1 @@\n-old\n+new");

        accessor.ViewMode.Should().Be(ViewMode.FixedDiff);
        viewer.TextEditor.Text.Should().Contain("+new");

        await viewer.ViewTextAsync("payload.bin", "prefix\0\0\0\0\0\0suffix");

        accessor.ViewMode.Should().Be(ViewMode.Text);
        viewer.TextEditor.Text.Should().Contain("Binary file: payload.bin");
        viewer.TextEditor.Text.Should().Contain("0000");
        viewer.TextEditor.Text.Should().Contain("70 72 65 66 69 78 00 00");
        loaded.Should().Be(2);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_request_a_diff_only_for_double_clicks_in_the_text_area(bool onScrollBar)
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", string.Join('\n', Enumerable.Repeat("sample line", 100)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            int requests = 0;
            viewer.RequestDiffView += (_, _) => requests++;
            Control target = onScrollBar
                ? viewer.TextEditor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible)
                : viewer.TextEditor.TextArea.TextView;
            Point point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;

            window.MouseMove(point, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Visual hit = window.InputHitTest(point).Should().BeAssignableTo<Visual>().Which;
            (hit == target || hit.GetVisualAncestors().Contains(target)).Should().BeTrue();
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            requests.Should().Be(onScrollBar ? 0 : 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_forward_key_release_with_the_source_text_area_as_sender()
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", "first\nsecond");
            FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            List<(object? Sender, Key Key)> released = [];
            editor.KeyUp += (sender, e) => released.Add((sender, e.Key));

            window.KeyPress(Key.F7, RawInputModifiers.None, PhysicalKey.F7, keySymbol: null);
            released.Should().BeEmpty();
            window.KeyRelease(Key.F7, RawInputModifiers.None, PhysicalKey.F7, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            released.Should().ContainSingle();
            released[0].Sender.Should().BeSameAs(viewer.TextEditor.TextArea);
            released[0].Key.Should().Be(Key.F7);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task FileViewer_should_raise_continuous_wheel_events_only_from_the_text_area(bool onScrollBar, bool atBottom)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AutomaticContinuousScroll.Value = false;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 500, Height = 270, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", string.Join('\n', Enumerable.Repeat("sample line", 100)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            ScrollViewer scrollViewer = textView.FindAncestorOfType<ScrollViewer>()!;
            scrollViewer.ScrollBarMaximum.Y.Should().BePositive();
            if (atBottom)
            {
                viewer.VScrollPosition = (int)Math.Ceiling(scrollViewer.ScrollBarMaximum.Y);
                window.UpdateLayout();
                viewer.VScrollPosition.Should().Be((int)Math.Round(scrollViewer.ScrollBarMaximum.Y) - 1);
                window.MouseWheel(textView.TranslatePoint(new Point(20, 8), window)!.Value, new Vector(0, -1));
                window.UpdateLayout();
            }

            scrollViewer.Offset.Y.Should().Be(atBottom ? scrollViewer.ScrollBarMaximum.Y : 0);
            int topRequests = 0;
            int bottomRequests = 0;
            viewer.TopScrollReached += (_, _) => topRequests++;
            viewer.BottomScrollReached += (_, _) => bottomRequests++;
            Control target = onScrollBar
                ? viewer.TextEditor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible)
                : textView;
            Point center = new(target.Bounds.Width / 2, target.Bounds.Height / 2);
            Point point = target.TranslatePoint(center, window)!.Value;
            window.MouseMove(point, RawInputModifiers.None);
            Visual hit = window.InputHitTest(point).Should().BeAssignableTo<Visual>().Which;
            hit.GetSelfAndVisualAncestors().Should().Contain(target);

            window.MouseWheel(point, new Vector(0, atBottom ? -1 : 1), RawInputModifiers.Alt);
            Dispatcher.UIThread.RunJobs();

            topRequests.Should().Be(!onScrollBar && !atBottom ? 1 : 0);
            bottomRequests.Should().Be(!onScrollBar && atBottom ? 1 : 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_forward_hover_only_from_the_source_text_area()
    {
        using FileViewer viewer = CreateViewer();
        Border outside = new() { Background = Brushes.Transparent, Height = 28 };
        Grid content = new() { RowDefinitions = new RowDefinitions("*,Auto") };
        content.Children.Add(viewer);
        content.Children.Add(outside);
        Grid.SetRow(outside, 1);
        Window window = new() { Width = 500, Height = 300, Content = content };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", string.Join('\n', Enumerable.Repeat("sample line", 100)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            Control scrollBar = viewer.TextEditor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible);
            TextView textView = viewer.TextEditor.TextArea.TextView;
            Point barPoint = CenterOf(scrollBar);
            Point textPoint = CenterOf(textView);
            window.MouseMove(CenterOf(outside), RawInputModifiers.None);
            int entries = 0;
            int viewerEntries = 0;
            int exits = 0;
            int moves = 0;
            viewer.MouseEnter += (_, _) => viewerEntries++;
            editor.MouseEnter += (_, _) => entries++;
            editor.MouseLeave += (_, _) => exits++;
            editor.MouseMove += (_, _) => moves++;

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            window.MouseMove(barPoint, RawInputModifiers.None);
            (window.InputHitTest(barPoint) as Visual)!.GetSelfAndVisualAncestors().Should().Contain(scrollBar);
            toolbar.IsVisible.Should().BeFalse();
            entries.Should().Be(0);
            viewerEntries.Should().Be(0);
            moves.Should().Be(0);

            window.MouseMove(textPoint, RawInputModifiers.None);
            textView.IsPointerOver.Should().BeTrue();
            toolbar.IsVisible.Should().BeTrue();
            entries.Should().Be(1);
            viewerEntries.Should().Be(1);
            moves.Should().BeGreaterThan(0);

            int releases = 0;
            viewer.KeyUp += (_, e) =>
            {
                if (e.Key == Key.A)
                {
                    releases++;
                }
            };
            viewer.TextEditor.TextArea.Focus();
            window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, keySymbol: "a");
            window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, keySymbol: "a");
            releases.Should().Be(1);

            window.MouseMove(barPoint, RawInputModifiers.None);
            toolbar.IsVisible.Should().BeFalse();
            exits.Should().Be(1);
        }
        finally
        {
            window.Close();
        }

        Point CenterOf(Control control)
            => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    }

    [AvaloniaTest]
    public async Task Binary_preview_should_start_at_the_hex_header_and_keep_its_difftool()
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 480, Height = 260, Content = viewer };
        try
        {
            window.Show();
            string bytes = new('\0', 256);
            int difftoolRequests = 0;
            await viewer.ViewTextAsync("payload.bin", bytes, line: 10, openWithDifftool: () => difftoolRequests++);
            viewer.TextEditor.Text.Should().Contain("Binary file: payload.bin");
            viewer.TextEditor.TextArea.Caret.Line.Should().Be(1);

            viewer.TextEditor.TextArea.Caret.Line = 10;
            await viewer.ViewTextAsync("payload.bin", bytes, openWithDifftool: () => difftoolRequests++);
            viewer.TextEditor.TextArea.Caret.Line.Should().Be(1);

            FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
            await editor.FindNextAsync(searchForwardOrOpenWithDifftool: true);
            difftoolRequests.Should().Be(1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task ViewChangesAsync_should_marshal_rendering_from_a_worker_thread()
    {
        string filePath = Path.Combine(_workingDirectory, "worker-thread.txt");
        File.WriteAllText(filePath, "before\n");
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "worker-thread.txt" });
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        ObjectId head = _module.GetCurrentCheckout();
        File.WriteAllText(filePath, "after\n");

        FileStatusItem item = new(
            new GitRevision(head),
            new GitRevision(ObjectId.WorkTreeId) { ParentIds = [head] },
            new GitItemStatus("worker-thread.txt") { IsTracked = true, Staged = StagedStatus.WorkTree });
        FileViewer viewer = CreateViewer();

        await Task.Run(() => viewer.ViewChangesAsync(item, CancellationToken.None));

        viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Diff);
        viewer.TextEditor.Text.Should().Contain("+after");
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task ViewChangesAsync_should_render_status_only_failures_without_running_a_diff()
    {
        GitItemStatus status = new("parse-error")
        {
            IsStatusOnly = true,
            ErrorMessage = "Unable to parse the diff output.",
        };
        FileStatusItem item = new(null, new GitRevision(ObjectId.WorkTreeId), status);
        FileViewer viewer = CreateViewer();

        await viewer.ViewChangesAsync(item, CancellationToken.None);

        viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Text);
        viewer.TextEditor.Text.Should().Be("Unable to parse the diff output.");
    }

    [AvaloniaTest]
    public void FileViewer_should_preserve_blob_control_and_translation_identities()
    {
        FileViewer viewer = CreateViewer();
        ITranslation translation = Substitute.For<ITranslation>();

        viewer.AddTranslationItems(translation);

        viewer.FindControl<Border>("PictureBox").Should().NotBeNull();
        viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview").Should().NotBeNull();
        viewer.FindControl<ComboBox>("encodingToolStripComboBox").Should().NotBeNull();
        viewer.FindControl<MenuItem>("showNonprintableCharactersToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("showSyntaxHighlightingToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<Button>("showNonPrintChars").Should().NotBeNull();
        viewer.FindControl<Button>("showSyntaxHighlighting").Should().NotBeNull();
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "_largeFileSizeWarning", "Text", "This file is {0:N1} MB. Showing large files can be slow. Click to show anyway.");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "_cannotViewImage", "Text", "Cannot view image {0}");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "_binaryFile", "Text", "Binary file: {0}");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "showNonprintableCharactersToolStripMenuItem", "Text", "S&how nonprinting characters");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "showSyntaxHighlightingToolStripMenuItem", "Text", "Show synta&x highlighting");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "showNonPrintChars", "ToolTipText", "Show nonprinting characters");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "showSyntaxHighlighting", "ToolTipText", "Show syntax highlighting");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_follow_the_original_commit_message_description_marker_rule(bool hasBlankSeparator)
    {
        using FileViewer viewer = CreateViewer();
        Window owner = new() { Width = 600, Height = 270, Content = viewer };
        try
        {
            owner.Show();
            const string summary = "Short summary";
            string description = new('a', 81);
            string separator = hasBlankSeparator ? "\n\n" : "\n";
            await viewer.ViewTextAsync("COMMIT_EDITMSG", summary + separator + description);
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            CommitMessageHighlightingStrategy strategy = textView.LineTransformers.OfType<CommitMessageHighlightingStrategy>().Single();
            textView.VisualLines.First().Elements.First().TextRunProperties.Typeface.Weight.Should().Be(FontWeight.Bold);

            if (hasBlankSeparator)
            {
                strategy.ValidationMarkers.Should().BeEmpty();
            }
            else
            {
                int descriptionOffset = summary.Length + separator.Length;
                strategy.ValidationMarkers
                    .Select(marker => (marker.Offset, marker.Length, marker.ToolTip))
                    .Should().Equal(
                        (descriptionOffset, description.Length, "There must be a blank line after the summary."),
                        (descriptionOffset + 80, 1, "Line is too long."));
            }
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_show_commit_warning_tooltips_on_text_hover()
    {
        using FileViewer viewer = CreateViewer();
        viewer.IsReadOnly = false;
        Border outside = new() { Background = Brushes.Transparent, Height = 32 };
        Grid content = new() { RowDefinitions = new RowDefinitions("*,Auto") };
        content.Children.Add(viewer);
        content.Children.Add(outside);
        Grid.SetRow(outside, 1);
        Window window = new() { Width = 1100, Height = 342, Content = content };
        try
        {
            window.Show();
            string summary = new('s', 64);
            string firstDescription = new('a', 89);
            string secondDescription = new('b', 92);
            string text = string.Join('\n', summary, firstDescription, "Context", "Details", "Examples", "Results", secondDescription);
            await viewer.ViewTextAsync("COMMIT_EDITMSG", text);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            TaskCompletionSource firstHover = new(TaskCreationOptions.RunContinuationsAsynchronously);
            textView.PointerHover += (_, _) => firstHover.TrySetResult();

            MoveTo(line: 1, column: 56);
            await firstHover.Task.WaitAsync(TimeSpan.FromSeconds(5));
            ToolTip.GetTip(textView).Should().Be("Summary line is too long.");
            ToolTip.GetIsOpen(textView).Should().BeTrue();

            MoveTo(line: 2, column: 83);
            ToolTip.GetTip(textView).Should().Be("There must be a blank line after the summary.");
            ToolTip.GetIsOpen(textView).Should().BeTrue();

            MoveTo(line: 7, column: 85);
            textView.IsPointerOver.Should().BeTrue(
                "the overlength description must receive the pointer move");
            ToolTip.GetTip(textView).Should().Be("Line is too long.");
            ToolTip.GetIsOpen(textView).Should().BeTrue();

            MoveTo(line: 7, column: 2);
            ToolTip.GetTip(textView).Should().BeNull();
            ToolTip.GetIsOpen(textView).Should().BeFalse();

            Point descriptionPoint = MoveTo(line: 7, column: 85);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            window.MouseDown(descriptionPoint, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(descriptionPoint, MouseButton.Left, RawInputModifiers.None);
            ToolTip.GetIsOpen(textView).Should().BeFalse();

            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            MoveTo(line: 7, column: 2);
            MoveTo(line: 7, column: 85);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            bool? tooltipOpenDuringEdit = null;
            viewer.TextChanged += (_, _) => tooltipOpenDuringEdit = ToolTip.GetIsOpen(textView);
            window.KeyTextInput("z");
            viewer.TextEditor.Document.TextLength.Should().Be(text.Length + 1);
            tooltipOpenDuringEdit.Should().Be(false);
            ToolTip.GetIsOpen(textView).Should().BeFalse();

            MoveTo(line: 7, column: 2);
            MoveTo(line: 7, column: 85);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            Point outsidePoint = outside.TranslatePoint(new Point(outside.Bounds.Width / 2, outside.Bounds.Height / 2), window)!.Value;
            window.MouseMove(outsidePoint, RawInputModifiers.None);
            ToolTip.GetIsOpen(textView).Should().BeFalse();

            Point MoveTo(int line, int column)
            {
                Point documentPoint = textView.GetVisualPosition(new TextViewPosition(line, column), VisualYPosition.LineMiddle);
                Point windowPoint = textView.TranslatePoint(documentPoint - textView.ScrollOffset, window)!.Value;
                window.MouseMove(windowPoint, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                return windowPoint;
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_hide_commit_warnings_during_a_stationary_pointer_press(bool pressBeforeHover)
    {
        using FileViewer viewer = CreateViewer();
        viewer.IsReadOnly = false;
        Window window = new() { Width = 1100, Height = 342, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("COMMIT_EDITMSG", new string('s', 64) + "\n\ndescription");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            TaskCompletionSource firstHover = new(TaskCreationOptions.RunContinuationsAsynchronously);
            textView.PointerHover += (_, _) => firstHover.TrySetResult();
            Point warningPoint = MoveTo(column: 56);
            if (!pressBeforeHover)
            {
                await firstHover.Task.WaitAsync(TimeSpan.FromSeconds(5));
                ToolTip.GetTip(textView).Should().Be("Summary line is too long.");
                ToolTip.GetIsOpen(textView).Should().BeTrue();
            }

            window.MouseDown(warningPoint, MouseButton.Middle, RawInputModifiers.None);
            try
            {
                if (pressBeforeHover)
                {
                    await firstHover.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }

                ToolTip.GetIsOpen(textView).Should().BeFalse();
                ToolTip.GetTip(textView).Should().BeNull();
            }
            finally
            {
                window.MouseUp(warningPoint, MouseButton.Middle, RawInputModifiers.None);
            }

            MoveTo(column: 2);
            MoveTo(column: 56);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            ToolTip.GetTip(textView).Should().Be("Summary line is too long.");

            Point MoveTo(int column)
            {
                Point documentPoint = textView.GetVisualPosition(new TextViewPosition(1, column), VisualYPosition.LineMiddle);
                Point windowPoint = textView.TranslatePoint(documentPoint - textView.ScrollOffset, window)!.Value;
                window.MouseMove(windowPoint, RawInputModifiers.None);
                return windowPoint;
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(2, "Line is too long.")]
    [TestCase(3, "There must be a blank line after the summary.")]
    public async Task FileViewer_should_keep_the_source_order_of_overlapping_commit_warnings_after_an_edit(int editedLine, string expectedWarning)
    {
        using FileViewer viewer = CreateViewer();
        viewer.IsReadOnly = false;
        Window window = new() { Width = 1100, Height = 342, Content = viewer };
        try
        {
            window.Show();
            string text = $"Summary\n{new string('a', 90)}\nAdditional detail";
            await viewer.ViewTextAsync("COMMIT_EDITMSG", text);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;

            MoveTo(83);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            ToolTip.GetTip(textView).Should().Be("There must be a blank line after the summary.");

            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            viewer.TextEditor.CaretOffset = viewer.TextEditor.Document.GetLineByNumber(editedLine).Offset + 5;
            window.KeyTextInput("z");
            viewer.TextEditor.Document.TextLength.Should().Be(text.Length + 1);
            ToolTip.GetIsOpen(textView).Should().BeFalse();
            window.UpdateLayout();

            MoveTo(2);
            MoveTo(83);
            await WaitUntilAsync(() => ToolTip.GetIsOpen(textView));
            ToolTip.GetTip(textView).Should().Be(expectedWarning);

            void MoveTo(int column)
            {
                Point documentPoint = textView.GetVisualPosition(new TextViewPosition(2, column), VisualYPosition.LineMiddle);
                Point windowPoint = textView.TranslatePoint(documentPoint - textView.ScrollOffset, window)!.Value;
                window.MouseMove(windowPoint, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_keep_the_source_marker_order_after_compound_commit_edits(bool editDividerLine)
    {
        using FileViewer viewer = CreateViewer();
        viewer.IsReadOnly = false;
        Window window = new() { Width = 900, Height = 250, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("COMMIT_EDITMSG", $"Summary\n{new string('a', 90)}\nAdditional detail");
            TextView textView = viewer.TextEditor.TextArea.TextView;
            CommitMessageHighlightingStrategy strategy = textView.LineTransformers.OfType<CommitMessageHighlightingStrategy>().Single();
            TextDocument document = viewer.TextEditor.Document;
            const string divider = "There must be a blank line after the summary.";
            const string overlength = "Line is too long.";
            strategy.ValidationMarkers.Select(marker => marker.ToolTip).Should().Equal(divider, overlength);

            document.BeginUpdate();
            try
            {
                int firstLine = editDividerLine ? 2 : 1;
                document.Insert(document.GetLineByNumber(firstLine).Offset + 2, "z");
                document.Insert(document.GetLineByNumber(3).Offset + 2, "z");
            }
            finally
            {
                document.EndUpdate();
            }

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            string[] expected = editDividerLine ? [overlength, divider] : [divider, overlength];
            strategy.ValidationMarkers.Select(marker => marker.ToolTip).Should().Equal(expected);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_adapt_commit_message_warning_colors_when_the_source_creates_markers()
    {
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 1000, Height = 310, Content = viewer };
        try
        {
            AppSettings.UseSystemVisualStyle.Value = false;
            ApplyTheme(ThemeId.DefaultDark, [ThemeVariations.Colorblind]);

            // The WinForms summary marker resolves to #F963FF after the native dark color mode is applied.
            Color colorblindColor = Color.FromRgb(249, 99, 255);

            window.Show();
            string summary = new('s', 51);
            string description = new('a', 81);
            await viewer.ViewTextAsync("COMMIT_EDITMSG", summary + "\n" + description);
            TextView textView = viewer.TextEditor.TextArea.TextView;
            TextDocument document = viewer.TextEditor.Document;
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            ApplyTheme(ThemeId.DefaultLight, []);
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            document.Insert(document.TextLength, "a");
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            int appendedLineOffset = document.TextLength;
            document.Insert(appendedLineOffset, "\n" + description);
            ReadMarkerColors(textView).Should().BeEquivalentTo([colorblindColor, Colors.Red]);

            document.Remove(appendedLineOffset, description.Length + 1);
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            ApplyTheme(ThemeId.DefaultDark, [ThemeVariations.Colorblind]);
            document.Insert(appendedLineOffset, "\n" + description);
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            ApplyTheme(ThemeId.DefaultLight, []);
            int separatorOffset = summary.Length;
            document.Insert(separatorOffset, "\n");
            ReadMarkerColors(textView).Should().Equal(colorblindColor);

            document.Remove(separatorOffset, 1);
            ReadMarkerColors(textView).Should().BeEquivalentTo([colorblindColor, Colors.Red]);
        }
        finally
        {
            window.Close();
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            ApplyTheme(originalThemeId, originalVariations);
        }

        void ApplyTheme(ThemeId theme, string[] variations)
        {
            AppSettings.ThemeVariations = variations;
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Color[] ReadMarkerColors(TextView textView)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                foreach (IBackgroundRenderer renderer in textView.BackgroundRenderers.Where(renderer => renderer.Layer == KnownLayer.Selection))
                {
                    renderer.Draw(textView, context);
                }
            }

            return drawing.Children.OfType<GeometryDrawing>()
                .Select(item => item.Pen?.Brush)
                .OfType<ISolidColorBrush>()
                .Select(brush => brush.Color)
                .Distinct()
                .ToArray();
        }
    }

    [AvaloniaTest]
    [TestCase("COMMIT_EDITMSG", false)]
    [TestCase("COMMIT_EDITMSG", true)]
    [TestCase("git-rebase-todo", false)]
    [TestCase("git-rebase-todo", true)]
    public async Task Git_comment_foreground_should_follow_the_original_system_style_choice(string fileName, bool useSystemVisualStyle)
    {
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 580, Height = 260, Content = viewer };
        try
        {
            AppSettings.ThemeVariations = [];
            AppSettings.UseSystemVisualStyle.Value = useSystemVisualStyle;
            ApplyTheme(ThemeId.DefaultDark);
            ThemeModule.Settings.UseSystemVisualStyle.Should().Be(useSystemVisualStyle);
            System.Drawing.Color sourceColor = System.Drawing.Color.DarkGreen;
            System.Drawing.Color editorBackground = AppColor.EditorBackground.GetThemeColor();
            Color adapted = AvaloniaThemeResources.ToMediaColor(sourceColor.AdaptForeColor(editorBackground));
            adapted.Should().NotBe(Colors.DarkGreen);

            _module.SetSetting("core.commentchar", "#");
            window.Show();
            await viewer.ViewTextAsync(fileName, "  # Git comment");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            Color actual = textView.VisualLines.First().Elements.First().TextRunProperties.ForegroundBrush
                .Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            actual.Should().Be(useSystemVisualStyle ? Colors.DarkGreen : adapted);
        }
        finally
        {
            window.Close();
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            ApplyTheme(originalThemeId);
        }

        void ApplyTheme(ThemeId theme)
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [TestCase("COMMIT_EDITMSG", "Summarize the change", "#000000", "#F0F0F0")]
    [TestCase("COMMIT_EDITMSG", "# Repository comment", "#006400", null)]
    [TestCase("git-rebase-todo", "pick 89abcdef Summarize the change", "#000000", "#BEBEBE")]
    [TestCase("git-rebase-todo", "x deadbeef example", "#6D6D6D", "#969696")]
    public async Task Git_syntax_should_use_live_source_theme_roles(string fileName, string text, string lightColor, string? darkColor)
    {
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 580, Height = 260, Content = viewer };
        try
        {
            AppSettings.ThemeVariations = [];
            AppSettings.UseSystemVisualStyle.Value = false;
            ApplyTheme(ThemeId.DefaultLight);
            window.Show();
            await viewer.ViewTextAsync(fileName, text);
            TextView textView = viewer.TextEditor.TextArea.TextView;
            GitHighlightingStrategyBase strategy = textView.LineTransformers.OfType<GitHighlightingStrategyBase>().Single();
            ReadForeground(textView).Should().Be(Color.Parse(lightColor));

            ApplyTheme(ThemeId.DefaultDark);
            Color expectedDark = darkColor is null
                ? AvaloniaThemeResources.ToMediaColor(System.Drawing.Color.DarkGreen.AdaptForeColor(AppColor.EditorBackground.GetThemeColor()))
                : Color.Parse(darkColor);
            ReadForeground(textView).Should().Be(expectedDark);
            textView.LineTransformers.OfType<GitHighlightingStrategyBase>().Should().ContainSingle()
                .Which.Should().BeSameAs(strategy);

            ApplyTheme(ThemeId.DefaultLight);
            ReadForeground(textView).Should().Be(Color.Parse(lightColor));
        }
        finally
        {
            window.Close();
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            ApplyTheme(originalThemeId);
        }

        void ApplyTheme(ThemeId theme)
        {
            AppSettings.ThemeId = theme;
            AvaloniaThemeSettings.ApplyAppSettings();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Color ReadForeground(TextView textView)
        {
            window.UpdateLayout();
            return textView.VisualLines.First().Elements.First().TextRunProperties.ForegroundBrush
                .Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
    }

    [AvaloniaTest]
    public async Task Git_syntax_should_color_late_realized_lines_and_recolor_them_after_edits()
    {
        _module.SetSetting("core.commentchar", ";");
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 520, Height = 260, Content = viewer };
        try
        {
            string text = "Summary\n\n" + string.Join('\n', Enumerable.Repeat("ordinary body", 63)) + "\n; Git comment";
            window.Show();
            await viewer.ViewTextAsync("COMMIT_EDITMSG", text);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TextEditor editor = viewer.TextEditor;
            TextView textView = editor.TextArea.TextView;
            Color ordinary = ForegroundAt(1);
            DocumentLine lastLine = editor.Document.GetLineByNumber(editor.Document.LineCount);
            textView.VisualLines.Should().NotContain(line => line.FirstDocumentLine == lastLine);
            editor.TextArea.Caret.Line = lastLine.LineNumber;
            editor.TextArea.Caret.BringCaretToView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ForegroundAt(lastLine.LineNumber).Should().NotBe(ordinary);

            editor.Document.Replace(lastLine.Offset, 1, " ");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ForegroundAt(lastLine.LineNumber).Should().Be(ordinary);

            Color ForegroundAt(int number) => textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == number)
                .Elements.First().TextRunProperties.ForegroundBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Highlighted_occurrences_should_use_the_source_contrast_foreground_over_git_syntax(bool dark)
    {
        const string comment = "# Git comment";
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 580, Height = 260, Content = viewer };
        try
        {
            AppSettings.ThemeVariations = [];
            AppSettings.UseSystemVisualStyle.Value = false;
            AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            _module.SetSetting("core.commentchar", "#");
            window.Show();
            await viewer.ViewTextAsync("COMMIT_EDITMSG", $"{comment}\n{comment}\nOrdinary text");
            Color syntaxColor = ReadForeground(2);
            Color ordinaryColor = ReadForeground(3);
            System.Drawing.Color background = AppColor.HighlightAllOccurences.GetThemeColor();
            Color contrast = AvaloniaThemeResources.ToMediaColor(background.GetTextColor());
            syntaxColor.Should().NotBe(contrast, "the source occurrence color overrides a visibly different syntax color");

            viewer.TextEditor.Select(0, comment.Length);

            ReadForeground(2).Should().Be(contrast);
            ReadForeground(3).Should().Be(ordinaryColor);

            viewer.TextEditor.Select(0, 0);

            ReadForeground(2).Should().Be(syntaxColor);
        }
        finally
        {
            window.Close();
            AppSettings.ThemeId = originalThemeId;
            AppSettings.ThemeVariations = originalVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        Color ReadForeground(int lineNumber)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            VisualLine line = textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == lineNumber);
            return line.Elements.First().TextRunProperties.ForegroundBrush
                .Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
    }

    [AvaloniaTest]
    public void Highlighted_occurrences_should_use_the_source_contrast_foreground_over_diff_coloring()
    {
        const string word = "repeat";
        bool reverseGitColoring = AppSettings.ReverseGitColoring.Value;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 580, Height = 260, Content = viewer };
        try
        {
            AppSettings.ReverseGitColoring.Value = false;
            window.Show();
            viewer.ViewPatch($"@@ -1,2 +1,2 @@\n-{word}\n+{word}\n context\n", useGitColoring: true);
            Color diffColor = ReadAddedWordForeground();
            Color contrast = AvaloniaThemeResources.ToMediaColor(AppColor.HighlightAllOccurences.GetThemeColor().GetTextColor());
            diffColor.Should().NotBe(contrast);

            int removedWord = viewer.TextEditor.Text.IndexOf(word, StringComparison.Ordinal);
            viewer.TextEditor.Select(removedWord, word.Length);

            ReadAddedWordForeground().Should().Be(contrast);

            viewer.TextEditor.Select(0, 0);

            ReadAddedWordForeground().Should().Be(diffColor);
        }
        finally
        {
            window.Close();
            AppSettings.ReverseGitColoring.Value = reverseGitColoring;
        }

        Color ReadAddedWordForeground()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextView textView = viewer.TextEditor.TextArea.TextView;
            VisualLine line = textView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == 3);
            VisualLineElement wordElement = line.Elements.Single(element =>
                element.RelativeTextOffset <= 1 && element.RelativeTextOffset + element.DocumentLength > 1);
            return wordElement.TextRunProperties.ForegroundBrush
                .Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
    }

    [AvaloniaTest]
    [TestCase("COMMIT_EDITMSG", typeof(CommitMessageHighlightingStrategy))]
    [TestCase("git-rebase-todo", typeof(RebaseTodoHighlightingStrategy))]
    public async Task FileViewer_should_use_its_repository_for_git_specific_syntax(string name, Type expected)
    {
        using FileViewer viewer = CreateViewer();

        await viewer.ViewTextAsync(name, "pick fb42c9e example\n");

        viewer.TextEditor.SyntaxHighlighting.Should().BeNull();
        viewer.TextEditor.TextArea.TextView.LineTransformers.OfType<GitHighlightingStrategyBase>()
            .Should().ContainSingle().Which.Should().BeOfType(expected);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Display_options_should_apply_file_syntax_settings_and_independent_diff_rendering()
    {
        bool originalRememberNonPrinting = AppSettings.RememberShowNonPrintingCharsPreference;
        bool originalShowNonPrinting = AppSettings.ShowNonPrintingChars.Value;
        bool originalRememberSyntax = AppSettings.RememberShowSyntaxHighlightingInDiff;
        bool originalShowSyntax = AppSettings.ShowSyntaxHighlightingInDiff.Value;
        bool originalEolGlyph = AppSettings.ShowEolMarkerAsGlyph;
        int originalRuler = AppSettings.DiffVerticalRulerPosition;
        try
        {
            AppSettings.RememberShowNonPrintingCharsPreference.Value = true;
            AppSettings.ShowNonPrintingChars.Value = false;
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value = true;
            AppSettings.ShowSyntaxHighlightingInDiff.Value = true;
            AppSettings.ShowEolMarkerAsGlyph.Value = false;
            AppSettings.DiffVerticalRulerPosition.Value = 88;

            string filePath = Path.Combine(_workingDirectory, "Sample.cs");
            File.WriteAllText(filePath, "internal class Sample { }\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "Sample.cs" });
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "first" });
            ObjectId firstRevisionId = _module.GetCurrentCheckout();
            File.WriteAllText(filePath, "internal class Sample\n{\n    // visible whitespace\n}\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "Sample.cs" });
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "second" });
            ObjectId secondRevisionId = _module.GetCurrentCheckout();

            GitRevision firstRevision = new(firstRevisionId);
            GitRevision secondRevision = new(secondRevisionId) { ParentIds = [firstRevisionId] };
            GitItemStatus status = new("Sample.cs") { IsTracked = true };
            FileStatusItem item = new(firstRevision, secondRevision, status);
            FileViewer viewer = CreateViewer();
            FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();
            FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
            MenuItem showSyntaxHighlightingMenuItem = viewer.FindControl<MenuItem>("showSyntaxHighlightingToolStripMenuItem")!;
            Button showSyntaxHighlighting = viewer.FindControl<Button>("showSyntaxHighlighting")!;
            MenuItem showNonprintableCharactersMenuItem = viewer.FindControl<MenuItem>("showNonprintableCharactersToolStripMenuItem")!;
            Button showNonPrintChars = viewer.FindControl<Button>("showNonPrintChars")!;
            int reloadRequests = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => reloadRequests++;

            await viewer.ViewChangesAsync(item, CancellationToken.None);

            accessor.ViewMode.Should().Be(ViewMode.Diff);
            viewer.TextEditor.SyntaxHighlighting.Should().NotBeNull();
            viewer.TextEditor.SyntaxHighlighting!.Name.Should().Be("C#");
            (editor.DiffHighlightService is not null).Should().BeTrue();
            viewer.TextEditor.ShowLineNumbers.Should().BeFalse();
            showSyntaxHighlightingMenuItem.IsVisible.Should().BeTrue();
            showSyntaxHighlightingMenuItem.IsChecked.Should().BeTrue();
            showSyntaxHighlighting.Classes.Should().Contain("checked");
            viewer.VRulerPosition.Should().Be(88);
            viewer.TextEditor.Options.ShowColumnRulers.Should().BeTrue();

            showNonprintableCharactersMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            viewer.TextEditor.Options.ShowSpaces.Should().BeTrue();
            viewer.TextEditor.Options.ShowTabs.Should().BeTrue();
            viewer.TextEditor.Options.ShowEndOfLine.Should().BeTrue();
            viewer.TextEditor.Options.EndOfLineCRLFGlyph.Should().Be("\\r\\n");
            showNonPrintChars.Classes.Should().Contain("checked");
            AppSettings.ShowNonPrintingChars.Value.Should().BeTrue();

            showSyntaxHighlightingMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            viewer.TextEditor.SyntaxHighlighting.Should().BeNull();
            (editor.DiffHighlightService is not null).Should().BeTrue();
            AppSettings.ShowSyntaxHighlightingInDiff.Value.Should().BeFalse();
            reloadRequests.Should().Be(1);

            showSyntaxHighlightingMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            viewer.TextEditor.SyntaxHighlighting.Should().NotBeNull();
            (editor.DiffHighlightService is not null).Should().BeTrue();
            reloadRequests.Should().Be(2);
            viewer.FindControl<Border>("fileviewerToolbar")!.IsVisible = true;
            await CaptureModeIfRequestedAsync(viewer, "DisplayOptions");

            viewer.ShowLineNumbers = false;
            await viewer.ViewTextAsync("Sample.cs", "line one\nline two\n");
            viewer.TextEditor.ShowLineNumbers.Should().BeFalse();
            viewer.ShowLineNumbers = null;
            viewer.TextEditor.ShowLineNumbers.Should().BeTrue();
            showSyntaxHighlighting.IsVisible.Should().BeFalse();
        }
        finally
        {
            AppSettings.RememberShowNonPrintingCharsPreference.Value = originalRememberNonPrinting;
            AppSettings.ShowNonPrintingChars.Value = originalShowNonPrinting;
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value = originalRememberSyntax;
            AppSettings.ShowSyntaxHighlightingInDiff.Value = originalShowSyntax;
            AppSettings.ShowEolMarkerAsGlyph.Value = originalEolGlyph;
            AppSettings.DiffVerticalRulerPosition.Value = originalRuler;
        }
    }

    [AvaloniaTest]
    [TestCase("webp")]
    [TestCase("avif")]
    public async Task ViewFile_and_ViewGitItem_should_preview_the_original_new_image_formats(string extension)
    {
        const string webp = "UklGRjgAAABXRUJQVlA4ICwAAADwAQCdASoIAAYAAUAmJaACdLoB+AAF9AAA/vFNr/zNExzH7V//hV8bkLCgAA==";
        const string avif = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAADrbWV0YQAAAAAAAAAhaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAAAAAAAOcGl0bQAAAAAAAQAAAB5pbG9jAAAAAEQAAAEAAQAAAAEAAAETAAAAKQAAAChpaW5mAAAAAAABAAAAGmluZmUCAAAAAAEAAGF2MDFDb2xvcgAAAABqaXBycAAAAEtpcGNvAAAAFGlzcGUAAAAAAAAACAAAAAYAAAAQcGl4aQAAAAADCAgIAAAADGF2MUOBAAwAAAAAE2NvbHJuY2x4AAEADQAGgAAAABdpcG1hAAAAAAAAAAEAAQQBAoMEAAAAMW1kYXQSAAoIGAi9aICGg0IyGxTHh4ZlAgggnlAAAABIWtlc1jHEfIpQP81rqA==";
        string imageName = $"tiny.{extension}";
        string imagePath = Path.Combine(_workingDirectory, imageName);
        await File.WriteAllBytesAsync(imagePath, Convert.FromBase64String(extension == "webp" ? webp : avif));
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", imageName }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "image" }).Should().BeTrue();
        ObjectId revision = _module.GetCurrentCheckout();
        GitItemStatus item = new(imageName) { TreeId = _module.GetFileBlobHash(imageName, revision) };
        using FileViewer viewer = CreateViewer();
        PictureBoxEx preview = viewer.FindControl<PictureBoxEx>("ImagePreview")!;

        await viewer.ViewFileAsync(imagePath);
        AssertPreview();

        await File.WriteAllBytesAsync(imagePath, [0, 1, 2, 3]);
        await viewer.ViewGitItemAsync(item, revision);
        AssertPreview();

        await viewer.ViewFileAsync(imagePath);
        viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Text);
        viewer.GetText().Should().Contain($"Cannot view image {imagePath}");
        preview.Source.Should().BeNull();

        void AssertPreview()
        {
            viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Image);
            Bitmap bitmap = preview.Source.Should().BeOfType<Bitmap>().Subject;
            bitmap.PixelSize.Should().Be(new PixelSize(8, 6));
        }
    }

    [AvaloniaTest]
    public async Task ViewGitItemAsync_should_render_an_image_blob_and_preserve_view_state()
    {
        string imagePath = Path.Combine(_workingDirectory, "tiny.png");
        using (RenderTargetBitmap bitmap = new(new PixelSize(8, 8), new Vector(96, 96)))
        {
            using DrawingContext drawingContext = bitmap.CreateDrawingContext();
            drawingContext.FillRectangle(Brushes.Crimson, new Rect(0, 0, 8, 8));
            using FileStream imageStream = File.Create(imagePath);
            bitmap.Save(imageStream, PngBitmapEncoderOptions.Default);
        }

        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tiny.png" });
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "image" });
        ObjectId revision = _module.GetCurrentCheckout();
        ObjectId blob = _module.GetFileBlobHash("tiny.png", revision);
        GitItemStatus item = new("tiny.png") { TreeId = blob };
        FileViewer viewer = CreateViewer();
        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();
        Border pictureBox = viewer.FindControl<Border>("PictureBox")!;
        PictureBoxEx imagePreview = viewer.FindControl<PictureBoxEx>("ImagePreview")!;

        await viewer.ViewGitItemAsync(item, revision);

        accessor.ViewMode.Should().Be(ViewMode.Image);
        pictureBox.IsVisible.Should().BeTrue();
        viewer.TextEditor.IsVisible.Should().BeFalse();
        imagePreview.Source.Should().NotBeNull();

        await CaptureModeIfRequestedAsync(viewer, "Image");

        string iconPath = Path.Combine(GetRepositoryRoot(), "src", "app", "GitUI", "Resources", "Icons", "difftastic.ico");
        await viewer.ViewFileAsync(iconPath);

        accessor.ViewMode.Should().Be(ViewMode.Image);
        imagePreview.Source.Should().NotBeNull();
    }

    [AvaloniaTest]
    [TestCase("available")]
    [TestCase("missing")]
    [TestCase("failed")]
    public async Task ViewGitItemAsync_should_read_image_blobs_off_the_dispatcher_and_preserve_the_fallback(string result)
    {
        const string imageName = "sample.ico";
        string imagePath = Path.Combine(GetRepositoryRoot(), "src", "app", "GitUI", "Resources", "Icons", "difftastic.ico");
        byte[] imageBytes = await File.ReadAllBytesAsync(imagePath);
        ObjectId blob = ObjectId.Random();
        bool? startedOnDispatcher = null;
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetFileStreamAsync(blob.ToString(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                startedOnDispatcher = Dispatcher.UIThread.CheckAccess();
                return result switch
                {
                    "available" => Task.FromResult<MemoryStream?>(new MemoryStream(imageBytes, writable: false)),
                    "missing" => Task.FromResult<MemoryStream?>(null),
                    _ => Task.FromException<MemoryStream?>(new IOException("Could not read the image blob.")),
                };
            });
        module.GetFileText(blob, Arg.Any<Encoding>(), stripAnsiEscapeCodes: true).Returns("\0image bytes");
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(_serviceContainer, module));
        FileStatusItem item = new(null, new GitRevision(ObjectId.Random()), new GitItemStatus(imageName) { TreeId = blob });
        Action openWithDifftool = () => { };
        using FileViewer viewer = new() { UICommandsSource = source };
        FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;

        await viewer.ViewGitItemAsync(item, line: null, openWithDifftool);

        if (result == "available")
        {
            viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Image);
            viewer.FindControl<PictureBoxEx>("ImagePreview")!.Source.Should().NotBeNull();
        }
        else
        {
            viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Text);
            viewer.GetText().Should().StartWith("Cannot view image " + imageName).And.Contain("0000");
        }

        viewer.GetAvaloniaTestAccessor().ViewItem.Should().BeSameAs(item);
        editor.OpenWithDifftool.Should().BeSameAs(openWithDifftool);
        startedOnDispatcher.Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task ViewGitItemAsync_should_publish_the_original_unsupported_file_notification()
    {
        const string fileName = "unreadable.txt";
        ObjectId blob = ObjectId.Random();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetFileText(blob, Arg.Any<Encoding>(), stripAnsiEscapeCodes: true)
            .Returns(_ => throw new IOException("Could not read the text blob."));
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(_serviceContainer, module));
        FileStatusItem item = new(null, new GitRevision(ObjectId.Random()), new GitItemStatus(fileName) { TreeId = blob });
        using FileViewer viewer = new() { UICommandsSource = source };

        await viewer.ViewTextAsync("previous.txt", "previous content");
        List<EventArgs?> notifications = [];
        viewer.TextLoaded += (_, args) => notifications.Add(args);

        await viewer.ViewGitItemAsync(item, line: null, openWithDifftool: null);

        viewer.GetText().Should().StartWith("Unsupported file: ").And.Contain("Could not read the text blob.");
        viewer.GetAvaloniaTestAccessor().ViewItem.Should().BeNull();
        notifications.Should().ContainSingle().Which.Should().BeNull();
    }

    [AvaloniaTest]
    public async Task FileViewer_should_accept_disk_loads_after_reattachment_and_reject_them_after_disposal()
    {
        const string fileName = "file-viewer-lifetime.txt";
        string fullPath = Path.Combine(_workingDirectory, fileName);
        await File.WriteAllTextAsync(fullPath, "initial contents");
        using FileViewer viewer = CreateViewer();
        Grid layout = new() { Children = { viewer } };
        Window window = new() { Width = 580, Height = 260, Content = layout };
        try
        {
            window.Show();
            await viewer.ViewFileAsync(fileName);
            viewer.GetText().Should().Be("initial contents");

            layout.Children.Remove(viewer);
            await File.WriteAllTextAsync(fullPath, "contents after reattachment");
            layout.Children.Add(viewer);
            await viewer.ViewFileAsync(fileName);
            viewer.GetText().Should().Be("contents after reattachment");

            ((IDisposable)viewer).Dispose();
            await File.WriteAllTextAsync(fullPath, "late contents");
            Func<Task> load = () => viewer.ViewFileAsync(fileName);

            await load.Should().ThrowAsync<ObjectDisposedException>();
            viewer.GetText().Should().Be("contents after reattachment");
            layout.Children.Remove(viewer);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_cancel_an_inflight_blob_read_when_disposed()
    {
        TaskCompletionSource<CancellationToken> imageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MemoryStream?> finishImageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FileViewer viewer = CreateViewerWithPendingImage(imageRead, finishImageRead.Task, out FileStatusItem item);
        await viewer.ViewTextAsync("previous.txt", "previous selection");
        Task pending = viewer.ViewGitItemAsync(item, line: null, openWithDifftool: null);
        try
        {
            CancellationToken loadToken = await imageRead.Task.WaitAsync(TimeSpan.FromSeconds(5));

            ((IDisposable)viewer).Dispose();

            loadToken.IsCancellationRequested.Should().BeTrue();
        }
        finally
        {
            finishImageRead.TrySetResult(null);
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }

        viewer.GetText().Should().Be("previous selection");
    }

    [AvaloniaTest]
    public async Task FileViewer_owner_close_input_should_cancel_pending_reads_and_release_command_subscriptions()
    {
        ObjectId blob = ObjectId.Random();
        TaskCompletionSource<CancellationToken> imageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MemoryStream?> finishImageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetFileText(blob, Arg.Any<Encoding>(), stripAnsiEscapeCodes: true).Returns("\0image bytes");
        module.GetFileStreamAsync(blob.ToString(), Arg.Any<CancellationToken>())
            .Returns(finishImageRead.Task)
            .AndDoes(call => imageRead.SetResult(call.ArgAt<CancellationToken>(1)));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _commands.GetService(call.Arg<Type>()));
        using FormEditor owner = new(commands, fileName: null, showWarning: false);
        FileViewer viewer = owner.GetTestAccessor().FileViewer;
        owner.Show();
        await viewer.ViewTextAsync("previous.txt", "previous selection");
        FieldInfo commandChanged = typeof(GitModuleForm).GetField(nameof(GitModuleForm.UICommandsChanged), BindingFlags.Instance | BindingFlags.NonPublic)!;
        EventHandler<GitUIPostActionEventArgs>? settingsChanged = commands.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == "add_PostSettings")
            .Select(call => call.GetArguments()[0]).OfType<EventHandler<GitUIPostActionEventArgs>>()
            .Single(handler => ReferenceEquals(handler.Target, viewer));
        GetCommandSubscriptions().Should().Contain(handler => ReferenceEquals(handler.Target, viewer));

        FileStatusItem item = new(null, new GitRevision(ObjectId.Random()), new GitItemStatus("sample.ico") { TreeId = blob });
        Task pending = viewer.ViewGitItemAsync(item, line: null, openWithDifftool: null);
        try
        {
            CancellationToken token = await imageRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            owner.ClickControl(viewer.TextEditor.TextArea);
            viewer.TextEditor.TextArea.IsKeyboardFocusWithin.Should().BeTrue();
            owner.PressKey(Key.Escape, PhysicalKey.Escape);
            await WaitUntilAsync(() => !owner.IsVisible && token.IsCancellationRequested);
            GetCommandSubscriptions().Should().NotContain(handler => ReferenceEquals(handler.Target, viewer));
            commands.Received(1).PostSettings -= settingsChanged;
        }
        finally
        {
            finishImageRead.TrySetResult(null);
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            owner.Close();
        }

        viewer.GetText().Should().Be("previous selection");

        Delegate[] GetCommandSubscriptions() => (commandChanged.GetValue(owner) as Delegate)?.GetInvocationList() ?? [];
    }

    [AvaloniaTest]
    public async Task Superseded_blob_callers_cancellation_should_not_cancel_the_replacement_view()
    {
        using CancellationTokenSource superseded = new();
        TaskCompletionSource<CancellationToken> imageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MemoryStream?> finishImageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FileViewer viewer = CreateViewerWithPendingImage(imageRead, finishImageRead.Task, out FileStatusItem item);
        await viewer.ViewTextAsync("previous.txt", "previous selection");
        Task oldView = viewer.ViewGitItemAsync(item, line: null, openWithDifftool: null, cancellationToken: superseded.Token);
        try
        {
            CancellationToken oldLoadToken = await imageRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenRegistration cancelSupersededCaller = oldLoadToken.Register(superseded.Cancel);
            await viewer.ViewTextAsync("new.txt", "new selection");
            superseded.IsCancellationRequested.Should().BeTrue();
            viewer.GetText().Should().Be("new selection");
        }
        finally
        {
            finishImageRead.TrySetResult(null);
            await oldView.WaitAsync(TimeSpan.FromSeconds(5));
        }

        viewer.GetText().Should().Be("new selection");
    }

    [AvaloniaTest]
    public async Task ViewTextAsync_should_preserve_the_current_document_when_its_own_caller_is_cancelled()
    {
        TaskCompletionSource<CancellationToken> imageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MemoryStream?> finishImageRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FileViewer viewer = CreateViewerWithPendingImage(imageRead, finishImageRead.Task, out FileStatusItem item);
        await viewer.ViewTextAsync("previous.txt", "previous selection");
        Task pendingView = viewer.ViewGitItemAsync(item, line: null, openWithDifftool: null);
        try
        {
            CancellationToken currentLoad = await imageRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            CancellationToken caller = new(canceled: true);

            Func<Task> show = () => viewer.ViewTextAsync("cancelled.txt", "cancelled selection", cancellationToken: caller);

            await show.Should().ThrowAsync<OperationCanceledException>();
            viewer.GetText().Should().Be("previous selection");
            currentLoad.IsCancellationRequested.Should().BeFalse("a request with an already-cancelled caller never replaces the pending view");
        }
        finally
        {
            finishImageRead.TrySetResult(null);
            await pendingView.WaitAsync(TimeSpan.FromSeconds(5));
        }

        viewer.GetText().Should().StartWith("Cannot view image sample.ico");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_report_a_rendering_failure_for_the_current_image(bool replaceSource)
    {
        using FileViewer viewer = CreateViewer();
        string iconPath = Path.Combine(GetRepositoryRoot(), "src", "app", "GitUI", "Resources", "Icons", "difftastic.ico");
        await viewer.ViewFileAsync(iconPath);
        Border pictureBox = viewer.FindControl<Border>("PictureBox")!;
        PictureBoxEx preview = viewer.FindControl<PictureBoxEx>("ImagePreview")!;
        pictureBox.IsVisible.Should().BeTrue();
        viewer.TextEditor.IsVisible.Should().BeFalse();

        IImage failingImage = Substitute.For<IImage>();
        failingImage.Size.Returns(new Size(16, 16));
        failingImage.When(image => image.Draw(Arg.Any<DrawingContext>(), Arg.Any<Rect>(), Arg.Any<Rect>()))
            .Do(_ => throw new InvalidOperationException("Image could not be drawn."));
        preview.Source = failingImage;
        preview.Measure(new Size(32, 32));
        preview.Arrange(new Rect(0, 0, 32, 32));
        DrawingGroup drawing = new();
        using (DrawingContext context = drawing.Open())
        {
            preview.Render(context);
        }

        IImage? replacement = null;
        if (replaceSource)
        {
            replacement = new DrawingImage();
            preview.Source = replacement;
        }

        Dispatcher.UIThread.RunJobs();

        pictureBox.IsVisible.Should().Be(replaceSource);
        viewer.TextEditor.IsVisible.Should().Be(!replaceSource);
        if (replaceSource)
        {
            preview.Source.Should().BeSameAs(replacement);
            viewer.GetText().Should().BeEmpty();
        }
        else
        {
            viewer.GetText().Should().Be("Cannot view image \nInvalidOperationException: Image could not be drawn.");
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_report_file_size_errors_and_continue_loading(bool sizeLookupFails)
    {
        const string contents = "The file contents";
        const string error = "The metadata is unavailable.";
        string path = Path.Combine(_workingDirectory, "metadata-error.txt");
        await File.WriteAllTextAsync(path, contents);

        IFileInfo fileInfo = Substitute.For<IFileInfo>();
        fileInfo.Length.Returns(_ => sizeLookupFails ? throw new IOException(error) : contents.Length);
        IFileInfoFactory fileInfoFactory = Substitute.For<IFileInfoFactory>();
        fileInfoFactory.New(path).Returns(fileInfo);
        IFileSystem metadataFileSystem = Substitute.For<IFileSystem>();
        metadataFileSystem.FileInfo.Returns(fileInfoFactory);
        _serviceContainer.RemoveService(typeof(IFileSystem));
        _serviceContainer.AddService<IFileSystem>(metadataFileSystem);

        WinFormsShims.IMessageBoxHost? previousHost;
        try
        {
            previousHost = WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            previousHost = null;
        }

        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        using FileViewer viewer = CreateViewer();
        Window owner = new() { Width = 480, Height = 270, Content = viewer };
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = host;
            owner.Show();
            await viewer.ViewFileAsync(path);

            host.Received(sizeLookupFails ? 1 : 0).Show(
                viewer,
                error + Environment.NewLine + path,
                GitUI.TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error,
                WinFormsShims.MessageBoxDefaultButton.Button1);
            viewer.GetText().Should().Be(contents);
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task ViewGitItemAsync_should_show_a_large_committed_blob_without_deferring_after_preview_is_requested()
    {
        const string fileName = "large.bin";
        byte[] content = new byte[(5 * 1024 * 1024) + 1];
        content[0] = 0xFF;
        File.WriteAllBytes(Path.Combine(_workingDirectory, fileName), content);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName });
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "large blob".Quote() });
        ObjectId revision = _module.GetCurrentCheckout();
        GitItemStatus item = new(fileName) { TreeId = _module.GetFileBlobHash(fileName, revision) };
        using FileViewer viewer = CreateViewer();
        HyperlinkButton previewLink = viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!;

        await viewer.ViewFileAsync(fileName);
        previewLink.IsVisible.Should().BeTrue();

        await viewer.ViewGitItemAsync(item, revision);

        previewLink.IsVisible.Should().BeTrue();
        viewer.TextEditor.Text.Should().BeEmpty();
        previewLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => viewer.TextEditor.Text.Contains(fileName, StringComparison.Ordinal));

        previewLink.IsVisible.Should().BeFalse();
        viewer.TextEditor.Text.Should().Contain(fileName);
        viewer.FilePreamble.Should().BeEmpty();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Viewing_an_image_should_clear_the_previous_text_preamble(bool useBlob)
    {
        const string imageName = "sample.ico";
        const string textName = "previous.txt";
        string imagePath = Path.Combine(GetRepositoryRoot(), "src", "app", "GitUI", "Resources", "Icons", "difftastic.ico");
        File.Copy(imagePath, Path.Combine(_workingDirectory, imageName));
        File.WriteAllText(Path.Combine(_workingDirectory, textName), "previous text", Encoding.Unicode);
        using FileViewer viewer = CreateViewer();
        await viewer.ViewFileAsync(textName);
        viewer.FilePreamble.Should().Equal(Encoding.Unicode.GetPreamble());

        if (useBlob)
        {
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", imageName });
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "image blob".Quote() });
            ObjectId revision = _module.GetCurrentCheckout();
            GitItemStatus item = new(imageName) { TreeId = _module.GetFileBlobHash(imageName, revision) };
            await viewer.ViewGitItemAsync(item, revision);
        }
        else
        {
            await viewer.ViewFileAsync(imageName);
        }

        viewer.GetAvaloniaTestAccessor().ViewMode.Should().Be(ViewMode.Image);
        viewer.FilePreamble.Should().BeNull();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ViewFileAsync_should_show_path_errors_without_diff_actions(bool isDirectory)
    {
        const string path = "unavailable";
        string fullPath = Path.Combine(_workingDirectory, path);
        if (isDirectory)
        {
            Directory.CreateDirectory(fullPath);
        }

        GitItemStatus status = new(path) { IsNew = true, Staged = StagedStatus.WorkTree };
        FileStatusItem item = new(new GitRevision(ObjectId.IndexId), new GitRevision(ObjectId.WorkTreeId), status);
        using FileViewer viewer = CreateViewer();
        FileViewerInternal editor = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;

        await viewer.ViewFileAsync(path, item: item, line: 10, openWithDifftool: () => { });

        viewer.TextEditor.Text.Should().Be(isDirectory ? $"Directory: {path}" : $"File {fullPath} does not exist");
        viewer.SupportLinePatching.Should().BeFalse();
        editor.OpenWithDifftool.Should().BeNull();
    }

    [AvaloniaTest]
    public async Task ViewPatchAsync_should_publish_text_after_applying_the_requested_line()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        GitRevision first = new(ObjectId.Random());
        GitRevision second = new(ObjectId.Random());
        FileStatusItem item = new(first, second, new GitItemStatus("sample.txt") { IsChanged = true, IsTracked = true });
        const string patch = "diff --git a/sample.txt b/sample.txt\n--- a/sample.txt\n+++ b/sample.txt\n"
            + "@@ -1 +1 @@\n-old\n+first\n@@ -30 +30 @@\n-before\n+target\n";
        try
        {
            editor.Show();
            List<int> publishedLines = [];
            viewer.TextLoaded += (_, _) => publishedLines.Add(viewer.TextEditor.TextArea.Caret.Line);

            await viewer.ViewPatchAsync(item, patch, line: 30, openWithDifftool: null);

            viewer.TextEditor.TextArea.Caret.Line.Should().Be(9);
            publishedLines.Should().Equal(9);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    public async Task ViewFixedPatchAsync_should_defer_an_oversized_patch()
    {
        using FileViewer viewer = CreateViewer();
        const int lineLength = 1024;
        const int addedLines = (5 * 1024 * 1024 / lineLength) + 1;
        string addedLine = "+" + new string('x', lineLength - 2) + "\n";
        string patch = $"diff --git a/sample.txt b/sample.txt\n--- /dev/null\n+++ b/sample.txt\n@@ -0,0 +1,{addedLines} @@\n"
            + string.Concat(Enumerable.Repeat(addedLine, addedLines));

        await viewer.ViewFixedPatchAsync("sample.patch", patch);

        viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!.IsVisible.Should().BeTrue();
        viewer.GetText().Should().BeEmpty();

        const string smallerPatch = "@@ -1 +1 @@\n-before\n+after\n";
        await viewer.ViewFixedPatchAsync("sample.patch", smallerPatch);

        viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!.IsVisible.Should().BeFalse();
        viewer.GetText().Should().Be(smallerPatch);
    }

    [AvaloniaTest]
    [TestCase(ViewMode.Difftastic)]
    [TestCase(ViewMode.RangeDiff)]
    [TestCase(ViewMode.Grep)]
    public async Task Special_diff_loads_should_publish_on_the_owner_ui_thread(ViewMode viewMode)
    {
        using FormEditor editor = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = editor.FindControl<FileViewer>("fileViewer")!;
        GitRevision revision = new(ObjectId.Random());
        FileStatusItem item = new(null, revision, new GitItemStatus("sample.txt") { IsTracked = true });
        try
        {
            editor.Show();
            List<bool> publishThreadAccess = [];
            viewer.TextLoaded += (_, _) => publishThreadAccess.Add(Dispatcher.UIThread.CheckAccess());

            await Task.Run(() =>
            {
                Dispatcher.UIThread.CheckAccess().Should().BeFalse();
                return viewMode switch
                {
                    ViewMode.Difftastic => viewer.ViewDifftasticAsync("sample.txt", "sample.txt --- Text\n1 worker content\n"),
                    ViewMode.RangeDiff => viewer.ViewRangeDiffAsync("sample.txt", "1: abc1234 = 1: abc1234 worker content\n"),
                    ViewMode.Grep => viewer.ViewGrepAsync(item, "12:worker content\n"),
                    _ => throw new ArgumentOutOfRangeException(nameof(viewMode)),
                };
            });

            viewer.GetText().Should().Contain("worker content");
            publishThreadAccess.Should().Equal(true);
        }
        finally
        {
            editor.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormEditor_should_keep_the_document_clean_when_a_large_preview_replaces_it(bool fromDisk)
    {
        using FormEditor form = new(_commands, fileName: null, showWarning: false);
        using FileViewer viewer = form.FindControl<FileViewer>("fileViewer")!;
        await viewer.ViewTextAsync("initial.txt", "initial content");
        form.GetTestAccessor().HasChanges.Should().BeFalse();

        HyperlinkButton preview = viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!;
        List<(string Text, bool PreviewVisible)> loadedStates = [];
        viewer.TextLoaded += (_, _) => loadedStates.Add((viewer.GetText(), preview.IsVisible));
        string oversized = new('x', (5 * 1024 * 1024) + 1);

        if (fromDisk)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, "large.txt"), oversized);
            await viewer.ViewFileAsync("large.txt");
        }
        else
        {
            await viewer.ViewTextAsync("large.txt", oversized);
        }

        viewer.GetText().Should().BeEmpty();
        preview.IsVisible.Should().BeTrue();
        form.GetTestAccessor().HasChanges.Should().BeFalse();
        loadedStates.Should().Equal((string.Empty, false));
    }

    [AvaloniaTest]
    [TestCase(1, 1024 * 1024, false)]
    [TestCase(1, (1024 * 1024) + 1, true)]
    [TestCase(0, (5 * 1024 * 1024) + 1, false)]
    [NonParallelizable]
    public async Task ViewTextAsync_should_honor_the_configured_preview_limit(int megabytes, int length, bool deferred)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxDiffFileSizeMb.Value = megabytes;
        using FileViewer viewer = CreateViewer();
        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();

        await viewer.ViewTextAsync("large.txt", new string('x', length));

        accessor.ShowPreviewLink.IsVisible.Should().Be(deferred);
        viewer.TextEditor.Text.Length.Should().Be(deferred ? 0 : length);
    }

    [AvaloniaTest]
    [TestCase(100, (100 * 1024L * 1024) + 1, true)]
    [TestCase(10_000, 150 * 1024L * 1024, true)]
    [TestCase(0, 10_000 * 1024L * 1024, false)]
    [NonParallelizable]
    public async Task ShowOrDeferAsync_should_apply_the_cap_and_disabled_limit(int megabytes, long length, bool deferred)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxDiffFileSizeMb.Value = megabytes;
        using FileViewer viewer = CreateViewer();
        FileViewer.TestAccessor accessor = viewer.GetTestAccessor();
        bool showInvoked = false;

        await accessor.ShowOrDeferAsync(length, () =>
        {
            showInvoked = true;
            return Task.CompletedTask;
        });

        accessor.IsShowDeferred.Should().Be(deferred);
        showInvoked.Should().Be(!deferred);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task ViewChangesAsync_should_show_the_gitlink_sha_when_the_submodule_and_cached_status_are_unavailable(bool precomputedNull)
    {
        using GitModuleTestHelper submodule = new("sub");
        using GitModuleTestHelper repository = new("super");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -qm before").Should().BeTrue();
        ObjectId before = module.GetCurrentCheckout();
        repository.AddSubmodule(submodule, "submod");
        ObjectId after = module.GetCurrentCheckout();
        ObjectId sha = submodule.Module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--detach", before.ToString() }).Should().BeTrue();
        TestDirectory.Delete(Path.Combine(module.WorkingDir, "submod"));

        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(_serviceContainer, module));
        using FileViewer viewer = new() { UICommandsSource = source };
        GitItemStatus status = new("submod") { IsSubmodule = true };
        if (precomputedNull)
        {
            status.SetSubmoduleStatus(ThreadHelper.JoinableTaskFactory.RunAsync(() => Task.FromResult<GitSubmoduleStatus?>(null)));
        }

        FileStatusItem item = new(new GitRevision(before), new GitRevision(after), status);
        await viewer.ViewChangesAsync(item, CancellationToken.None);

        viewer.GetText().Should().Contain(sha.ToString());
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void GetDifftasticArguments_should_recalculate_the_even_width_when_the_editor_font_changes()
    {
        string[] variables = ["DFT_COLOR", "DFT_BACKGROUND", "DFT_SYNTAX_HIGHLIGHT", "DFT_CONTEXT", "DFT_STRIP_CR", "DFT_WIDTH", "WSLENV"];
        Dictionary<string, string?> original = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 1200, Height = 500, Content = viewer };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            viewer.TextEditor.FontSize = 10;
            (ArgumentString firstArgs, string firstKey) = viewer.GetDifftasticArguments();
            string firstWidth = Environment.GetEnvironmentVariable("DFT_WIDTH")!;
            firstArgs.ToString().Should().Contain("--tool=difftastic");
            firstKey.Should().Contain($";DFT_WIDTH={firstWidth}");

            viewer.TextEditor.FontSize = 26;
            (ArgumentString secondArgs, string secondKey) = viewer.GetDifftasticArguments();
            string secondWidth = Environment.GetEnvironmentVariable("DFT_WIDTH")!;
            secondArgs.Should().Be(firstArgs);
            secondKey.Should().Contain($";DFT_WIDTH={secondWidth}");

            int firstColumns = int.Parse(firstWidth, System.Globalization.CultureInfo.InvariantCulture);
            int secondColumns = int.Parse(secondWidth, System.Globalization.CultureInfo.InvariantCulture);
            firstColumns.Should().BeInRange(88, 200);
            secondColumns.Should().BeInRange(88, 200).And.BeLessThan(firstColumns);
            (firstColumns % 2).Should().Be(0);
            (secondColumns % 2).Should().Be(0);
        }
        finally
        {
            window.Close();
            foreach ((string name, string? value) in original)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task ViewFileAsync_should_handle_a_missing_file_after_the_preview_warning()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxDiffFileSizeMb.Value = 1;
        const string name = "deferred.txt";
        string path = Path.Combine(_workingDirectory, name);
        File.WriteAllText(path, new string('x', (1024 * 1024) + 1));
        using FileViewer viewer = CreateViewer();
        await viewer.ViewFileAsync(name);
        HyperlinkButton preview = viewer.GetAvaloniaTestAccessor().ShowPreviewLink;
        preview.IsVisible.Should().BeTrue();
        File.Delete(path);
        int loaded = 0;
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.TextLoaded += (_, _) =>
        {
            loaded++;
            completion.TrySetResult();
        };

        WinFormsShims.Application.ThreadException += Report;
        try
        {
            preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
            loaded.Should().Be(1);
            viewer.GetText().Should().StartWith("Unsupported file: ").And.Contain(name);
            viewer.GetAvaloniaTestAccessor().ViewItem.Should().BeNull();
            preview.IsVisible.Should().BeFalse();
        }
        finally
        {
            WinFormsShims.Application.ThreadException -= Report;
        }

        void Report(object? sender, System.Threading.ThreadExceptionEventArgs args) => completion.TrySetException(args.Exception);
    }

    [AvaloniaTest]
    public async Task ViewTextAsync_should_defer_large_content_until_the_preview_link_is_clicked()
    {
        FileViewer viewer = CreateViewer();
        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();
        string largeText = new('x', (5 * 1024 * 1024) + 1);

        await viewer.ViewTextAsync("large.txt", largeText);

        accessor.ShowPreviewLink.IsVisible.Should().BeTrue();
        accessor.ShowPreviewLink.Content.Should().Be("This file is 5.0 MB. Showing large files can be slow. Click to show anyway.");
        viewer.TextEditor.Text.Should().BeEmpty();
        await CaptureModeIfRequestedAsync(viewer, "LargePreview");

        // Closing the opt-in capture host deliberately cancels detached viewer work, just as
        // closing a real parent view does. Restore the preview request before exercising it.
        await viewer.ViewTextAsync("large.txt", largeText);

        accessor.ShowPreviewLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => viewer.TextEditor.Text.Length == largeText.Length);

        accessor.ShowPreviewLink.IsVisible.Should().BeFalse();
        viewer.TextEditor.Text.Should().Be(largeText);
    }

    [AvaloniaTest]
    public async Task FileViewer_should_follow_the_editor_leave_route_for_its_hover_toolbar()
    {
        using FileViewer viewer = CreateViewer();
        Border outside = new() { Background = Brushes.Transparent, Height = 32 };
        Grid content = new() { RowDefinitions = new RowDefinitions("*,Auto") };
        content.Children.Add(viewer);
        content.Children.Add(outside);
        Grid.SetRow(outside, 1);
        Window window = new() { Width = 700, Height = 360, Content = content };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("large.txt", new string('x', (5 * 1024 * 1024) + 1));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            HyperlinkButton preview = viewer.FindControl<HyperlinkButton>("_NO_TRANSLATE_lblShowPreview")!;
            preview.IsVisible.Should().BeTrue();
            toolbar.IsVisible.Should().BeFalse();

            Point editorPoint = viewer.TranslatePoint(new Point(160, 160), window)!.Value;
            window.MouseMove(editorPoint, RawInputModifiers.None);
            toolbar.IsVisible.Should().BeTrue();
            window.UpdateLayout();

            window.MouseMove(CenterOf(toolbar), RawInputModifiers.None);
            toolbar.IsVisible.Should().BeTrue("the source keeps its toolbar while the pointer moves onto it");

            window.MouseMove(editorPoint, RawInputModifiers.None);
            window.MouseMove(CenterOf(preview), RawInputModifiers.None);
            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            toolbar.IsVisible.Should().BeFalse("a different child ends the editor hover");

            window.MouseMove(editorPoint, RawInputModifiers.None);
            toolbar.IsVisible.Should().BeTrue();
            window.MouseMove(CenterOf(outside), RawInputModifiers.None);
            toolbar.IsVisible.Should().BeFalse("leaving the editor outside the FileViewer also ends its hover");
        }
        finally
        {
            window.Close();
        }

        Point CenterOf(Control control)
        {
            Point center = new(control.Bounds.Width / 2, control.Bounds.Height / 2);
            return control.TranslatePoint(center, window)!.Value;
        }
    }

    [AvaloniaTest]
    [TestCase("showNonPrintChars", false)]
    [TestCase("showSyntaxHighlighting", true)]
    [TestCase("ignoreWhiteSpaces", true)]
    public async Task FileViewer_hover_toolbar_should_stay_visible_through_selection_and_reload(string buttonName, bool reload)
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        Border outside = new() { Background = Brushes.Transparent, Height = 32 };
        Grid content = new() { RowDefinitions = new RowDefinitions("*,Auto"), Children = { viewer, outside } };
        Grid.SetRow(outside, 1);
        Window window = new() { Width = 650, Height = 312, Content = content };
        try
        {
            window.Show();
            FileStatusItem item = new(new GitRevision(ObjectId.Random()), new GitRevision(ObjectId.Random()), new GitItemStatus("sample.cs"));
            const string Patch = "diff --git a/sample.cs b/sample.cs\n--- a/sample.cs\n+++ b/sample.cs\n@@ -1 +1 @@\n-old\n+new\n";
            await viewer.ViewPatchAsync(item, Patch, line: null, openWithDifftool: null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            TextView view = viewer.TextEditor.TextArea.TextView;
            Point body = view.TranslatePoint(new Point(80, 80), window)!.Value;
            window.MouseMove(body);
            window.UpdateLayout();
            toolbar.IsVisible.Should().BeTrue();

            List<bool> visibility = [];
            toolbar.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty)
                {
                    visibility.Add(toolbar.IsVisible);
                }
            };

            window.MouseDown(body, MouseButton.Left);
            window.MouseUp(body, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            visibility.Should().BeEmpty("capturing a selection inside the editor is not a pointer exit");
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();

            int requests = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => requests++;
            Button button = viewer.FindControl<Button>(buttonName)!;
            Point click = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(click);
            window.MouseDown(click, MouseButton.Left);
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
            window.MouseUp(click, MouseButton.Left);
            requests.Should().Be(reload ? 1 : 0);
            if (reload)
            {
                await viewer.ViewPatchAsync(item, Patch, line: null, openWithDifftool: null);
            }

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            visibility.Should().BeEmpty();
            toolbar.IsEffectivelyVisible.Should().BeTrue();
            button.IsPointerOver.Should().BeTrue();
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();

            window.MouseMove(body);
            window.MouseMove(outside.TranslatePoint(new Point(16, 16), window)!.Value);
            toolbar.IsVisible.Should().BeFalse();
            viewer.TextEditor.TextArea.IsFocused.Should().BeTrue();
            int releases = 0;
            viewer.TextEditor.TextArea.AddHandler(InputElement.KeyUpEvent, (_, e) =>
            {
                if (e.Key == Key.Down)
                {
                    releases++;
                }
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            window.PressKey(Key.Down, PhysicalKey.ArrowDown);
            releases.Should().Be(1);

            window.MouseMove(body);
            window.UpdateLayout();
            button.Focus(NavigationMethod.Tab).Should().BeTrue();
            viewer.FindControl<ComboBox>("encodingToolStripComboBox")!.Focus(NavigationMethod.Pointer).Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_hover_toolbar_should_match_the_native_item_and_icon_bounds_after_scaling()
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 650, Height = 280, Content = viewer };
        try
        {
            window.Show();
            viewer.ViewPatch("@@ -1 +1 @@\n-old\n+new\n");
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            StackPanel row = (StackPanel)toolbar.Child!;
            toolbar.IsVisible = true;
            foreach (double scale in new[] { 1.0, 1.5, 1.0 })
            {
                window.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                int width = scale == 1 ? 410 : 535;
                int height = scale == 1 ? 25 : 38;
                int top = scale == 1 ? 1 : 2;
                double x = 0;
                using AwesomeAssertions.Execution.AssertionScope assertions = new();
                (toolbar.Bounds.Width * scale).Should().BeApproximately(width, 0.01);
                (toolbar.Bounds.Height * scale).Should().BeApproximately(height, 0.01);
                ((viewer.Bounds.Width - toolbar.Bounds.Right) * scale).Should().BeApproximately(40, 0.01);
                row.Children.Count(c => c.IsEffectivelyVisible).Should().Be(14);
                foreach (Control control in row.Children)
                {
                    int itemWidth = control switch
                    {
                        Separator => 6,
                        ComboBox => 140,
                        _ => scale == 1 ? 23 : 34
                    };
                    if (control is ComboBox)
                    {
                        x += top;
                    }

                    (control.Bounds.X * scale).Should().BeApproximately(x, 0.01);
                    (control.Bounds.Width * scale).Should().BeApproximately(itemWidth, 0.01);
                    (control.Bounds.Y * scale).Should().BeApproximately(control is Button ? top : 0, 0.01);
                    (control.Bounds.Height * scale).Should().BeApproximately(control is Button ? 22 * scale : height, 0.01);
                    if (control is Button button)
                    {
                        Image image = button.GetVisualDescendants().OfType<Image>().Single();
                        Point icon = image.TranslatePoint(default, button)!.Value;
                        ((icon.X + (image.Bounds.Width / 2)) * scale).Should().BeApproximately(itemWidth / 2.0, 0.51);
                        ((icon.Y + (image.Bounds.Height / 2)) * scale).Should().BeApproximately(11 * scale, 0.51);
                    }

                    x += itemWidth + (control is ComboBox ? top : 0);
                }
            }

            await viewer.ViewTextAsync("plain.cs", "class Plain { }");
            window.UpdateLayout();
            row.Children.Where(c => c.IsVisible).Select(c => c.Name).Should().Equal(
                "showNonPrintChars", "encodingToolStripComboBox", "settingsButton");
            toolbar.Bounds.Width.Should().Be(191);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_show_the_current_encoding_when_the_toolbar_becomes_visible()
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 640, Height = 360, Content = viewer };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Border toolbar = viewer.FindControl<Border>("fileviewerToolbar")!;
            ComboBox encodings = viewer.FindControl<ComboBox>("encodingToolStripComboBox")!;

            toolbar.IsVisible.Should().BeFalse();
            encodings.SelectedItem.Should().BeNull();

            toolbar.IsVisible = true;

            encodings.SelectedItem.Should().Be(_module.FilesEncoding.EncodingName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Encoding_selector_should_use_the_shared_available_encodings_and_request_a_reload()
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 640, Height = 360, Content = viewer };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox encodings = viewer.FindControl<ComboBox>("encodingToolStripComboBox")!;
            Encoding initial = Encoding.UTF8;
            Encoding replacement = Encoding.Unicode;
            int reloadRequests = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => reloadRequests++;

            viewer.Encoding = initial;
            encodings.SelectedItem.Should().Be(initial.EncodingName);
            encodings.SelectedItem = replacement.EncodingName;

            viewer.Encoding.Should().Be(replacement);
            reloadRequests.Should().Be(1);

            viewer.FindControl<Border>("fileviewerToolbar")!.IsVisible = true;
            await CaptureModeIfRequestedAsync(viewer, "EncodingToolbar", window);

            File.WriteAllBytes(
                Path.Combine(_workingDirectory, "legacy.txt"),
                Encoding.Latin1.GetBytes("café!"));
            viewer.Encoding = Encoding.Latin1;
            await viewer.ViewFileAsync("legacy.txt");

            viewer.TextEditor.Text.Should().Be("café!");
            viewer.FilePreamble.Should().BeEmpty();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Added_file_line_patching_should_include_copied_files_and_respect_revision_and_path_state(
        [Values] bool copied,
        [Values(StagedStatus.WorkTree, StagedStatus.Index, StagedStatus.Unknown)] StagedStatus staged,
        [Values] bool exists)
    {
        const string fileName = "added-file.txt";
        if (exists)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, fileName), "added file contents\n");
        }

        GitItemStatus status = new(fileName)
        {
            IsNew = !copied,
            IsCopied = copied,
            IsTracked = true,
            Staged = staged,
        };
        FileStatusItem item = new(firstRev: null, secondRev: new GitRevision(ObjectId.Random()), status);
        FileViewer viewer = CreateViewer();

        await viewer.ViewTextAsync(fileName, "added file contents\n", item);

        viewer.SupportLinePatching.Should().Be(staged is StagedStatus.WorkTree or StagedStatus.Index || !exists);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Reset_selected_lines_should_decline_Escape_and_window_close_without_changing_the_file([Values] bool byEscape)
    {
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        Window owner = new();
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            const string fileName = "reset-selected-lines.txt";
            string path = Path.Combine(_workingDirectory, fileName);
            File.WriteAllText(path, "one\ntwo\nthree\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName }).Should().BeTrue();
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "reset selected lines".Quote() }).Should().BeTrue();
            ObjectId head = _module.GetCurrentCheckout();
            const string changed = "ONE\ntwo\nthree\n";
            File.WriteAllText(path, changed);
            FileStatusItem item = new(
                new GitRevision(ObjectId.IndexId) { ParentIds = [head] },
                new GitRevision(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] },
                new GitItemStatus(fileName) { IsTracked = true, IsChanged = true, Staged = StagedStatus.WorkTree });
            FileViewer viewer = CreateViewer();
            owner.Content = viewer;
            owner.Show();
            await viewer.ViewChangesAsync(item, CancellationToken.None);
            viewer.SupportLinePatching.Should().BeTrue();
            int selectedLine = viewer.GetText().IndexOf("+ONE", StringComparison.Ordinal);
            selectedLine.Should().BeGreaterThanOrEqualTo(0);
            viewer.TextEditor.Select(selectedLine, "+ONE".Length);
            int applied = 0;
            bool cancelButtonWasAbsent = false;
            viewer.PatchApplied += (_, _) => applied++;
            using UpstreamTaskDialogObserver opened = new(dialog =>
            {
                cancelButtonWasAbsent = !dialog.GetLogicalDescendants().OfType<Button>().Any(button => button.IsCancel);
                if (byEscape)
                {
                    dialog.RaiseEvent(new Avalonia.Input.KeyEventArgs
                    {
                        RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                        Key = Avalonia.Input.Key.Escape,
                        KeyModifiers = Avalonia.Input.KeyModifiers.None,
                    });
                }
                else
                {
                    dialog.Close();
                }
            });

            viewer.ResetNoncommittedSelectedLines();

            opened.Count.Should().Be(1);
            opened.Failure.Should().BeNull();
            cancelButtonWasAbsent.Should().BeTrue("AllowCancel makes Escape cancel rather than selecting No");
            applied.Should().Be(0);
            File.ReadAllText(path).Should().Be(changed);
            _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached" }).Should().BeEmpty();
        }
        finally
        {
            owner.Close();
            AppSettings.DiffDisplayAppearance.Value = originalAppearance;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Reset_selected_lines_should_keep_the_reviewed_selection([Values] bool changeFile)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        _module.SetSetting("core.autocrlf", "false");
        const string selectedName = "reviewed-reset.txt";
        const string otherName = "other-reset.txt";
        const string original = "one\ntwo\nthree\n";
        const string selectedChange = "one\nfirst pending\ntwo\nsecond pending\nthree\n";
        const string otherChange = "one\nother pending\ntwo\nthree\n";
        string selectedPath = Path.Combine(_workingDirectory, selectedName);
        string otherPath = Path.Combine(_workingDirectory, otherName);
        File.WriteAllText(selectedPath, original);
        File.WriteAllText(otherPath, original);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", selectedName, otherName }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "reset-base" }).Should().BeTrue();
        ObjectId head = _module.GetCurrentCheckout();
        File.WriteAllText(selectedPath, selectedChange);
        File.WriteAllText(otherPath, otherChange);

        using FileViewer viewer = CreateViewer();
        Window owner = new() { Content = viewer };
        IDisposable? waitForView = null;
        try
        {
            owner.Show();
            await viewer.ViewChangesAsync(CreateItem(selectedName), CancellationToken.None);
            viewer.SupportLinePatching.Should().BeTrue();
            SelectLine("+first pending");
            int applied = 0;
            viewer.PatchApplied += (_, _) => applied++;
            using (UpstreamTaskDialogObserver declined = new(dialog =>
            {
                dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Should().Contain(block => block.Text == "Are you sure you want to reset the changes in the hunk?");
                UpstreamTaskDialogObserver.Click(dialog, "No");
            }))
            {
                viewer.GetTestAccessor().ExecuteCommand(FileViewer.Command.ResetHunk).Should().BeTrue();
                declined.Failure.Should().BeNull();
                declined.Count.Should().Be(1);
                applied.Should().Be(0);
                File.ReadAllText(selectedPath).Should().Be(selectedChange);
            }

            bool changedPromptSelection = false;
            using UpstreamTaskDialogObserver dialogs = new(dialog =>
            {
                dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Should().Contain(block => block.Text == "Are you sure you want to reset the changes to the selected lines?");
                if (!changeFile)
                {
                    SelectLine("+second pending");
                    changedPromptSelection = true;
                    UpstreamTaskDialogObserver.Click(dialog, "Yes");
                    return;
                }

                Task changeView = viewer.ViewChangesAsync(CreateItem(otherName), CancellationToken.None);
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                waitForView = DispatcherTimer.Run(() =>
                {
                    if (changeView.IsCompletedSuccessfully)
                    {
                        SelectLine("+other pending");
                        changedPromptSelection = true;
                        UpstreamTaskDialogObserver.Click(dialog, "Yes");
                        return false;
                    }

                    if (changeView.IsCompleted || DateTime.UtcNow >= deadline)
                    {
                        dialog.Close();
                        return false;
                    }

                    return true;
                }, TimeSpan.FromMilliseconds(20));
            });
            MenuItem action = viewer.FindControl<MenuItem>("resetSelectedLinesToolStripMenuItem")!;
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            dialogs.Failure.Should().BeNull();
            dialogs.Count.Should().Be(1);
            changedPromptSelection.Should().BeTrue();
            File.ReadAllText(selectedPath).Should().Be(changeFile ? selectedChange : "one\ntwo\nsecond pending\nthree\n");
            File.ReadAllText(otherPath).Should().Be(otherChange);
            _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached" }).Should().BeEmpty();
            applied.Should().Be(changeFile ? 0 : 1);
        }
        finally
        {
            waitForView?.Dispose();
            owner.Close();
        }

        FileStatusItem CreateItem(string name) => new(
            new GitRevision(ObjectId.IndexId) { ParentIds = [head] },
            new GitRevision(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] },
            new GitItemStatus(name) { IsTracked = true, IsChanged = true, Staged = StagedStatus.WorkTree });

        void SelectLine(string line)
        {
            int start = viewer.GetText().IndexOf(line, StringComparison.Ordinal);
            start.Should().BeGreaterThanOrEqualTo(0);
            viewer.TextEditor.Select(start, line.Length);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task FileViewer_should_patch_the_historical_change_under_an_unselected_caret(bool reverse, bool contextLine)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        _module.SetSetting("core.autocrlf", "false");
        const string name = "caret-history.txt";
        const string original = "one\nkept\nlast\n";
        const string historical = "one\napply this\nkept\nother addition\nlast\n";
        string path = Path.Combine(_workingDirectory, name);
        File.WriteAllText(path, original);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", name }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "caret-base" }).Should().BeTrue();
        ObjectId first = _module.GetCurrentCheckout();
        File.WriteAllText(path, historical);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "caret-history" }).Should().BeTrue();
        ObjectId second = _module.GetCurrentCheckout();
        if (!reverse)
        {
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("switch") { "--quiet", "--detach", first.ToString() }).Should().BeTrue();
        }

        FileStatusItem item = new(new GitRevision(first), new GitRevision(second) { ParentIds = [first] },
            new GitItemStatus(name) { IsTracked = true, IsChanged = true, Staged = StagedStatus.None });
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 720, Height = 480, Content = viewer };
        int applied = 0;
        viewer.PatchApplied += (_, _) => applied++;
        string expected = contextLine ? original : reverse ? "one\nkept\nother addition\nlast\n" : "one\napply this\nkept\nlast\n";
        owner.Show();
        try
        {
            await viewer.ViewChangesAsync(item, CancellationToken.None);
            viewer.SupportLinePatching.Should().BeTrue();
            int offset = viewer.GetText().IndexOf(contextLine ? "\n kept" : "\n+apply this", StringComparison.Ordinal);
            offset.Should().BeGreaterThanOrEqualTo(0);
            TextView view = viewer.TextEditor.TextArea.TextView;
            owner.UpdateLayout();
            TextLocation location = viewer.TextEditor.Document.GetLocation(offset + 4);
            Point position = view.GetVisualPosition(new TextViewPosition(location.Line, location.Column), VisualYPosition.LineMiddle);
            Point hit = view.TranslatePoint(position - view.ScrollOffset, owner)!.Value;
            owner.MouseDown(hit, MouseButton.Left);
            owner.MouseUp(hit, MouseButton.Left);
            viewer.GetSelectionPosition().Should().Be(offset + 4);
            viewer.GetSelectionLength().Should().Be(0);

            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            MenuItem action = viewer.FindControl<MenuItem>(reverse
                ? "resetSelectedLinesToolStripMenuItem"
                : "stageSelectedLinesToolStripMenuItem")!;
            TopLevel popup = TopLevel.GetTopLevel(action)!;
            Point button = action.TranslatePoint(action.Bounds.Center - action.Bounds.Position, popup)!.Value;
            popup.MouseDown(button, MouseButton.Left);
            popup.MouseUp(button, MouseButton.Left);
            applied.Should().Be(contextLine ? 0 : 1);
        }
        finally
        {
            owner.Close();
        }

        using FileViewer reopened = CreateViewer();
        await reopened.ViewFileAsync(path);
        reopened.GetText().Replace("\r\n", "\n", StringComparison.Ordinal).Should().Be(expected);
        _module.GitExecutable.GetOutput(new GitArgumentBuilder("show") { $":{name}" })
            .Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Should().Be(expected.TrimEnd('\n'));
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Hunk_staging_should_wait_for_TextLoaded_while_the_view_is_being_reloaded()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        var (_, firstOnly, _, both) = CreateHunkChanges();
        FileStatusItem item = new(
            new GitRevision(ObjectId.IndexId) { ParentIds = [_module.GetCurrentCheckout()] },
            new GitRevision(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] },
            new GitItemStatus(HunkFileName) { IsTracked = true, IsChanged = true, Staged = StagedStatus.WorkTree });
        using FileViewer viewer = CreateViewer();
        viewer.LinePatchingBlocksUntilReload = true;
        int applied = 0;
        viewer.PatchApplied += (_, _) => applied++;
        await viewer.ViewChangesAsync(item, CancellationToken.None);
        viewer.TextEditor.Select(viewer.GetText().IndexOf("+first change", StringComparison.Ordinal), 0);
        viewer.StageSelectedLines(stage: true, hunk: true);
        applied.Should().Be(1);
        AssertHunkContents(firstOnly, both);

        int attempts = 0;
        viewer.TextChanged += (_, _) =>
        {
            int start = viewer.GetText().IndexOf("+second change", StringComparison.Ordinal);
            if (start >= 0)
            {
                attempts++;
                viewer.TextEditor.Select(start, 0);
                viewer.StageSelectedLines(stage: true, hunk: true);
            }
        };
        await viewer.ViewChangesAsync(item, CancellationToken.None);
        attempts.Should().BePositive();
        applied.Should().Be(1);
        AssertHunkContents(firstOnly, both);

        viewer.TextEditor.Select(viewer.GetText().IndexOf("+second change", StringComparison.Ordinal), 0);
        viewer.StageSelectedLines(stage: true, hunk: true);
        applied.Should().Be(2);
        AssertHunkContents(both, both);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Hunk_shortcuts_should_patch_only_the_hunk_at_the_caret([Values] bool staged, [Values] bool reset)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        AppSettings.SerializedHotkeys.Value = string.Empty;
        (string original, string firstOnly, string secondOnly, string both) = CreateHunkChanges();
        ObjectId head = _module.GetCurrentCheckout();
        if (staged)
        {
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", HunkFileName }).Should().BeTrue();
        }

        GitRevision index = new(ObjectId.IndexId) { ParentIds = [head] };
        FileStatusItem item = new(
            staged ? new GitRevision(head) : index,
            staged ? index : new GitRevision(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] },
            new GitItemStatus(HunkFileName) { IsTracked = true, IsChanged = true, Staged = staged ? StagedStatus.Index : StagedStatus.WorkTree });
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 720, Height = 480, Content = viewer };
        int applied = 0;
        viewer.PatchApplied += (_, _) => applied++;
        owner.Show();
        try
        {
            await viewer.ViewChangesAsync(item, CancellationToken.None);
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            viewer.ReloadHotkeys();
            MenuItem stage = viewer.FindControl<MenuItem>("stageHunkToolStripMenuItem")!;
            MenuItem unstage = viewer.FindControl<MenuItem>("unstageHunkToolStripMenuItem")!;
            MenuItem resetHunk = viewer.FindControl<MenuItem>("resetHunkToolStripMenuItem")!;
            stage.Header.Should().Be("Stage hunk");
            unstage.Header.Should().Be("Unstage hunk");
            resetHunk.Header.Should().Be("Reset hunk");
            stage.IsVisible.Should().Be(!staged);
            unstage.IsVisible.Should().Be(staged);
            resetHunk.IsVisible.Should().BeTrue();
            stage.InputGesture.Should().Be(new KeyGesture(Key.S, KeyModifiers.Shift));
            unstage.InputGesture.Should().Be(new KeyGesture(Key.U, KeyModifiers.Shift));
            resetHunk.InputGesture.Should().Be(new KeyGesture(Key.R, KeyModifiers.Shift));
            viewer.ProcessHotkey(WinFormsShims.Keys.Shift | (staged ? WinFormsShims.Keys.S : WinFormsShims.Keys.U)).Should().BeFalse();
            viewer.LinePatchingBlocksUntilReload = true;

            using UpstreamTaskDialogObserver dialogs = new(dialog =>
            {
                dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Should().Contain(block => block.Text == "Are you sure you want to reset the changes in the hunk?");
                UpstreamTaskDialogObserver.Click(dialog, "Yes");
            });
            viewer.TextEditor.Select(0, 0);
            owner.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Shift);
            dialogs.Count.Should().Be(0);
            applied.Should().Be(0);

            int first = viewer.GetText().IndexOf("+first change", StringComparison.Ordinal);
            int second = viewer.GetText().IndexOf("+second change", StringComparison.Ordinal);
            first.Should().BePositive();
            second.Should().BeGreaterThan(first);
            viewer.TextEditor.Select(first, second - first);
            viewer.GetSelectionPosition().Should().Be(first);
            viewer.GetCaretPosition().Should().Be(second);
            if (reset)
            {
                owner.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Shift);
            }
            else if (staged)
            {
                owner.PressKey(Key.U, PhysicalKey.U, RawInputModifiers.Shift);
            }
            else
            {
                owner.PressKey(Key.S, PhysicalKey.S, RawInputModifiers.Shift);
            }

            applied.Should().Be(1);
            ContextMenu menu = viewer.TextEditor.ContextMenu!;
            menu.Open(viewer.TextEditor);
            try
            {
                (staged ? unstage : stage).IsEnabled.Should().BeTrue();
                resetHunk.IsEnabled.Should().BeTrue();
            }
            finally
            {
                menu.Close();
            }

            viewer.ProcessHotkey(WinFormsShims.Keys.Shift | WinFormsShims.Keys.R).Should().BeTrue();
            dialogs.Failure.Should().BeNull();
            dialogs.Count.Should().Be(reset ? 1 : 0);
            applied.Should().Be(1);
            AssertHunkContents(staged ? firstOnly : reset ? original : secondOnly, reset ? firstOnly : both);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Hunk_menu_should_apply_or_revert_only_the_current_hunk_from_a_commit([Values] bool reverse)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        var (_, firstOnly, secondOnly, _) = CreateHunkChanges();
        ObjectId first = _module.GetCurrentCheckout();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "changes" }).Should().BeTrue();
        ObjectId second = _module.GetCurrentCheckout();
        if (!reverse)
        {
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("switch") { "--quiet", "--detach", first.ToString() }).Should().BeTrue();
        }

        FileStatusItem item = new(new GitRevision(first), new GitRevision(second) { ParentIds = [first] },
            new GitItemStatus(HunkFileName) { IsTracked = true, IsChanged = true, Staged = StagedStatus.None });
        using FileViewer viewer = CreateViewer();
        using InitializedTestForm owner = new() { Width = 720, Height = 480, Content = viewer };
        owner.Show();
        try
        {
            await viewer.ViewChangesAsync(item, CancellationToken.None);
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            int offset = viewer.GetText().IndexOf("+second change", StringComparison.Ordinal);
            offset.Should().BePositive();
            viewer.TextEditor.Select(offset, 0);
            owner.PressKey(Key.Apps, PhysicalKey.ContextMenu);
            MenuItem action = viewer.FindControl<MenuItem>(reverse ? "resetHunkToolStripMenuItem" : "stageHunkToolStripMenuItem")!;
            TopLevel popup = TopLevel.GetTopLevel(action)!;
            Point button = action.TranslatePoint(action.Bounds.Center - action.Bounds.Position, popup)!.Value;
            popup.MouseDown(button, MouseButton.Left);
            popup.MouseUp(button, MouseButton.Left);
            string expected = reverse ? firstOnly : secondOnly;
            AssertHunkContents(expected, expected);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task UnstageHunk_should_treat_a_new_file_as_one_hunk()
    {
        const string contents = "first\nmiddle\nlast\n";
        File.WriteAllText(Path.Combine(_workingDirectory, HunkFileName), contents);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", HunkFileName }).Should().BeTrue();
        FileStatusItem item = new(null, new GitRevision(ObjectId.IndexId),
            new GitItemStatus(HunkFileName) { IsTracked = true, IsNew = true, Staged = StagedStatus.Index });
        using FileViewer viewer = CreateViewer();
        await viewer.ViewChangesAsync(item, CancellationToken.None);
        viewer.GetText().ReplaceLineEndings("\n").Should().Be(contents);
        viewer.TextEditor.Select(6, 1);
        viewer.FindControl<MenuItem>("unstageHunkToolStripMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AssertHunkContents("", contents);
    }

    [AvaloniaTest]
    public async Task Hunk_and_line_commands_should_be_unavailable_in_a_combined_diff()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
        const string combined = "diff --cc merged.txt\nindex 1111111,2222222..3333333\n--- a/merged.txt\n+++ b/merged.txt\n@@@ -1,3 -1,3 +1,3 @@@\n  a\n- b\n +B\n++c\n";
        File.WriteAllText(Path.Combine(_workingDirectory, "merged.txt"), "a\nB\nc\n");
        FileStatusItem item = new(new GitRevision(ObjectId.CombinedDiffId), new GitRevision(ObjectId.Random()), new GitItemStatus("merged.txt"));
        using FileViewer viewer = CreateViewer();
        await viewer.ViewCombinedDiffAsync(item, combined, line: null, openWithDifftool: null);

        viewer.SupportLinePatching.Should().BeFalse();
        viewer.FindControl<MenuItem>("stageHunkToolStripMenuItem")!.IsVisible.Should().BeFalse();
        viewer.FindControl<MenuItem>("unstageHunkToolStripMenuItem")!.IsVisible.Should().BeFalse();
        viewer.FindControl<MenuItem>("resetHunkToolStripMenuItem")!.IsVisible.Should().BeFalse();
        FileViewer.TestAccessor accessor = viewer.GetTestAccessor();
        accessor.ExecuteCommand(FileViewer.Command.StageHunk).Should().BeFalse();
        accessor.ExecuteCommand(FileViewer.Command.UnstageHunk).Should().BeFalse();
        accessor.ExecuteCommand(FileViewer.Command.ResetHunk).Should().BeFalse();
        accessor.ExecuteCommand(FileViewer.Command.StageLines).Should().BeFalse();
        accessor.ExecuteCommand(FileViewer.Command.UnstageLines).Should().BeFalse();
        accessor.ExecuteCommand(FileViewer.Command.ResetLines).Should().BeFalse();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Selected_lines_should_stage_and_unstage_through_the_shared_patch_manager()
    {
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            string filePath = Path.Combine(_workingDirectory, "selected-lines.txt");
            File.WriteAllText(filePath, "one\ntwo\nthree\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "selected-lines.txt" }).Should().BeTrue();
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "selected lines".Quote() }).Should().BeTrue();
            ObjectId headId = _module.GetCurrentCheckout();
            File.WriteAllText(filePath, "ONE\ntwo\nTHREE\n");

            GitRevision indexRevision = new(ObjectId.IndexId) { ParentIds = [headId] };
            GitRevision workTreeRevision = new(ObjectId.WorkTreeId) { ParentIds = [ObjectId.IndexId] };
            FileStatusItem workTreeItem = new(
                indexRevision,
                workTreeRevision,
                new GitItemStatus("selected-lines.txt") { IsTracked = true, Staged = StagedStatus.WorkTree });
            FileViewer viewer = CreateViewer();
            int patchApplied = 0;
            viewer.PatchApplied += (_, _) => patchApplied++;

            await viewer.ViewChangesAsync(workTreeItem, CancellationToken.None);

            viewer.SupportLinePatching.Should().BeTrue();
            int selectedLine = viewer.GetText().IndexOf("+ONE", StringComparison.Ordinal);
            selectedLine.Should().BeGreaterThanOrEqualTo(0);
            viewer.TextEditor.Select(selectedLine, "+ONE".Length);
            viewer.StageSelectedLines(stage: true);

            string stagedDiff = _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached" });
            string workTreeDiff = _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff"));
            stagedDiff.Should().Contain("+ONE").And.NotContain("+THREE");
            workTreeDiff.Should().Contain("+THREE").And.NotContain("+ONE");
            patchApplied.Should().Be(1);

            FileStatusItem indexItem = new(
                new GitRevision(headId),
                new GitRevision(ObjectId.IndexId) { ParentIds = [headId] },
                new GitItemStatus("selected-lines.txt") { IsTracked = true, Staged = StagedStatus.Index });
            await viewer.ViewChangesAsync(indexItem, CancellationToken.None);
            int stagedLine = viewer.GetText().IndexOf("+ONE", StringComparison.Ordinal);
            viewer.TextEditor.Select(stagedLine, "+ONE".Length);
            viewer.StageSelectedLines(stage: false);

            _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached" }).Should().BeEmpty();
            _module.GitExecutable.GetOutput(new GitArgumentBuilder("diff")).Should().Contain("+ONE").And.Contain("+THREE");
            patchApplied.Should().Be(2);
        }
        finally
        {
            AppSettings.DiffDisplayAppearance.Value = originalAppearance;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Selected_line_patch_failures_should_remove_file_mode_warnings_only_on_Windows([Values] bool deferredOwnerActivation)
    {
        using AppSettingsTestScope settings = new();
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string originalExecutablePath = settingsAccessor.ApplicationExecutablePath;
        FormCommit? form = null;
        Dictionary<FieldInfo, object?> originalServices = typeof(GitExtensions.Shims.WinForms.ShimHost)
            .GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field => !field.IsInitOnly && !field.IsLiteral)
            .ToDictionary(field => field, field => field.GetValue(null));
        try
        {
            settingsAccessor.ApplicationExecutablePath = Path.Combine(AppContext.BaseDirectory, "GitExtensions.Avalonia.exe");
            ShimServices.Install(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
            GitExtensions.Shims.WinForms.ShimHost.OsShell = GitTestIsolation.DesktopShell;
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            _module.SetSetting("core.autocrlf", "false");
            _module.SetSetting("core.filemode", "false");
            const string fileName = "mode-warning.txt";
            string path = Path.Combine(_workingDirectory, fileName);
            File.WriteAllText(path, "one\ntwo\nthree\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName }).Should().BeTrue();
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("update-index") { "--chmod=+x", "--", fileName }).Should().BeTrue();
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
            File.WriteAllText(path, "ONE\ntwo\nthree\n");
            form = new FormCommit(_commands);
            form.Show();
            FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")
                ?? throw new AssertionException("The actual commit form did not create its diff viewer.");
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("+ONE", StringComparison.Ordinal) && unstaged.IsKeyboardFocusWithin);
            viewer.SupportLinePatching.Should().BeTrue();
            int selectedLine = viewer.GetText().IndexOf("+ONE", StringComparison.Ordinal);
            selectedLine.Should().BeGreaterThanOrEqualTo(0);
            viewer.TextEditor.Select(selectedLine, "+ONE".Length);

            File.WriteAllText(path, "different\ntwo\nthree\n");
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", fileName }).Should().BeTrue();
            _module.GitExecutable.RunCommand(new GitArgumentBuilder("update-index") { "--chmod=-x", "--", fileName }).Should().BeTrue();
            string? message = null;
            int dialogs = 0;
            Avalonia.Platform.IWindowImpl platform = form.PlatformImpl ?? throw new AssertionException("The commit form has no native window.");
            PropertyInfo activated = platform.GetType().GetProperty("Activated")
                ?? throw new AssertionException("The headless backend must expose its window activation callback.");
            Action activateOwner = activated.GetValue(platform) as Action
                ?? throw new AssertionException("The commit form must handle native activation.");
            bool activationQueued = false;
            using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
            {
                if (dialog.Classes.Contains("gitextensions-message-box"))
                {
                    dialogs++;
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            message = string.Join('\n', dialog.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text));
                            if (deferredOwnerActivation)
                            {
                                Button button = dialog.GetLogicalDescendants().OfType<Button>().Single();
                                button.Focus().Should().BeTrue();

                                // The desktop can deliver owner activation after the asynchronous Git status.
                                activated.SetValue(platform, (Action)(() => activationQueued = true));
                            }
                        }
                        finally
                        {
                            dialog.Close();
                        }
                    }, deferredOwnerActivation ? DispatcherPriority.Background : DispatcherPriority.Normal);
                }
            });
            viewer.StageSelectedLines(stage: true);

            dialogs.Should().Be(1);
            message.Should().NotBeNull().And.Contain("error:").And.Contain("patch does not apply").And.Contain("+ONE");
            if (OperatingSystem.IsWindows())
            {
                message.Should().NotContain("has type 100644, expected 100755");
            }
            else
            {
                message.Should().Contain("warning: mode-warning.txt has type 100644, expected 100755");
            }

            if (deferredOwnerActivation)
            {
                try
                {
                    await WaitUntilAsync(() => activationQueued && unstaged.IsEmpty && !staged.IsEmpty
                        && viewer.GetText().Contains("+different", StringComparison.Ordinal));
                    form.IsKeyboardFocusWithin.Should().BeFalse("owner activation can arrive after the status publication");
                }
                finally
                {
                    activated.SetValue(platform, activateOwner);
                }

                activateOwner();
            }

            await WaitUntilAsync(
                () => viewer.GetText().Contains("+different", StringComparison.Ordinal) && staged.IsKeyboardFocusWithin,
                () =>
                {
                    return $"Expected the rescanned diff. Active pane: {form.GetCurrentFilesList().Name}\n"
                        + $"Unstaged: {unstaged.GitItemStatuses.Count} files, keyboard focus={unstaged.IsKeyboardFocusWithin}\n"
                        + $"Staged: {staged.GitItemStatuses.Count} files, keyboard focus={staged.IsKeyboardFocusWithin}\n"
                        + $"Diff: {viewer.GetText()}";
                });
            form.GetCurrentFilesList().Should().BeSameAs(staged);
            staged.SelectedGitItem?.Name.Should().Be(fileName);
        }
        finally
        {
            try
            {
                if (form is not null)
                {
                    form.Close();
                    await form.WaitForClosePersistenceAsync();
                }
            }
            finally
            {
                foreach ((FieldInfo field, object? originalValue) in originalServices)
                {
                    field.SetValue(null, originalValue);
                }

                settingsAccessor.ApplicationExecutablePath = originalExecutablePath;
                AppSettings.DiffDisplayAppearance.Value = originalAppearance;
            }
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_expose_portable_contract_and_navigate_change_blocks()
    {
        FileViewer viewer = new();
        FileViewerInternal internalViewer = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;
        IFileViewer contract = internalViewer;
        viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,4 +1,4 @@\n-old\n+new\n context\n@@ -8,2 +8,2 @@\n-before\n+after\n");

        contract.GetText().Should().Contain("+after");
        internalViewer.GoToFirstChange(contextLines: 3);
        int firstBlock = viewer.TextEditor.TextArea.Caret.Line;
        internalViewer.GoToNextChange(contextLines: 3);

        firstBlock.Should().Be(5);
        viewer.TextEditor.TextArea.Caret.Line.Should().Be(9);
        internalViewer.GoToPreviousChange(contextLines: 3);
        viewer.TextEditor.TextArea.Caret.Line.Should().Be(5);
        contract.TotalNumberOfLines.Should().BeGreaterThan(9);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_should_keep_file_open_and_explicit_patch_navigation_distinct(bool explicitPatch)
    {
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = CreateViewer();
        Window owner = new() { Width = 450, Height = 260, Content = viewer };
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            owner.Show();
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            const string fileName = "review.patch";
            string context = string.Concat(Enumerable.Range(1, 35).Select(line => $" context {line}\n"));
            string patch = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,36 +1,36 @@\n"
                + context + "-before\n+after\n";
            File.WriteAllText(Path.Combine(_workingDirectory, fileName), patch);
            if (explicitPatch)
            {
                await viewer.ViewFixedPatchAsync(fileName, patch);
            }
            else
            {
                await viewer.ViewFileAsync(fileName);
            }

            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            viewer.GetText().Should().Contain("+after");
            viewer.SupportLinePatching.Should().Be(explicitPatch);
            viewer.FindControl<MenuItem>("resetSelectedLinesToolStripMenuItem")!.IsVisible.Should().Be(explicitPatch);

            TextView textView = viewer.TextEditor.TextArea.TextView;
            if (explicitPatch)
            {
                viewer.TextEditor.TextArea.Caret.Line.Should().BeGreaterThan(1);
                textView.ScrollOffset.Y.Should().BeGreaterThan(0);
            }
            else
            {
                viewer.TextEditor.TextArea.Caret.Line.Should().Be(1);
                textView.ScrollOffset.Y.Should().Be(0);
            }
        }
        finally
        {
            AppSettings.DiffDisplayAppearance.Value = originalAppearance;
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_scroll_to_a_first_change_below_the_measured_viewport()
    {
        FileViewer viewer = new();
        Window owner = new() { Width = 337, Height = 260, Content = viewer };
        try
        {
            owner.Show();
            Dispatcher.UIThread.RunJobs();
            string context = string.Concat(Enumerable.Range(1, 35).Select(line => $" context {line}\n"));
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,36 +1,36 @@\n"
                + context + "-before\n+after\n");
            Dispatcher.UIThread.RunJobs();

            viewer.TextEditor.TextArea.TextView.ScrollOffset.Y.Should().BeGreaterThan(0,
                "a first change below the viewport must still be brought into view");
            viewer.TextEditor.Options.AllowScrollBelowDocument.Should().BeTrue(
                "long files retain the source editor's below-document scroll travel");
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FileViewer_should_keep_document_lines_at_the_end_of_scroll_travel(bool foldToFit)
    {
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 480, Height = 260, Content = viewer };
        try
        {
            window.Show();
            viewer.ViewPatch("diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,102 +1,102 @@\n"
                + string.Concat(Enumerable.Range(1, 100).Select(line => $" context {line}\n")) + "-before\n+after\n");
            TextEditor editor = viewer.TextEditor;
            TextView textView = editor.TextArea.TextView;
            FoldingManager folds = FoldingManager.Install(editor.TextArea);
            int lastFoldedLine = foldToFit ? editor.Document.LineCount - 4 : 50;
            folds.CreateFolding(editor.Document.GetLineByNumber(6).Offset, editor.Document.GetLineByNumber(lastFoldedLine).EndOffset)
                .IsFolded = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ScrollViewer scrollViewer = textView.FindAncestorOfType<ScrollViewer>()!;
            double page = scrollViewer.Viewport.Height;
            double row = textView.DefaultLineHeight;
            int visibleLineCount = 1 + (int)(page / row);
            int unfoldedLines = editor.Document.LineCount - (lastFoldedLine - 6);
            textView.DocumentHeight.Should().BeApproximately(unfoldedLines * row, 0.01);
            double maximum = ((unfoldedLines + (visibleLineCount * 2 / 3)) * row) + 1 - page;
            scrollViewer.ScrollBarMaximum.Y.Should().BeApproximately(maximum, 0.01);

            Point wheelPoint = textView.TranslatePoint(new Point(40, 40), window)!.Value;
            window.MouseWheel(wheelPoint, new Vector(0, -1000));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            textView.ScrollOffset.Y.Should().BeApproximately(scrollViewer.ScrollBarMaximum.Y, 0.01);
            double visibleDocumentHeight = textView.DocumentHeight - textView.ScrollOffset.Y;
            visibleDocumentHeight.Should().BeGreaterThan(textView.DefaultLineHeight * 3);
            visibleDocumentHeight.Should().BeLessThan(scrollViewer.Viewport.Height / 2);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FileViewer_blame_avatar_gutter_should_keep_the_raw_window_color_beside_the_editor(bool dark)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = true;
        using FileViewer viewer = CreateViewer();
        Window window = new()
        {
            Width = 480,
            Height = 260,
            Content = viewer,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", "first\nsecond");
            viewer.TextEditor.Background = new SolidColorBrush(Colors.Purple);
            viewer.SetGitBlameGutter(
            [
                new GitBlameEntry { AgeBucketColor = System.Drawing.Color.Green },
                new GitBlameEntry { AgeBucketColor = System.Drawing.Color.Green },
            ]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            viewer.TextEditor.TextArea.TextView.VisualLinesValid.Should().BeTrue();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            BlameAuthorMargin margin = viewer.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
            margin.Bounds.Width.Should().Be(margin.LineHeight + 4 + 2);
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                margin.Render(context);
            }

            Color rawWindow = AvaloniaThemeResources.ToMediaColor(
                AvaloniaThemeResources.ResolveNativeSystemColor(dark, System.Drawing.KnownColor.Window));
            drawing.Children.OfType<GeometryDrawing>().Should().Contain(item =>
                item.Geometry != null && item.Geometry.Bounds.Size == margin.Bounds.Size &&
                item.Brush is ISolidColorBrush && ((ISolidColorBrush)item.Brush).Color == rawWindow);
            viewer.TextEditor.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.Purple);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_blame_avatar_gutter_should_keep_its_width_on_pointer_drag()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.BlameShowAuthorAvatar.Value = true;
        using FileViewer viewer = CreateViewer();
        Window window = new() { Width = 480, Height = 260, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("sample.txt", "first\nsecond");
            GitBlameEntry[] entries =
            [
                new() { AgeBucketColor = System.Drawing.Color.Green },
                new() { AgeBucketColor = System.Drawing.Color.Green },
            ];
            viewer.SetGitBlameGutter(entries);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            BlameAuthorMargin margin = viewer.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Single();
            double width = margin.Bounds.Width;
            width.Should().BeGreaterThan(5);
            Point start = margin.TranslatePoint(new Point(width - 2, 7), window)!.Value;
            Point end = start + new Vector(38, 0);

            window.MouseMove(start, RawInputModifiers.None);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            margin.Bounds.Width.Should().Be(width);
            viewer.ClearBlameGutter();
            margin.IsVisible.Should().BeFalse();
            viewer.SetGitBlameGutter(entries);
            viewer.TextEditor.TextArea.LeftMargins.OfType<BlameAuthorMargin>().Should().ContainSingle()
                .Which.Should().BeSameAs(margin);
            margin.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewerInternal_should_restore_the_first_visible_line_when_the_caret_is_outside_the_view()
    {
        using FileViewerInternal viewer = new();
        Window window = new() { Width = 480, Height = 250, Content = viewer };
        try
        {
            window.Show();
            string text = string.Join('\n', Enumerable.Range(1, 90).Select(line => $"line {line:00}"));
            viewer.Editor.ShowLineNumbers = true;
            viewer.SetText(text, openWithDifftool: null, ViewMode.Text, useGitColoring: false, contentIdentification: "same.txt");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            viewer.Editor.TextArea.Caret.Position = new TextViewPosition(11, 3);
            TextView textView = viewer.Editor.TextArea.TextView;
            ScrollViewer scrollViewer = viewer.Editor.TextArea.FindAncestorOfType<ScrollViewer>()!;
            scrollViewer.Offset = new Vector(0, textView.GetVisualTopByDocumentLine(37) + 1);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            viewer.GetLineFromVisualPosY(0).Should().Be(36);

            string refreshed = text.Replace("line 50", "line fifty", StringComparison.Ordinal);
            bool restored = viewer.SetText(
                refreshed, openWithDifftool: null, ViewMode.Text, useGitColoring: false, contentIdentification: "same.txt");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            restored.Should().BeTrue();
            viewer.Editor.TextArea.Caret.Line.Should().Be(11);
            viewer.Editor.TextArea.Caret.Column.Should().Be(3);
            viewer.GetLineFromVisualPosY(0).Should().Be(
                36,
                "the scroll position {0:R} must reach the document line starting at {1:R} and the first arranged line is {2}",
                textView.ScrollOffset.Y,
                textView.GetVisualTopByDocumentLine(37),
                textView.VisualLines[0].FirstDocumentLine.LineNumber);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewerInternal_should_restore_the_caret_for_the_same_content_identity()
    {
        FileViewerInternal viewer = new();
        string first = string.Join('\n', Enumerable.Range(1, 60).Select(line => $"line {line}"));
        string refreshed = first.Replace("line 40", "line forty", StringComparison.Ordinal);

        viewer.SetText(first, openWithDifftool: null, ViewMode.Text, useGitColoring: false, contentIdentification: "same.txt");
        viewer.Editor.TextArea.Caret.Position = new TextViewPosition(40, 3);

        bool restored = viewer.SetText(refreshed, openWithDifftool: null, ViewMode.Text, useGitColoring: false, contentIdentification: "same.txt");

        restored.Should().BeTrue();
        viewer.Editor.TextArea.Caret.Line.Should().Be(40);
        viewer.Editor.TextArea.Caret.Column.Should().Be(3);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task Ordinary_content_should_restore_the_preferred_ruler_after_difftastic(bool sideBySide, bool patch)
    {
        using AppSettingsTestScope settings = new();
        int originalRuler = AppSettings.DiffVerticalRulerPosition;
        string? originalWidth = Environment.GetEnvironmentVariable("DFT_WIDTH");
        Window? window = null;
        try
        {
            AppSettings.DiffVerticalRulerPosition.Value = 88;
            Environment.SetEnvironmentVariable("DFT_WIDTH", "80");
            FileViewer viewer = CreateViewer();
            window = new Window { Width = 700, Height = 400, Content = viewer };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await WaitUntilAsync(() => viewer.VRulerPosition == 88);
            string text = "sample.cs --- Text\n" + (sideBySide ? "1 before".PadRight(40) + "1 after" : "1 before") + "\n";
            await viewer.ViewDifftasticAsync("sample.cs", text);
            viewer.VRulerPosition.Should().Be(sideBySide ? 38 : 0);
            viewer.TextEditor.Options.ShowColumnRulers.Should().Be(sideBySide);

            if (patch)
            {
                viewer.ViewPatch("diff --git a/sample.cs b/sample.cs\n--- a/sample.cs\n+++ b/sample.cs\n@@ -1 +1 @@\n-before\n+after\n");
            }
            else
            {
                await viewer.ViewTextAsync("plain.cs", "ordinary text", CancellationToken.None);
            }

            viewer.VRulerPosition.Should().Be(88);
            viewer.TextEditor.Options.ShowColumnRulers.Should().BeTrue();
            await viewer.ViewDifftasticAsync("sample.cs", text);
            viewer.VRulerPosition.Should().Be(sideBySide ? 38 : 0);
        }
        finally
        {
            window?.Close();
            AppSettings.DiffVerticalRulerPosition.Value = originalRuler;
            Environment.SetEnvironmentVariable("DFT_WIDTH", originalWidth);
        }
    }

    private FileViewer CreateViewerWithPendingImage(
        TaskCompletionSource<CancellationToken> imageRead, Task<MemoryStream?> stream, out FileStatusItem item)
    {
        ObjectId blob = ObjectId.Random();
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.GetFileStreamAsync(blob.ToString(), Arg.Any<CancellationToken>())
            .Returns(stream)
            .AndDoes(call => imageRead.SetResult(call.ArgAt<CancellationToken>(1)));
        module.GetFileText(blob, Arg.Any<Encoding>(), stripAnsiEscapeCodes: true).Returns("\0image bytes");
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(new GitUICommands(_serviceContainer, module));
        item = new FileStatusItem(null, new GitRevision(ObjectId.Random()), new GitItemStatus("sample.ico") { TreeId = blob });
        return new FileViewer { UICommandsSource = source };
    }

    private (string Original, string FirstOnly, string SecondOnly, string Both) CreateHunkChanges()
    {
        const string first = "first change\n";
        const string second = "second change\nextra line\n";
        string original = string.Concat(Enumerable.Range(1, 20).Select(i => $"line{i}\n"));
        string firstOnly = original.Replace("line2\n", first, StringComparison.Ordinal);
        string secondOnly = original.Replace("line18\n", second, StringComparison.Ordinal);
        string both = firstOnly.Replace("line18\n", second, StringComparison.Ordinal);
        string path = Path.Combine(_workingDirectory, HunkFileName);
        File.WriteAllText(path, original);
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", HunkFileName }).Should().BeTrue();
        _module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "base" }).Should().BeTrue();
        File.WriteAllText(path, both);
        return (original, firstOnly, secondOnly, both);
    }

    private void AssertHunkContents(string staged, string workingTree)
    {
        _module.GitExecutable.GetOutput(new GitArgumentBuilder("show") { $":{HunkFileName}" })
            .ReplaceLineEndings("\n").TrimEnd('\n').Should().Be(staged.TrimEnd('\n'));
        File.ReadAllText(Path.Combine(_workingDirectory, HunkFileName)).ReplaceLineEndings("\n").Should().Be(workingTree);
    }

    private FileViewer CreateViewer()
        => new() { UICommandsSource = _source };

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? timeoutReason = null)
    {
        DateTime timeout = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= timeout)
            {
                throw new TimeoutException(timeoutReason?.Invoke() ?? "The FileViewer operation did not complete.");
            }

            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    private static async Task CaptureModeIfRequestedAsync(FileViewer viewer, string mode, Window? owner = null)
    {
        if (Environment.GetEnvironmentVariable("GITEXT_CAPTURE_FILE_VIEWER_MODES") != "1")
        {
            return;
        }

        string outputDirectory = Path.Combine(GetRepositoryRoot(), "eng", "avalonia", "parity-shots", "FileViewerModes");
        Directory.CreateDirectory(outputDirectory);
        Window window = owner ?? new Window
        {
            Width = 640,
            Height = 360,
            Content = viewer,
        };
        if (owner is null)
        {
            window.Show();
        }

        try
        {
            foreach ((string themeName, ThemeVariant theme) in new[]
                     {
                         ("Light", ThemeVariant.Light),
                         ("Dark", ThemeVariant.Dark),
                     })
            {
                foreach ((string scaleName, double scale) in new[]
                         {
                             ("100", 1d),
                             ("200", 2d),
                         })
                {
                    window.RequestedThemeVariant = theme;
                    window.SetRenderScaling(scale);
                    Dispatcher.UIThread.RunJobs();
                    using WriteableBitmap? frame = window.CaptureRenderedFrame();
                    frame.Should().NotBeNull();
                    using FileStream stream = File.Create(Path.Combine(outputDirectory, $"{mode}-{themeName}-{scaleName}.png"));
                    frame!.Save(stream, PngBitmapEncoderOptions.Default);
                }
            }
        }
        finally
        {
            if (owner is null)
            {
                window.Close();
            }
        }

        await Task.CompletedTask;
    }

    private static string GetRepositoryRoot()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
