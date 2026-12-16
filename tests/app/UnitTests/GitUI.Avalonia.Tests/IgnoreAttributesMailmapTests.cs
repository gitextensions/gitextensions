using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommonTestUtils;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.GitIgnoreDialog;
using GitUI.Editor;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class IgnoreAttributesMailmapTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormAddToGitIgnore_should_construct_and_preview_matches()
    {
        FormAddToGitIgnore form = new();
        form.FindControl<TextBox>("FilePattern").Should().NotBeNull();
        ListBox preview = form.FindControl<ListBox>("_NO_TRANSLATE_Preview")!;
        preview.Should().NotBeNull();
        Border noMatchPanel = form.FindControl<Border>("noMatchPanel")!;

        form.UpdateIgnorePreview(["a.txt", "b.txt"]);
        preview.ItemCount.Should().Be(2);
        noMatchPanel.IsVisible.Should().BeFalse();

        form.UpdateIgnorePreview([]);
        noMatchPanel.IsVisible.Should().BeTrue();
        noMatchPanel.ZIndex.Should().BeLessThan(form.FindControl<Panel>("panel3")!.ZIndex);
        preview.Classes.Should().Contain("gitextensions-settings-list-frame");
        preview.Classes.Should().Contain("gitextensions-compact-list");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormAddToGitIgnore_should_keep_patterns_after_an_append_failure(bool localExclude)
    {
        const string original = "# existing pattern";
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string relativePath = localExclude ? Path.Combine(".git", "info", "exclude") : ".gitignore";
        string path = Path.Combine(repository.Module.WorkingDir, relativePath);
        string backup = path + ".original";
        File.WriteAllText(path, original);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormAddToGitIgnore form = new(commands, localExclude, "*.dll", "/temp/");
        TextBox editor = form.FindControl<TextBox>("FilePattern")!;
        Button add = form.FindControl<Button>("AddToIgnore")!;
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        string patterns = string.Join(Environment.NewLine, "*.dll", "/temp/");
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            Dispatcher.UIThread.RunJobs();
            editor.Text.Should().Be(patterns);
            File.Move(path, backup);
            Directory.CreateDirectory(path);

            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            messages.Received(1).Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);
            form.IsVisible.Should().BeTrue();
            editor.Text.Should().Be(patterns);
            File.ReadAllText(backup).Should().Be(original);

            Directory.Delete(path);
            File.Move(backup, path);
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            File.ReadAllText(path).Should().Be(original + Environment.NewLine + patterns + Environment.NewLine);
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public void FormAddToGitIgnore_should_accept_closing_before_initial_preview_dispatch()
    {
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormAddToGitIgnore form = new(commands, localExclude: false, "*.dll");

        form.Show();
        form.Close();
        Dispatcher.UIThread.RunJobs();

        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task FormAddToGitIgnore_should_preview_the_current_patterns_with_real_git()
    {
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        repository.CreateRepoFile("a.dll", string.Empty);
        repository.CreateRepoFile("a.log", string.Empty);
        repository.CreateRepoFile("a.txt", string.Empty);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormAddToGitIgnore form = new(commands, localExclude: false, "*.dll");
        ListBox preview = form.FindControl<ListBox>("_NO_TRANSLATE_Preview")!;
        TextBox editor = form.FindControl<TextBox>("FilePattern")!;
        try
        {
            form.Show();
            await WaitForMatchAsync("a.dll");
            editor.Text = "*.txt";
            editor.Text = "*.log";
            await WaitForMatchAsync("a.log");
        }
        finally
        {
            form.Close();
        }

        return;

        async Task WaitForMatchAsync(string expected)
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < timeout && (!preview.IsEnabled || !preview.Items.OfType<string>().SequenceEqual([expected])))
            {
                await Task.Delay(20);
            }

            preview.IsEnabled.Should().BeTrue();
            preview.Items.OfType<string>().Should().Equal(expected);
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FormAddToGitIgnore_should_append_only_to_the_selected_ignore_file(bool localExclude, bool accept)
    {
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string ignorePath = Path.Join(repository.Module.WorkingDir, ".gitignore");
        string excludePath = Path.Join(repository.Module.ResolveGitInternalPath("info"), "exclude");
        File.WriteAllText(ignorePath, "repository pattern");
        File.WriteAllText(excludePath, "local pattern");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormAddToGitIgnore form = new(commands, localExclude, "folder/*.out", "literal name");
        using InitializedTestForm owner = new();
        owner.Show();
        bool closedByCommand = false;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                form.ClickControl(form.FindControl<Button>(accept ? "AddToIgnore" : "btnCancel")!);
                closedByCommand = !form.IsVisible;
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
        }, DispatcherPriority.ApplicationIdle);

        form.ShowDialog(owner);

        string appended = string.Join(Environment.NewLine, string.Empty, "folder/*.out", "literal name", string.Empty);
        closedByCommand.Should().BeTrue();
        File.ReadAllText(ignorePath).Should().Be("repository pattern" + (!localExclude && accept ? appended : string.Empty));
        File.ReadAllText(excludePath).Should().Be("local pattern" + (localExclude && accept ? appended : string.Empty));
    }

    [AvaloniaTest]
    public void FormAddToGitIgnore_should_emit_its_translation_keys()
    {
        FormAddToGitIgnore form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "$this", "Text", "Add file(s) to .gitignore");
        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "AddToIgnore", "Text", "Ignore");
        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "btnCancel", "Text", "Cancel");
        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "groupBox1", "Text", "Preview");
        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "groupFilePattern", "Text", "Enter a file pattern to ignore:");
        translation.Received(1).AddTranslationItem(nameof(FormAddToGitIgnore), "label2", "Text", "No existing files match that pattern.");
    }

    [AvaloniaTest]
    public void FormGitIgnore_should_construct_with_the_original_controls()
    {
        FormGitIgnore form = new();
        DialogTestSupport.GitIgnoreAccessor accessor = form.GetTestAccessor();

        form.FindControl<HyperlinkButton>("lnkGitIgnorePatterns")!.Classes.Should().Contain("gitextensions-system-link");
        form.FindControl<HyperlinkButton>("lnkGitIgnoreGenerate")!.Classes.Should().Contain("gitextensions-system-link");
        accessor.Editor.Should().NotBeNull();
        accessor.Save.Should().NotBeNull();
        accessor.AddDefault.Should().NotBeNull();
        accessor.AddPattern.Should().NotBeNull();
        accessor.Cancel.Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormGitIgnore_should_preserve_a_file_created_after_the_unnamed_draft()
    {
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = Path.Combine(repository.Module.WorkingDir, ".gitignore");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormGitIgnore form = new(commands, localExclude: false);
        form.Show();
        GitUI.Editor.FileViewer viewer = form.GetTestAccessor().Editor;
        viewer.HasFileName.Should().BeFalse();
        viewer.TextEditor.Document.Text = "# draft";
        File.WriteAllText(path, "# external");
        try
        {
            form.GetTestAccessor().AddDefault.IsEnabled.Should().BeTrue();
            form.GetTestAccessor().AddDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            viewer.GetText().Should().Be("# draft");
            form.GetTestAccessor().Save.IsEnabled.Should().BeTrue();
            form.GetTestAccessor().Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            form.IsVisible.Should().BeTrue();
            File.ReadAllText(path).Should().Be("# external");
        }
        finally
        {
            viewer.TextEditor.Document.Text = string.Empty;
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormGitIgnore_should_add_defaults_without_writing_the_unnamed_draft(bool customized)
    {
        // parity-scaffolding: Redirect only the test host's lookup, leaving the user profile untouched.
        [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "DefaultIgnorePatternsFile")]
        static extern ref string PatternsFile(FormGitIgnore instance);

        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = Path.Combine(repository.Module.WorkingDir, ".gitignore");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormGitIgnore form = new(commands, localExclude: false);
        form.Show();
        GitUI.Editor.FileViewer viewer = form.GetTestAccessor().Editor;
        viewer.HasFileName.Should().BeFalse();
        string original = PatternsFile(null!);
        original.Should().Be(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitExtensions/DefaultIgnorePatterns.txt"));
        string defaults = Path.Join(repository.Module.WorkingDir, "DefaultIgnorePatterns.txt");
        string[] expected = customized ? ["# local defaults", "*.custom-build", "subfolder/"] : ["Thumbs.db", "*.obj", "*.pdb"];
        if (customized)
        {
            File.WriteAllLines(defaults, expected);
        }

        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.TextLoaded += (_, _) => loaded.TrySetResult();
        try
        {
            PatternsFile(null!) = defaults;
            try
            {
                form.GetTestAccessor().AddDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                PatternsFile(null!) = original;
            }

            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));

            string[] lines = viewer.GetText().Split(Environment.NewLine);
            expected.All(lines.Contains).Should().BeTrue();
            if (customized)
            {
                lines.Should().NotContain("Thumbs.db");
            }

            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            viewer.TextEditor.Document.Text = string.Empty;
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormGitIgnore_escape_should_cancel_while_the_editor_has_a_selection()
    {
        const string content = "# sample";
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = Path.Combine(repository.Module.WorkingDir, ".gitignore");
        File.WriteAllText(path, content);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormGitIgnore form = new(commands, localExclude: false);
        form.AcceptButton.Should().BeNull();
        form.FindControl<Button>("Save")!.IsDefault.Should().BeFalse();
        GitUI.Editor.FileViewer viewer = form.GetTestAccessor().Editor;
        TaskCompletionSource textLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.TextLoaded += OnTextLoaded;
        try
        {
            form.Show();
            if (viewer.GetText() != content)
            {
                await textLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }

            viewer.GetText().Should().Be(content);
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            viewer.TextEditor.Select(0, 2);
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            form.IsVisible.Should().BeFalse();
            form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.Cancel);
            File.ReadAllText(path).Should().Be(content);
        }
        finally
        {
            viewer.TextLoaded -= OnTextLoaded;
            form.Close();
        }

        return;

        void OnTextLoaded(object? sender, EventArgs e)
        {
            if (viewer.GetText() == content)
            {
                textLoaded.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(".gitignore", WinFormsShims.DialogResult.Yes)]
    [TestCase(".gitignore", WinFormsShims.DialogResult.No)]
    [TestCase(".gitignore", WinFormsShims.DialogResult.Cancel)]
    [TestCase(".gitattributes", WinFormsShims.DialogResult.Yes)]
    [TestCase(".gitattributes", WinFormsShims.DialogResult.No)]
    [TestCase(".gitattributes", WinFormsShims.DialogResult.Cancel)]
    [TestCase(".mailmap", WinFormsShims.DialogResult.Yes)]
    [TestCase(".mailmap", WinFormsShims.DialogResult.No)]
    [TestCase(".mailmap", WinFormsShims.DialogResult.Cancel)]
    public async Task Repository_editor_should_keep_the_original_close_decision(string fileName, WinFormsShims.DialogResult answer)
    {
        const string original = "# original file";
        string draft = "# updated draft" + Environment.NewLine;
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = Path.Combine(repository.Module.WorkingDir, fileName);
        File.WriteAllText(path, original);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using GitModuleForm form = fileName switch
        {
            ".gitignore" => new FormGitIgnore(commands, localExclude: false),
            ".gitattributes" => new FormGitAttributes(commands),
            ".mailmap" => new FormMailMap(commands),
            _ => throw new ArgumentOutOfRangeException(nameof(fileName)),
        };
        (FileViewer viewer, Button save) = form switch
        {
            FormGitIgnore ignore => (ignore.GetTestAccessor().Editor, ignore.GetTestAccessor().Save),
            FormGitAttributes attributes => (attributes.GetTestAccessor().Editor, attributes.GetTestAccessor().Save),
            FormMailMap mailmap => (mailmap.GetTestAccessor().Editor, mailmap.GetTestAccessor().Save),
            _ => throw new InvalidOperationException(),
        };
        WinFormsShims.IMessageBoxHost host = Substitute.For<WinFormsShims.IMessageBoxHost>();
        int prompts = 0;
        host.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNoCancel,
            WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1).Returns(_ =>
        {
            if (++prompts != 1)
            {
                return WinFormsShims.DialogResult.No;
            }

            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            form.Close();
            return answer;
        });
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        TaskCompletionSource textLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.TextLoaded += OnTextLoaded;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = host;
            form.Show();
            if (viewer.GetText() != original || !save.IsEnabled)
            {
                await textLoaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            viewer.TextEditor.Document.Text = draft;
            form.Close();

            prompts.Should().Be(1);
            form.IsVisible.Should().Be(answer == WinFormsShims.DialogResult.Cancel);
            viewer.GetText().Should().Be(draft);
            File.ReadAllText(path).Should().Be(answer == WinFormsShims.DialogResult.Yes ? draft : original);
            if (fileName == ".mailmap")
            {
                commands.RepoChangedNotifier.Received(answer == WinFormsShims.DialogResult.Yes ? 1 : 0).Notify();
            }
        }
        finally
        {
            viewer.TextLoaded -= OnTextLoaded;
            form.Close();
            hostField.SetValue(null, previousHost);
        }

        void OnTextLoaded(object? sender, EventArgs e)
        {
            if (viewer.GetText() == original)
            {
                textLoaded.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(".gitignore", false)]
    [TestCase(".gitignore", true)]
    [TestCase(".gitattributes", false)]
    [TestCase(".mailmap", false)]
    public async Task Repository_editor_should_keep_its_draft_after_a_write_failure(string fileName, bool addPattern)
    {
        const string original = "# repository file";
        string draft = "# edited file" + Environment.NewLine;
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = Path.Combine(repository.Module.WorkingDir, fileName);
        string backup = path + ".original";
        File.WriteAllText(path, original);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using GitModuleForm form = fileName switch
        {
            ".gitignore" => new FormGitIgnore(commands, localExclude: false),
            ".gitattributes" => new FormGitAttributes(commands),
            ".mailmap" => new FormMailMap(commands),
            _ => throw new ArgumentOutOfRangeException(nameof(fileName)),
        };

        (FileViewer viewer, Button button) = form switch
        {
            FormGitIgnore ignore => (ignore.GetTestAccessor().Editor, addPattern ? ignore.GetTestAccessor().AddPattern : ignore.GetTestAccessor().Save),
            FormGitAttributes attributes => (attributes.GetTestAccessor().Editor, attributes.GetTestAccessor().Save),
            FormMailMap mailmap => (mailmap.GetTestAccessor().Editor, mailmap.GetTestAccessor().Save),
            _ => throw new InvalidOperationException(),
        };

        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNoCancel,
                WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1)
            .Returns(WinFormsShims.DialogResult.No);
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        TaskCompletionSource textLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource normalizedLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewer.TextLoaded += OnTextLoaded;
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            form.Show();
            if (viewer.GetText() != original)
            {
                await textLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }

            viewer.TextEditor.Document.Text = draft;
            File.Move(path, backup);
            Directory.CreateDirectory(path);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            messages.Received(1).Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.OK,
                WinFormsShims.MessageBoxIcon.Error, WinFormsShims.MessageBoxDefaultButton.Button1);
            form.IsVisible.Should().BeTrue();
            viewer.GetText().Should().Be(draft);
            File.ReadAllText(backup).Should().Be(original);
            commands.DidNotReceive().StartAddToGitIgnoreDialog(form, false, "*.dll");
            messages.DidNotReceive().Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNoCancel,
                WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1);

            Directory.Delete(path);
            File.Move(backup, path);
            viewer.TextEditor.Document.Text = draft.TrimEnd('\r', '\n');
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            File.ReadAllText(path).Should().Be(draft);
            form.IsVisible.Should().Be(addPattern);
            messages.DidNotReceive().Show(form, Arg.Any<string>(), Arg.Any<string>(), WinFormsShims.MessageBoxButtons.YesNoCancel,
                WinFormsShims.MessageBoxIcon.Question, WinFormsShims.MessageBoxDefaultButton.Button1);
            if (addPattern)
            {
                commands.Received(1).StartAddToGitIgnoreDialog(form, false, "*.dll");
                await normalizedLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            viewer.TextLoaded -= OnTextLoaded;
            form.Close();
            hostField.SetValue(null, previousHost);
        }

        return;

        void OnTextLoaded(object? sender, EventArgs e)
        {
            if (viewer.GetText() == original)
            {
                textLoaded.TrySetResult();
            }
            else if (viewer.GetText() == draft)
            {
                normalizedLoaded.TrySetResult();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(".gitattributes", false)]
    [TestCase(".mailmap", false)]
    [TestCase(".gitignore", false)]
    [TestCase(".gitignore", true)]
    public async Task Repository_editor_should_preserve_a_file_while_its_preview_is_deferred(string fileName, bool localExclude)
    {
        using GitModuleTestHelper repository = new(nameof(IgnoreAttributesMailmapTests));
        string path = localExclude
            ? Path.Join(repository.Module.ResolveGitInternalPath("info"), "exclude")
            : Path.Combine(repository.Module.WorkingDir, fileName);
        byte[] contents = new byte[(5 * 1024 * 1024) + 1];
        Array.Fill(contents, (byte)'x');
        for (int index = 0; index < contents.Length; index += 80)
        {
            contents[index] = (byte)'#';
            if (index + 79 < contents.Length)
            {
                contents[index + 79] = (byte)'\n';
            }
        }

        File.WriteAllBytes(path, contents);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using GitModuleForm form = fileName switch
        {
            ".gitattributes" => new FormGitAttributes(commands),
            ".mailmap" => new FormMailMap(commands),
            ".gitignore" => new FormGitIgnore(commands, localExclude),
            _ => throw new ArgumentOutOfRangeException(nameof(fileName)),
        };
        (FileViewer viewer, Button save) = form switch
        {
            FormGitAttributes attributes => (attributes.GetTestAccessor().Editor, attributes.GetTestAccessor().Save),
            FormMailMap mailmap => (mailmap.GetTestAccessor().Editor, mailmap.GetTestAccessor().Save),
            FormGitIgnore ignore => (ignore.GetTestAccessor().Editor, ignore.GetTestAccessor().Save),
            _ => throw new InvalidOperationException(),
        };

        Button preview = viewer.FindControl<Button>("_NO_TRANSLATE_lblShowPreview")!;
        TaskCompletionSource previewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource fileReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        preview.PropertyChanged += (_, e) =>
        {
            if (e.Property == Control.IsVisibleProperty && preview.IsVisible)
            {
                previewReady.TrySetResult();
            }
        };
        viewer.TextLoaded += (_, _) =>
        {
            if (viewer.HasFileName)
            {
                fileReady.TrySetResult();
            }
        };

        form.Show();
        if (!preview.IsVisible)
        {
            await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        viewer.GetText().Should().BeEmpty();
        if (form is FormGitIgnore)
        {
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            form.KeyTextInput("typed before opening the file");
        }

        if (save.IsEffectivelyEnabled)
        {
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        new FileInfo(path).Length.Should().Be(contents.Length);
        File.ReadAllBytes(path).AsSpan().SequenceEqual(contents).Should().BeTrue();
        form.IsVisible.Should().BeTrue();
        save.IsEnabled.Should().BeFalse();
        viewer.IsReadOnly.Should().BeTrue();
        if (form is FormGitIgnore)
        {
            form.FindControl<Button>("AddDefault")!.IsEnabled.Should().BeFalse();
        }

        // The viewer checks the file's byte size and then the decoded text length.
        previewReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (await Task.WhenAny(fileReady.Task, previewReady.Task).WaitAsync(TimeSpan.FromSeconds(20)) == previewReady.Task)
        {
            preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        await fileReady.Task.WaitAsync(TimeSpan.FromSeconds(20));

        viewer.GetText().Length.Should().Be(contents.Length);
        save.IsEnabled.Should().BeTrue();
        viewer.IsReadOnly.Should().BeFalse();
        if (form is FormGitIgnore)
        {
            form.FindControl<Button>("AddDefault")!.IsEnabled.Should().BeTrue();
        }

        const string draft = "# edited after opening the file";
        viewer.TextEditor.Document.Text = draft;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        File.ReadAllText(path).Should().Be(draft + Environment.NewLine);
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormGitIgnore_should_emit_its_translation_keys()
    {
        FormGitIgnore form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "$this", "Text", "Edit .gitignore");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "Save", "Text", "Save");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "AddDefault", "Text", "Add default ignores");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "AddPattern", "Text", "Add pattern");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "btnCancel", "Text", "Cancel");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "lnkGitIgnorePatterns", "Text", "Example ignore patterns");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "lnkGitIgnoreGenerate", "Text", "Generate a custom ignore file for git");
        translation.Received(1).AddTranslationItem(nameof(FormGitIgnore), "label1", "Text", Arg.Is<string>(text => text.StartsWith("Specify filepatterns")));
    }

    [AvaloniaTest]
    public void FormGitAttributes_should_construct_and_emit_keys()
    {
        FormGitAttributes form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.GetTestAccessor().Editor.Should().NotBeNull();
        form.GetTestAccessor().Save.Should().NotBeNull();

        form.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(nameof(FormGitAttributes), "$this", "Text", "Edit .gitattributes");
        translation.Received(1).AddTranslationItem(nameof(FormGitAttributes), "Save", "Text", "Save");
        translation.Received(1).AddTranslationItem(nameof(FormGitAttributes), "label1", "Text", Arg.Is<string>(text => text.StartsWith("Edit the git attributes")));
    }

    [AvaloniaTest]
    public void FormMailMap_should_construct_and_emit_keys()
    {
        FormMailMap form = new();
        ITranslation translation = Substitute.For<ITranslation>();
        TextBlock help = form.GetTestAccessor().Help;
        translation.TranslateItem(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<Func<string?>>())
            .Returns(call => call.ArgAt<Func<string?>>(3)());

        form.GetTestAccessor().Editor.Should().NotBeNull();
        form.GetTestAccessor().Save.Should().NotBeNull();

        form.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(nameof(FormMailMap), "$this", "Text", "Edit .mailmap");
        translation.Received(1).AddTranslationItem(nameof(FormMailMap), "Save", "Text", "Save");
        translation.Received(1).AddTranslationItem(
            nameof(FormMailMap),
            "label1",
            "Text",
            Arg.Is<string>(text => text.Contains("henk_westhuis@hotmail.com", StringComparison.Ordinal)));
        help.Text.Should().Contain("henk_westhuis@hotmail.com");
    }

    [AvaloniaTest]
    public void Ignore_and_editor_dialogs_should_preserve_their_96_dpi_designer_layout_and_tab_order()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.Combine(Path.GetTempPath(), "ge-ignore-layout"));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormAddToGitIgnore add = new() { Width = 599, Height = 341 };
        FormGitIgnore ignore = new(commands, localExclude: false) { Width = 634, Height = 623 };
        FormGitAttributes attributes = new(commands) { Width = 634, Height = 474 };
        FormMailMap mailMap = new(commands) { Width = 634, Height = 474 };

        try
        {
            add.Show();
            ignore.Show();
            attributes.Show();
            mailMap.Show();
            Dispatcher.UIThread.RunJobs();

            Grid addRoot = (Grid)add.Content!;
            addRoot.RowDefinitions.Select(row => row.Height).Should().Equal(
                new GridLength(93),
                GridLength.Star,
                new GridLength(44));
            TextBox filePattern = add.FindControl<TextBox>("FilePattern")!;
            filePattern.Height.Should().Be(71);
            filePattern.TabIndex.Should().Be(6);
            add.FindControl<ListBox>("_NO_TRANSLATE_Preview")!.TabIndex.Should().Be(2);
            Button addToIgnore = add.FindControl<Button>("AddToIgnore")!;
            addToIgnore.Bounds.Size.Should().Be(new Size(110, 25));
            addToIgnore.TabIndex.Should().Be(7);
            Button cancel = add.FindControl<Button>("btnCancel")!;
            cancel.Bounds.Size.Should().Be(new Size(110, 25));
            cancel.TabIndex.Should().Be(8);
            Border noMatchPanel = add.FindControl<Border>("noMatchPanel")!;
            noMatchPanel.Width.Should().Be(233);
            noMatchPanel.Height.Should().Be(26);

            Grid ignoreSplit = ignore.FindControl<Grid>("splitContainer1")!;
            ignoreSplit.ColumnDefinitions.Select(column => column.Width).Should().Equal(
                GridLength.Star,
                new GridLength(6),
                new GridLength(270));
            ignore.MinWidth.Should().Be(634);
            ignore.MinHeight.Should().Be(459);
            ignore.GetTestAccessor().Editor.TabIndex.Should().Be(0);
            ignore.GetTestAccessor().AddDefault.Bounds.Size.Should().Be(new Size(160, 27));
            ignore.GetTestAccessor().AddDefault.TabIndex.Should().Be(2);
            ignore.GetTestAccessor().AddPattern.Bounds.Size.Should().Be(new Size(160, 27));
            ignore.GetTestAccessor().AddPattern.TabIndex.Should().Be(3);
            ignore.GetTestAccessor().Cancel.Bounds.Size.Should().Be(new Size(75, 27));
            ignore.GetTestAccessor().Cancel.TabIndex.Should().Be(2);
            ignore.GetTestAccessor().Save.Bounds.Size.Should().Be(new Size(160, 27));
            ignore.GetTestAccessor().Save.TabIndex.Should().Be(1);

            AssertEditorDialogLayout(attributes, attributes.GetTestAccessor().Editor, attributes.GetTestAccessor().Save, attributes.GetTestAccessor().Help, 182);
            AssertEditorDialogLayout(mailMap, mailMap.GetTestAccessor().Editor, mailMap.GetTestAccessor().Save, mailMap.GetTestAccessor().Help, 261);
        }
        finally
        {
            add.Close();
            ignore.Close();
            attributes.Close();
            mailMap.Close();
        }
    }

    [TestCase(typeof(FormGitIgnore), "FormGitIgnoreLoad", "FormGitIgnoreFormClosing")]
    [TestCase(typeof(FormGitAttributes), "FormGitAttributesLoad", "FormGitAttributesClosing")]
    [TestCase(typeof(FormMailMap), "FormMailMapLoad", "FormMailMapFormClosing")]
    public void Editor_dialogs_should_retain_the_original_load_and_closing_handler_identities(
        Type type,
        string loadHandler,
        string closingHandler)
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        type.GetMethod(loadHandler, Flags).Should().NotBeNull();
        type.GetMethod(closingHandler, Flags).Should().NotBeNull();
    }

    [AvaloniaTest]
    public void GitIgnoreModel_should_describe_the_gitignore_file()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.Combine(Path.GetTempPath(), "ge-ignore-model"));

        GitIgnoreModel model = new(module);

        model.FormCaption.Should().Be("Edit .gitignore");
        model.ExcludeFile.Should().EndWith(".gitignore");
        model.SaveFileQuestion.Should().Be("Save changes to .gitignore?");
    }

    [AvaloniaTest]
    public void GitLocalExcludeModel_should_describe_the_local_exclude_file()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.ResolveGitInternalPath("info").Returns(Path.Combine(Path.GetTempPath(), "ge-exclude", ".git", "info"));

        GitLocalExcludeModel model = new(module);

        model.FormCaption.Should().Be("Edit .git/info/exclude");
        model.ExcludeFile.Should().EndWith("exclude");
        model.SaveFileQuestion.Should().Be("Save changes to .git/info/exclude?");
    }

    [AvaloniaTest]
    public void FormMailMap_should_construct_with_ui_commands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.Combine(Path.GetTempPath(), "ge-mailmap"));
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormMailMap form = new(commands);

        form.GetTestAccessor().Editor.Should().NotBeNull();

        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertEditorDialogLayout(
        Window form,
        GitUI.Editor.FileViewer editor,
        Button save,
        TextBlock help,
        int helpWidth)
    {
        Grid split = form.FindControl<Grid>("splitContainer1")!;
        split.ColumnDefinitions.Select(column => column.Width).Should().Equal(
            new GridLength(381),
            new GridLength(4),
            GridLength.Star);
        editor.TabIndex.Should().Be(0);
        save.Bounds.Size.Should().Be(new Size(75, 25));
        save.TabIndex.Should().Be(0);
        if (OperatingSystem.IsWindows())
        {
            help.MaxWidth.Should().Be(helpWidth);
        }

        help.Bounds.Width.Should().BeGreaterThanOrEqualTo(help.TextLayout.WidthIncludingTrailingWhitespace);
        help.Bounds.Height.Should().BeGreaterThanOrEqualTo(help.TextLayout.Height);
        help.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed && !line.HasOverflowed);
        help.Bounds.Position.Should().Be(new Point(3, 9));
        help.TabIndex.Should().Be(1);
    }
}
