using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.Compat;
using GitUI.Theming;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FormEditorTests
{
    private GitUICommands _commands = null!;
    private ServiceContainer _serviceContainer = null!;
    private StubMessageBoxHost _stubMessageBoxHost = null!;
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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.FormEditor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        _commands = new GitUICommands(_serviceContainer, module);

        _stubMessageBoxHost = new StubMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = _stubMessageBoxHost;
    }

    [TearDown]
    public void TearDown()
    {
        WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost { Result = WinFormsShims.DialogResult.OK };
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public async Task GitIgnore_keyboard_input_should_activate_the_patterns_link_and_save_the_reopened_rules()
    {
        using AppSettingsTestScope settings = new();
        string path = Path.Combine(_workingDirectory, ".gitignore");
        File.WriteAllText(path, "# original ignore");
        WinFormsShims.IOsShell previous = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        using InitializedTestForm owner = new();
        owner.Show();
        try
        {
            using (FormGitIgnore form = new(_commands, localExclude: false))
            {
                form.Show(owner);
                DialogTestSupport.GitIgnoreAccessor controls = form.GetTestAccessor();
                await WaitUntilAsync(() => controls.Save.IsEnabled);
                HyperlinkButton generator = form.FindControl<HyperlinkButton>("lnkGitIgnoreGenerate")!;
                HyperlinkButton patterns = form.FindControl<HyperlinkButton>("lnkGitIgnorePatterns")!;
                generator.Focus().Should().BeTrue();
                form.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                patterns.IsFocused.Should().BeTrue();
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                shell.Received(1).TryLaunch("https://github.com/github/gitignore", WinFormsShims.OsShellLaunchKind.OpenUri);

                form.ClickControl(controls.Editor.TextEditor.TextArea);
                form.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Control);
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                form.KeyTextInput("*.parity-test");
                controls.Editor.GetText().Should().Contain("*.parity-test");

                controls.Cancel.Focus().Should().BeTrue();
                form.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                controls.Save.IsFocused.Should().BeTrue($"the footer focus should move from Cancel to Save. Current focus: {form.FocusManager?.GetFocusedElement()}");
                form.PressKey(Key.Enter, PhysicalKey.Enter);
                await WaitUntilAsync(() => !form.IsVisible);
            }

            File.ReadAllText(path).Should().Contain("# original ignore").And.Contain("*.parity-test");
            _commands.Module.GitExecutable.RunCommand("check-ignore --quiet candidate.parity-test").Should().BeTrue();
            using FormGitIgnore reopened = new(_commands, localExclude: false);
            reopened.Show(owner);
            try
            {
                DialogTestSupport.GitIgnoreAccessor controls = reopened.GetTestAccessor();
                await WaitUntilAsync(() => controls.Editor.GetText().Contains("*.parity-test", StringComparison.Ordinal));
                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !reopened.IsVisible);
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            owner.Close();
            WinFormsShims.ShimHost.OsShell = previous;
        }
    }

    [AvaloniaTest]
    [TestCase("utf-8", false)]
    [TestCase("utf-8", true)]
    [TestCase("utf-16", true)]
    [TestCase("utf-16BE", true)]
    public async Task Editor_input_should_save_and_reopen_the_original_bom_and_line_format(string format, bool bom)
    {
        Encoding encoding = format == "utf-8" ? new UTF8Encoding(bom) : Encoding.GetEncoding(format);
        if (encoding.CodePage != Encoding.UTF8.CodePage)
        {
            _commands.Module.SetSetting(SettingKeyString.FilesEncoding, encoding.WebName);
        }

        _commands.Module.FilesEncoding.CodePage.Should().Be(encoding.CodePage);
        string filePath = Path.Combine(_workingDirectory, "format-fixture.txt");
        const string initial = "first line\r\nsecond line\r\n";
        const string addition = "café";
        File.WriteAllBytes(filePath, [.. encoding.GetPreamble(), .. encoding.GetBytes(initial)]);

        using (FormEditor form = new(_commands, filePath, showWarning: false, lineNumber: 2))
        {
            form.Show();
            try
            {
                WorkflowViewTestSupport.EditorAccessor controls = form.GetEditorTestAccessor();
                await WaitUntilAsync(() => controls.FileViewer.GetText() == initial);
                controls.FileViewer.CurrentFileLine.Should().Be(2);
                form.UpdateLayout();
                form.ClickControl(controls.FileViewer.TextEditor.TextArea);
                form.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Control);
                form.KeyTextInput(addition);
                controls.HasChanges.Should().BeTrue();
                form.PressKey(Key.S, PhysicalKey.S, RawInputModifiers.Control);
                controls.HasChanges.Should().BeFalse();
                File.ReadAllBytes(filePath).Should().Equal([.. encoding.GetPreamble(), .. encoding.GetBytes(initial + addition)]);
                form.PressKey(Key.Escape, PhysicalKey.Escape);
                form.IsVisible.Should().BeFalse();
            }
            finally
            {
                form.Close();
            }
        }

        using FormEditor reopened = new(_commands, filePath, showWarning: false, lineNumber: 2);
        reopened.Show();
        try
        {
            WorkflowViewTestSupport.EditorAccessor controls = reopened.GetEditorTestAccessor();
            await WaitUntilAsync(() => controls.FileViewer.GetText() == initial + addition);
            controls.FileViewer.CurrentFileLine.Should().Be(2);
            controls.FileViewer.FilePreamble.Should().Equal(encoding.GetPreamble());
            controls.IsSaveEnabled.Should().BeFalse();
        }
        finally
        {
            reopened.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormEditor_should_resolve_an_absolute_file_without_a_working_directory()
    {
        string path = Path.Combine(_workingDirectory, "outside repository.txt");
        File.WriteAllText(path, "editor preview");
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), string.Empty);
        GitUICommands commands = new(_serviceContainer, module);
        string.IsNullOrEmpty(module.WorkingDir).Should().BeTrue();
        using FormEditor form = new(commands, path, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        await WaitUntilAsync(() => accessor.FileViewer.GetText() == "editor preview");
        accessor.FileViewer.TextEditor.Text = "saved";
        form.GetTestAccessor().SaveChanges();
        File.ReadAllText(path).Should().Be("saved");
    }

    [AvaloniaTest]
    public async Task FormEditor_should_load_the_requested_line_track_changes_and_preserve_the_file_preamble()
    {
        UTF8Encoding encoding = new(encoderShouldEmitUTF8Identifier: true);
        string filePath = Path.Combine(_workingDirectory, "message.txt");
        const string initialText = "first line\nsecond line\nthird line\n";
        File.WriteAllBytes(filePath, [.. encoding.GetPreamble(), .. encoding.GetBytes(initialText)]);

        using FormEditor form = new(_commands, filePath, showWarning: false, lineNumber: 2);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        await WaitUntilAsync(() => accessor.FileViewer.GetText() == initialText);

        form.Text.Should().Be(filePath);
        accessor.FileViewer.CurrentFileLine.Should().Be(2);
        accessor.HasChanges.Should().BeFalse();
        accessor.IsSaveEnabled.Should().BeFalse();

        accessor.FileViewer.TextEditor.Text += "edited";

        accessor.HasChanges.Should().BeTrue();
        accessor.IsSaveEnabled.Should().BeTrue();
        form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.S).Should().BeTrue();

        accessor.HasChanges.Should().BeFalse();
        accessor.IsSaveEnabled.Should().BeFalse();
        File.ReadAllBytes(filePath).Should().Equal([.. encoding.GetPreamble(), .. encoding.GetBytes(initialText + "edited")]);
    }

    [AvaloniaTest]
    [TestCase(".txt")]
    [TestCase(" %25.txt ")]
    public async Task FormEditor_should_save_the_repository_relative_file_it_opened(string suffix)
    {
        if (OperatingSystem.IsWindows() && suffix.EndsWith(' '))
        {
            Assert.Ignore("Windows does not preserve trailing spaces in ordinary file paths.");
        }

        string relativePath = $"message-{Guid.NewGuid():N}{suffix}";
        string filePath = Path.Combine(_workingDirectory, relativePath);
        File.WriteAllText(filePath, "original", _commands.Module.FilesEncoding);

        using FormEditor form = new(_commands, relativePath, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        await WaitUntilAsync(() => accessor.FileViewer.GetText() == "original");

        string processRelativePath = Path.GetFullPath(relativePath);
        try
        {
            accessor.FileViewer.TextEditor.Text = "edited";
            form.ProcessHotkey(WinFormsShims.Keys.Control | WinFormsShims.Keys.S).Should().BeTrue();

            File.ReadAllText(filePath, _commands.Module.FilesEncoding).Should().Be("edited");
            File.Exists(processRelativePath).Should().BeFalse();
            accessor.HasChanges.Should().BeFalse();
        }
        finally
        {
            File.Delete(processRelativePath);
        }
    }

    [AvaloniaTest]
    public async Task FormEditor_should_save_and_close_from_the_focused_editor()
    {
        string filePath = Path.Combine(_workingDirectory, "keyboard.txt");
        File.WriteAllText(filePath, "initial text", _commands.Module.FilesEncoding);
        using FormEditor form = new(_commands, filePath, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        try
        {
            form.Show();
            await WaitUntilAsync(() => accessor.FileViewer.GetText() == "initial text");
            AvaloniaEdit.TextEditor editor = accessor.FileViewer.TextEditor;
            editor.TextArea.Focus().Should().BeTrue();
            editor.Text += " edited";
            form.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
            form.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
            File.ReadAllText(filePath, _commands.Module.FilesEncoding).Should().Be("initial text edited");

            editor.Select(0, 4);
            editor.SelectionLength.Should().Be(4);
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            form.IsVisible.Should().BeFalse();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            if (form.IsVisible)
            {
                _stubMessageBoxHost.Result = WinFormsShims.DialogResult.No;
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormEditor_save_shortcut_should_preserve_the_disk_file_until_an_actual_file_is_edited(bool deferred, bool typeBeforeLoad)
    {
        string filePath = Path.Combine(_workingDirectory, "untouched.txt");
        byte[] expected = new byte[deferred ? (5 * 1024 * 1024) + 1 : 12];
        Array.Fill(expected, (byte)'x');
        File.WriteAllBytes(filePath, expected);

        using FormEditor form = new(_commands, filePath, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        form.Show();
        Control focus = accessor.FileViewer.TextEditor.TextArea;
        if (deferred)
        {
            Control preview = accessor.FileViewer.FindControl<Control>("_NO_TRANSLATE_lblShowPreview")!;
            await WaitUntilAsync(() => preview.IsEffectivelyVisible);
            focus = preview;
            accessor.FileViewer.GetText().Should().BeEmpty();
        }
        else
        {
            await WaitUntilAsync(() => accessor.FileViewer.GetText() == "xxxxxxxxxxxx");
            expected = "external file content"u8.ToArray();
            File.WriteAllBytes(filePath, expected);
        }

        accessor.HasChanges.Should().BeFalse();
        accessor.IsSaveEnabled.Should().BeFalse();
        focus.Focus().Should().BeTrue();
        if (typeBeforeLoad)
        {
            accessor.FileViewer.TextEditor.TextArea.Focus().Should().BeTrue();
            form.KeyTextInput("typed while loading");
        }

        form.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
        form.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);

        new FileInfo(filePath).Length.Should().Be(expected.Length);
        File.ReadAllBytes(filePath).AsSpan().SequenceEqual(expected).Should().BeTrue();
        accessor.HasChanges.Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task FormEditor_escape_should_run_the_close_prompt_before_editor_selection_input()
    {
        string filePath = Path.Combine(_workingDirectory, "unsaved.txt");
        File.WriteAllText(filePath, "initial text", _commands.Module.FilesEncoding);
        using FormEditor form = new(_commands, filePath, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        try
        {
            form.Show();
            await WaitUntilAsync(() => accessor.FileViewer.GetText() == "initial text");
            AvaloniaEdit.TextEditor editor = accessor.FileViewer.TextEditor;
            editor.TextArea.Focus().Should().BeTrue();
            editor.Text += " edited";
            editor.Select(0, 4);
            _stubMessageBoxHost.Result = WinFormsShims.DialogResult.Cancel;
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            form.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            _stubMessageBoxHost.Messages.Should().ContainSingle();
            form.IsVisible.Should().BeTrue();
            editor.SelectionLength.Should().Be(4);

            _stubMessageBoxHost.Result = WinFormsShims.DialogResult.No;
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            _stubMessageBoxHost.Messages.Should().HaveCount(2);
            form.IsVisible.Should().BeFalse();
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
            File.ReadAllText(filePath, _commands.Module.FilesEncoding).Should().Be("initial text");
        }
        finally
        {
            if (form.IsVisible)
            {
                _stubMessageBoxHost.Result = WinFormsShims.DialogResult.No;
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(1d, 22, 3, false)]
    [TestCase(1.5d, 33, 8, true)]
    public void FormEditor_should_preserve_the_label_bitmap_and_the_native_save_slot(double scale, int slot, int top, bool dark)
    {
        using DialogThemeProbe palette = new();
        AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
        AvaloniaThemeSettings.ApplyAppSettings();
        using FormEditor form = new(_commands, fileName: null, showWarning: true);
        form.Show();
        try
        {
            form.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Border panel = form.FindControl<Border>("panelMessage")!;
            System.Drawing.Color background = System.Drawing.Color.FromArgb(230, 99, 99).AdaptBackColor();
            panel.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.Should()
                .Be(AvaloniaThemeResources.ToMediaColor(background));

            NativeToolStrip strip = form.FindControl<NativeToolStrip>("toolStrip1")!;
            strip.GripVisible.Should().BeTrue();
            IconButton save = form.FindControl<IconButton>("toolStripSaveButton")!;
            save.IsEnabled.Should().BeFalse();
            save.Bounds.Size.Should().Be(new Size(23, 22));
            save.TranslatePoint(default, form)!.Value.X.Should().Be(9);

            NativeLabelImage label = form.FindControl<NativeLabelImage>("label1")!;
            label.Bounds.Size.Should().Be(new Size(22, 22));
            Bitmap original = GitUI.Properties.Images.Warning;
            label.Source.Should().BeSameAs(original);
            using RenderTargetBitmap frame = new(new PixelSize(slot, slot), new Vector(96 * scale, 96 * scale));
            frame.Render(label);
            using WriteableBitmap copy = new(frame.PixelSize, frame.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using ILockedFramebuffer pixels = copy.Lock();
            frame.CopyPixels(pixels);
            using WriteableBitmap bitmap = new(original.PixelSize, original.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using ILockedFramebuffer source = bitmap.Lock();
            original.CopyPixels(source);
            for (int y = 0; y < slot; y++)
            {
                for (int x = 0; x < slot; x++)
                {
                    int expected = x >= 2 && x < 18 && y >= top && y < top + 16
                        ? Marshal.ReadInt32(source.Address, ((y - top) * source.RowBytes) + ((x - 2) * 4))
                        : 0;
                    Marshal.ReadInt32(pixels.Address, (y * pixels.RowBytes) + (x * 4)).Should().Be(expected, $"label pixel ({x}, {y})");
                }
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormEditor_should_retain_warning_read_only_and_close_confirmation_behavior()
    {
        string filePath = Path.Combine(_workingDirectory, "protected.txt");
        File.WriteAllText(filePath, "protected content", _commands.Module.FilesEncoding);
        using FormEditor form = new(_commands, filePath, showWarning: true, readOnly: true);
        WorkflowViewTestSupport.EditorAccessor accessor = form.GetEditorTestAccessor();
        await WaitUntilAsync(() => accessor.FileViewer.GetText() == "protected content");

        accessor.IsWarningVisible.Should().BeTrue();
        accessor.FileViewer.IsReadOnly.Should().BeTrue();

        accessor.FileViewer.IsReadOnly = false;
        accessor.FileViewer.TextEditor.Text += " edited";
        _stubMessageBoxHost.Result = WinFormsShims.DialogResult.Cancel;

        accessor.ConfirmClose().Should().BeFalse();
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);

        _stubMessageBoxHost.Result = WinFormsShims.DialogResult.No;

        accessor.ConfirmClose().Should().BeTrue();
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
        File.ReadAllText(filePath, _commands.Module.FilesEncoding).Should().Be("protected content");
        _stubMessageBoxHost.Messages.Should().OnlyContain(message => message == "Do you want to save changes?");
    }

    [AvaloniaTest]
    [TestCase(WinFormsShims.DialogResult.Yes)]
    [TestCase(WinFormsShims.DialogResult.No)]
    [TestCase(WinFormsShims.DialogResult.Cancel)]
    public async Task FormEditor_should_follow_the_close_answer_while_a_save_shortcut_is_queued(WinFormsShims.DialogResult answer)
    {
        string path = Path.Combine(_workingDirectory, "draft.txt");
        const string original = "original text";
        const string draft = "edited text";
        File.WriteAllText(path, original, _commands.Module.FilesEncoding);
        using FormEditor form = new(_commands, path, showWarning: false);
        WorkflowViewTestSupport.EditorAccessor controls = form.GetEditorTestAccessor();
        form.Show();
        await WaitUntilAsync(() => controls.FileViewer.GetText() == original);

        controls.FileViewer.TextEditor.Text = draft;
        int prompts = 0;
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            prompts++;
            if (prompts > 1)
            {
                dialog.AnswerMessageBox(accept: false);
                return;
            }

            form.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, keySymbol: null);
            form.Close();
            if (answer == WinFormsShims.DialogResult.Cancel)
            {
                dialog.Close();
            }
            else
            {
                dialog.AnswerMessageBox(answer == WinFormsShims.DialogResult.Yes);
            }
        });

        try
        {
            form.Close();

            prompts.Should().Be(1);
            form.IsVisible.Should().Be(answer == WinFormsShims.DialogResult.Cancel);
            form.DialogResult.Should().Be(answer switch
            {
                WinFormsShims.DialogResult.Yes => WinFormsShims.DialogResult.OK,
                WinFormsShims.DialogResult.No => WinFormsShims.DialogResult.Cancel,
                _ => WinFormsShims.DialogResult.None,
            });
            controls.FileViewer.GetText().Should().Be(draft);
            File.ReadAllText(path, _commands.Module.FilesEncoding).Should().Be(answer == WinFormsShims.DialogResult.Yes ? draft : original);
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = _stubMessageBoxHost;
            _stubMessageBoxHost.Result = WinFormsShims.DialogResult.No;
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormEditor_should_emit_only_the_existing_translation_keys()
    {
        using FormEditor form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormEditor), "$this", "Text", "Editor");
        translation.Received(1).AddTranslationItem(nameof(FormEditor), "_cannotOpenFile", "Text", "Cannot open file:");
        translation.Received(1).AddTranslationItem(nameof(FormEditor), "_cannotSaveFile", "Text", "Cannot save file:");
        translation.Received(1).AddTranslationItem(nameof(FormEditor), "_saveChanges", "Text", "Do you want to save changes?");
        translation.Received(1).AddTranslationItem(nameof(FormEditor), "_saveChangesCaption", "Text", "Save changes");
        translation.Received(1).AddTranslationItem(
            nameof(FormEditor),
            "labelWarning",
            "Text",
            "Here be dragons!\r\nChanging this file by hand can be harmful and might break something.\r\nIf you are not sure just close this window.");
        translation.Received(1).AddTranslationItem(nameof(FormEditor), "toolStripSaveButton", "ToolTipText", "Save");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Should().HaveCount(7);
    }

    [AvaloniaTest]
    public void GitUICommands_should_report_a_missing_fileeditor_filename()
    {
        _commands.RunCommand(["GitExtensions.Avalonia", "fileeditor"]).Should().BeFalse();

        _stubMessageBoxHost.Messages.Should().ContainSingle()
            .Which.Should().Be("Cannot open file editor, there is no file selected.");
    }

    [AvaloniaTest]
    [TestCase("avalonia", true)]
    [TestCase("local-apphost", true)]
    [TestCase("near-match", false)]
    [TestCase("winforms", false)]
    [TestCase("custom", false)]
    public void GitUICommands_should_uninstall_only_its_own_configured_editor(string editorKind, bool remove)
    {
        const string globalConfigVariable = "GIT_CONFIG_GLOBAL";
        string? previousGlobalConfig = Environment.GetEnvironmentVariable(globalConfigVariable);
        string configPath = Path.Combine(_workingDirectory, "isolated.gitconfig");
        File.WriteAllText(configPath, "[test]\n\tisolatedconfig = yes\n");
        Environment.SetEnvironmentVariable(globalConfigVariable, configPath);
        try
        {
            IExecutable git = _commands.Module.GitExecutable;
            git.GetOutput("config --global --get test.isolatedconfig").Trim().Should().Be("yes");
            string appDirectory = AppContext.BaseDirectory.Replace('\\', '/');
            string editor = editorKind switch
            {
                "avalonia" => EditorHelper.GetBuiltInEditorCommand(),
                "local-apphost" => EditorHelper.FormatBuiltInEditorCommand(null, null),
                "near-match" => EditorHelper.GetBuiltInEditorCommand() + " --other",
                "winforms" => $"\"{appDirectory}GitExtensions.exe\" fileeditor",
                _ => $"\"{appDirectory}editor\" --wait",
            };
            if (editorKind == "local-apphost")
            {
                remove = !GitExtensions.Platform.AppPlatform.IsFlatpak;
            }

            GitConfigSettings settings = new(git, GitSettingLevel.Global);
            settings.SetValue("core.editor", editor);
            settings.Save();

            _commands.RunCommand(["GitExtensions.Avalonia", "uninstall"]).Should().BeTrue();

            new GitConfigSettings(git, GitSettingLevel.Global).GetValue("core.editor").Should().Be(remove ? null : editor);
        }
        finally
        {
            Environment.SetEnvironmentVariable(globalConfigVariable, previousGlobalConfig);
        }
    }

    [AvaloniaTest]
    public void GitUICommands_should_open_the_about_dialog_for_the_about_command()
    {
        UserEnvironmentInformation.Initialise(new string('0', 40), isDirty: false);
        FormAbout? openedAbout = null;
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormAbout about)
            {
                openedAbout = about;
                Dispatcher.UIThread.Post(about.Close);
            }
        });

        _commands.RunCommand(["GitExtensions.Avalonia", "about"]).Should().BeTrue();

        openedAbout.Should().NotBeNull();
        _stubMessageBoxHost.Messages.Should().BeEmpty();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the editor file should load before the timeout");
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Result { get; set; }
        public Func<WinFormsShims.DialogResult>? Respond { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return Respond?.Invoke() ?? Result;
        }
    }
}
