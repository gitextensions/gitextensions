using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FileViewerSearchTests
{
    [AvaloniaTest]
    [NonParallelizable]
    public void FileViewer_should_adapt_the_continuous_scroll_and_word_diff_menu_icons()
    {
        try
        {
            using AppSettingsTestScope settings = new();
            ThemePathProvider paths = new();
            Directory.CreateDirectory(paths.UserThemesDirectory!);
            ThemeId custom = new("viewer-icons");
            File.WriteAllText(paths.GetThemePath(custom), "@import url(\"dark.css\");\n.WindowText { color: #EDDBBA; }");
            foreach (ThemeId theme in new[] { ThemeId.DefaultLight, ThemeId.DefaultDark, custom })
            {
                AppSettings.ThemeId = theme;
                if (theme == custom)
                {
                    ThemeModule.TestAccessor.ReloadThemeSettings(new ThemeRepository());
                    AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
                }
                else
                {
                    AvaloniaThemeSettings.ApplyAppSettings();
                }

                ThemeModule.Settings.Theme.Id.Should().Be(theme);
                using FileViewer viewer = new();
                using AwesomeAssertions.Execution.AssertionScope assertions = new();
                viewer.FindControl<MenuItem>("automaticContinuousScrollToolStripMenuItem")!.Icon.Should()
                    .BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.UiScrollBar.AdaptLightness());
                viewer.FindControl<MenuItem>("showGitWordColoringToolStripMenuItem")!.Icon.Should()
                    .BeOfType<Image>().Which.Source.Should().BeSameAs(GitUI.Properties.Images.EditColor.AdaptLightness());
            }
        }
        finally
        {
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_show_the_source_images_in_the_context_menu()
    {
        using FileViewer viewer = new();

        CheckIcon("ignoreWhitespaceAtEolToolStripMenuItem", viewer.FindControl<GitUI.Compat.IconButton>("ignoreWhitespaceAtEol")!.Icon!);
        CheckIcon("ignoreWhitespaceChangesToolStripMenuItem", viewer.FindControl<GitUI.Compat.IconButton>("ignoreWhiteSpaces")!.Icon!);
        CheckIcon("ignoreAllWhitespaceChangesToolStripMenuItem", viewer.FindControl<GitUI.Compat.IconButton>("ignoreAllWhitespaces")!.Icon!);
        CheckIcon("findToolStripMenuItem", GitUI.Properties.Images.Preview);
        return;

        void CheckIcon(string name, IImage expected)
        {
            MenuItem item = viewer.FindControl<MenuItem>(name)!;
            item.Icon.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(expected);
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_emit_no_separate_translation_for_the_continuous_scroll_caption()
    {
        using FileViewer viewer = new();
        ITranslation translation = Substitute.For<ITranslation>();

        viewer.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FileViewer), "copyToolStripMenuItem", "Text", Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(nameof(FileViewer), "automaticContinuousScrollToolStripMenuItem", "Text", Arg.Any<string>());
        viewer.FindControl<MenuItem>("automaticContinuousScrollToolStripMenuItem")!.Header
            .Should().Be(GitUI.TranslatedStrings.ContScrollToNextFileOnlyWithAlt);
    }

    [AvaloniaTest]
    public void FileViewer_should_create_the_find_window_only_when_requested()
    {
        FileViewer viewer = new();
        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();

        accessor.IsFindAndReplaceFormCreated.Should().BeFalse();

        FindAndReplaceForm first = accessor.FindAndReplaceForm;

        accessor.IsFindAndReplaceFormCreated.Should().BeTrue();
        first.Close();
        Dispatcher.UIThread.RunJobs();
        accessor.IsFindAndReplaceFormCreated.Should().BeFalse();

        FindAndReplaceForm second = accessor.FindAndReplaceForm;
        second.Should().NotBeSameAs(first);
        second.Close();
    }

    [AvaloniaTest]
    public void SetFileLoader_should_not_create_the_find_window_and_should_forward_it_on_first_use()
    {
        FileViewer viewer = new();
        GetNextFileFnc fileLoader = (bool seekBackward, bool loop, out FileStatusItem? item, out Task load) =>
        {
            item = null;
            load = Task.CompletedTask;
            return false;
        };

        viewer.SetFileLoader(fileLoader);

        FileViewerTestSupport.Accessor accessor = viewer.GetAvaloniaTestAccessor();
        accessor.IsFindAndReplaceFormCreated.Should().BeFalse();
        FindAndReplaceForm form = accessor.FindAndReplaceForm;
        FindAndReplaceTestSupport.GetFileLoader(form).Should().BeSameAs(fileLoader);
        form.Close();
    }

    [AvaloniaTest]
    public void User_close_should_hide_and_reuse_the_owned_find_window()
    {
        FileViewer viewer = new();
        Window owner = new() { Content = viewer };
        owner.Show();
        try
        {
            viewer.Find(replace: false);
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            form.Owner.Should().BeSameAs(owner);
            FindAndReplaceTestSupport.HandleClosing(form, WindowCloseReason.WindowClosing).Should().BeTrue();
            form.IsVisible.Should().BeFalse();
            viewer.Find(replace: false);
            viewer.GetAvaloniaTestAccessor().FindAndReplaceForm.Should().BeSameAs(form);
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_close_the_find_window_when_detached()
    {
        FileViewer viewer = new();
        Window owner = new() { Content = viewer };
        owner.Show();
        try
        {
            viewer.Find(replace: false);
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            form.IsVisible.Should().BeTrue();

            owner.Content = null;
            Dispatcher.UIThread.RunJobs();

            viewer.GetAvaloniaTestAccessor().IsFindAndReplaceFormCreated.Should().BeFalse();
            form.IsVisible.Should().BeFalse();
        }
        finally
        {
            owner.Close();
        }
    }

    [Test]
    public void TextEditorSearcher_should_find_case_sensitive_and_whole_word_matches()
    {
        TextEditorSearcher searcher = new()
        {
            Document = new TextDocument("alpha ALPHA alphabet alpha"),
            LookFor = "alpha",
            MatchCase = true,
            MatchWholeWordOnly = true,
        };

        TextRange? first = searcher.FindNext(0, searchBackward: false, out bool firstLooped);
        TextRange? second = searcher.FindNext(first!.EndOffset, searchBackward: false, out bool secondLooped);

        first.Offset.Should().Be(0);
        firstLooped.Should().BeFalse();
        second.Should().NotBeNull();
        second!.Offset.Should().Be(21);
        secondLooped.Should().BeFalse();
    }

    [Test]
    public void TextEditorSearcher_should_search_backwards_and_loop_inside_scan_region()
    {
        TextEditorSearcher searcher = new()
        {
            Document = new TextDocument("outside one two one outside"),
            LookFor = "one",
        };
        searcher.SetScanRegion(offset: 8, length: 11);

        TextRange? previous = searcher.FindNext(searcher.EndOffset, searchBackward: true, out bool firstLooped);
        TextRange? looped = searcher.FindNext(searcher.BeginOffset, searchBackward: true, out bool secondLooped);

        previous.Should().NotBeNull();
        previous!.Offset.Should().Be(16);
        firstLooped.Should().BeFalse();
        looped.Should().NotBeNull();
        looped!.Offset.Should().Be(16);
        secondLooped.Should().BeTrue();
    }

    [Test]
    [TestCase(0, 0, "XX", 4, 3)]
    [TestCase(2, 0, "X", 3, 3)]
    [TestCase(3, 0, "X", 2, 4)]
    [TestCase(5, 0, "X", 2, 3)]
    [TestCase(3, 1, "XX", 2, 4)]
    [TestCase(0, 1, "", 1, 3)]
    [TestCase(1, 2, "", 1, 2)]
    public void TextEditorSearcher_should_track_scan_region_through_original_marker_edits(int offset, int removedLength, string insertedText, int expectedOffset, int expectedLength)
    {
        TextDocument document = new("abfoo-cd");
        using TextEditorSearcher searcher = new() { Document = document };
        searcher.SetScanRegion(2, 3);

        document.Replace(offset, removedLength, insertedText);

        searcher.HasScanRegion.Should().BeTrue();
        searcher.BeginOffset.Should().Be(expectedOffset);
        searcher.EndOffset.Should().Be(expectedOffset + expectedLength);
    }

    [Test]
    [TestCase("")]
    [TestCase("X")]
    public void TextEditorSearcher_should_keep_removed_scan_region_bounds_until_document_reset(string replacement)
    {
        TextDocument document = new("abfoo-cd");
        using TextEditorSearcher searcher = new() { Document = document };
        searcher.SetScanRegion(2, 3);

        document.Replace(2, 3, replacement);
        document.Insert(0, "!");

        searcher.HasScanRegion.Should().BeTrue("the original retains its marker reference after removing it from the document's marker list");
        searcher.BeginOffset.Should().Be(2);
        searcher.EndOffset.Should().Be(5);

        document.Text = "replacement document";

        searcher.HasScanRegion.Should().BeFalse();
    }

    [Test]
    public void TextEditorSearcher_should_clear_scan_region_on_whole_document_reset()
    {
        TextDocument document = new("abfoo-cd");
        using TextEditorSearcher searcher = new() { Document = document };
        searcher.SetScanRegion(2, 3);

        document.Text = "replacement document";

        searcher.HasScanRegion.Should().BeFalse();
        searcher.BeginOffset.Should().Be(0);
        searcher.EndOffset.Should().Be(document.TextLength);
    }

    [Test]
    public void TextEditorSearcher_should_detach_scan_region_tracking_from_the_previous_document()
    {
        TextDocument previous = new("abfoo-cd");
        TextDocument current = new("abfoo-cd");
        using TextEditorSearcher searcher = new() { Document = previous };
        searcher.SetScanRegion(2, 3);
        searcher.Document = current;
        searcher.HasScanRegion.Should().BeFalse();
        searcher.SetScanRegion(2, 3);

        previous.Insert(0, "XX");
        previous.Text = "replacement document";

        searcher.HasScanRegion.Should().BeTrue();
        searcher.BeginOffset.Should().Be(2);
        searcher.EndOffset.Should().Be(5);

        current.Insert(0, "X");

        searcher.BeginOffset.Should().Be(3);
        searcher.EndOffset.Should().Be(6);
    }

    [AvaloniaTest]
    public async Task FindAndReplaceForm_should_keep_scan_region_rendering_during_edits()
    {
        FileViewer viewer = new();
        await viewer.ViewTextAsync("sample.txt", "first\nselected text\nlast");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        try
        {
            accessor.SetEditor(viewer.TextEditor);
            accessor.Search.SetScanRegion(6, 13);

            viewer.TextEditor.Document.Insert(0, "X");

            accessor.Search.HasScanRegion.Should().BeTrue();
            accessor.Search.BeginOffset.Should().Be(7);
            accessor.Search.EndOffset.Should().Be(20);
            form.HasScanRegionRenderer().Should().BeTrue();
            viewer.TextEditor.TextArea.TextView.BackgroundRenderers.Count(renderer => renderer.GetType().Name == "ScanRegionRenderer").Should().Be(1);

            viewer.TextEditor.Document.Remove(7, 13);

            accessor.Search.HasScanRegion.Should().BeTrue();
            form.HasScanRegionRenderer().Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FindAndReplaceForm_should_keep_replacement_inside_scan_region_after_an_ordinary_edit()
    {
        FileViewer viewer = new();
        viewer.TextEditor.IsReadOnly = false;
        await viewer.ViewTextAsync("sample.txt", "cat\ncat cat\ncat");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        try
        {
            accessor.SetEditor(viewer.TextEditor);
            accessor.TxtLookFor.Text = "cat";
            form.GetReplacementTextBox().Text = "dog";
            accessor.Search.SetScanRegion(4, 7);
            viewer.TextEditor.Document.Insert(0, "prefix\n");

            TextRange? match = await form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);

            match.Should().NotBeNull();
            match!.Offset.Should().Be(11);

            await form.ReplaceSelectionAsync();

            viewer.TextEditor.Text.Should().Be("prefix\ncat\ndog cat\ncat");
            viewer.TextEditor.SelectionStart.Should().Be(15);
            viewer.TextEditor.SelectedText.Should().Be("cat");
            accessor.Search.BeginOffset.Should().Be(11);
            accessor.Search.EndOffset.Should().Be(18);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("hide")]
    [TestCase("close")]
    [TestCase("new query")]
    [TestCase("new query in replace mode")]
    [TestCase("new options")]
    [TestCase("new editor")]
    [TestCase("cancel load")]
    public async Task FindAndReplaceForm_should_only_publish_the_current_search_after_loading_another_file(string change)
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = new();
        Window owner = new() { Content = viewer };
        TaskCompletionSource loadCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GitRevision revision = new(ObjectId.Random());
        FileStatusItem item = new(null, revision, new GitItemStatus("after.txt"));
        int loads = 0;
        viewer.SetFileLoader((bool backward, bool loop, out FileStatusItem? selected, out Task load) =>
        {
            selected = ++loads == 1 ? item : null;
            load = selected is null ? Task.CompletedTask : loadCompletion.Task;
            return selected is not null;
        });

        owner.Show();
        try
        {
            await viewer.ViewTextAsync("before.txt", "unrelated");
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            form.ShowFor(viewer.TextEditor, replaceMode: change == "new query in replace mode");
            TextBox query = form.GetTestAccessor().TxtLookFor;
            query.Text = "before";
            Task<TextRange?> earlier = form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);
            earlier.IsCompleted.Should().BeFalse();
            loads.Should().Be(1);

            Task<TextRange?>? current = null;
            TextEditor other = new() { Text = "before in another editor" };
            switch (change)
            {
                case "hide":
                    Button cancel = form.FindControl<Button>("btnCancel")!;
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel));
                    form.IsVisible.Should().BeFalse();
                    break;
                case "close":
                    form.Close();
                    break;
                case "new query":
                case "new query in replace mode":
                    query.Text = "current";
                    current = form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);
                    current.IsCompleted.Should().BeFalse();
                    loads.Should().Be(1);
                    break;
                case "new options":
                    form.FindControl<CheckBox>("chkMatchCase")!.IsChecked = true;
                    break;
                case "new editor":
                    form.ShowFor(other, replaceMode: false);
                    break;
                case "cancel load":
                    loadCompletion.SetCanceled();
                    break;
            }

            await viewer.ViewTextAsync("after.txt", "before current");
            loadCompletion.TrySetResult();
            (await earlier.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
            if (current is not null)
            {
                (await current.WaitAsync(TimeSpan.FromSeconds(5))).Should().NotBeNull();
                viewer.TextEditor.SelectedText.Should().Be("current");
            }
            else
            {
                viewer.TextEditor.SelectionLength.Should().Be(0);
            }

            other.SelectionLength.Should().Be(0);
            loads.Should().Be(1);
        }
        finally
        {
            loadCompletion.TrySetCanceled();
            owner.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Replace_all_should_use_the_current_document_and_keep_the_entire_edit_undoable(bool restrictToSelection)
    {
        const string originalText = "red\nred red\nred";
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = new() { IsReadOnly = false };
        Window owner = new() { Content = viewer };
        int loads = 0;
        viewer.SetFileLoader((bool backward, bool loop, out FileStatusItem? selected, out Task load) =>
        {
            loads++;
            selected = null;
            load = Task.CompletedTask;
            return false;
        });
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo messageBoxHost = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? originalHost = messageBoxHost.GetValue(null);
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = messages;
            owner.Show();
            await viewer.ViewTextAsync("sample.txt", originalText);
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            form.ShowFor(viewer.TextEditor, replaceMode: true);
            FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
            accessor.TxtLookFor.Text = "red";
            form.GetReplacementTextBox().Text = "very red";
            if (restrictToSelection)
            {
                accessor.Search.SetScanRegion(4, 7);
            }

            Button replaceAll = form.FindControl<Button>("btnReplaceAll")!;
            replaceAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, replaceAll));

            viewer.TextEditor.Text.Should().Be(restrictToSelection ? "red\nvery red very red\nred" : "very red\nvery red very red\nvery red");
            loads.Should().Be(0);
            messages.ReceivedCalls().Single().GetArguments()[1].Should().Be($"Replaced {(restrictToSelection ? 2 : 4)} occurrences.");
            viewer.TextEditor.Document.UndoStack.Undo();
            viewer.TextEditor.Text.Should().Be(originalText);
        }
        finally
        {
            owner.Close();
            messageBoxHost.SetValue(null, originalHost);
        }
    }

    [AvaloniaTest]
    public async Task Read_only_editor_should_ignore_a_late_replace_command()
    {
        using FileViewer viewer = new() { IsReadOnly = true };
        await viewer.ViewTextAsync("sample.txt", "needle");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        form.GetTestAccessor().SetEditor(viewer.TextEditor);
        form.GetTestAccessor().TxtLookFor.Text = "needle";
        form.GetReplacementTextBox().Text = "changed";
        viewer.TextEditor.Select(0, "needle".Length);

        await form.ReplaceSelectionAsync();

        viewer.TextEditor.Text.Should().Be("needle");
        viewer.TextEditor.SelectedText.Should().Be("needle");
    }

    [AvaloniaTest]
    public async Task Search_highlights_should_follow_edits_and_clear_when_the_existing_buffer_is_replaced()
    {
        using FileViewer viewer = new();
        await viewer.ViewTextAsync("previous.txt", "A needle and text");
        TextEditor editor = viewer.TextEditor;
        TextDocument previous = editor.Document;
        using HighlightGroup group = new(editor);
        TextRange original = new(2, 6);
        group.AddMarker(original);

        previous.Insert(0, "new ");
        group.Markers.Should().ContainSingle().Which.Should().BeSameAs(original);
        original.Offset.Should().Be(6);
        previous.GetText(original.Offset, original.Length).Should().Be("needle");
        previous.Remove(original.Offset, original.Length);
        group.Markers.Should().BeEmpty();

        group.AddMarker(new TextRange(0, 3));
        await viewer.ViewTextAsync("next.txt", "new file");
        editor.Document.Should().BeSameAs(previous);
        group.Markers.Should().BeEmpty();
    }

    [AvaloniaTest]
    public async Task Highlight_all_should_add_markers_to_the_replacement_document()
    {
        using AppSettingsTestScope settings = new();
        using FileViewer viewer = new();
        Window owner = new() { Content = viewer };
        owner.Show();
        try
        {
            await viewer.ViewTextAsync("sample.txt", "first needle");
            TextEditor editor = viewer.TextEditor;
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            IBackgroundRenderer[] knownRenderers = [.. editor.TextArea.TextView.BackgroundRenderers];
            form.ShowFor(editor, replaceMode: false);
            form.GetTestAccessor().TxtLookFor.Text = "needle";
            Button highlight = form.FindControl<Button>("btnHighlightAll")!;
            highlight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, highlight));
            IBackgroundRenderer original = editor.TextArea.TextView.BackgroundRenderers.Except(knownRenderers).Single();

            editor.Document = new TextDocument("different target");
            form.ShowFor(editor, replaceMode: false);
            form.GetTestAccessor().TxtLookFor.Text = "target";
            highlight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, highlight));

            editor.TextArea.TextView.BackgroundRenderers.Except(knownRenderers).Should().ContainSingle()
                .Which.Should().NotBeSameAs(original);
            form.GoToOccurrence(editor, searchBackward: false);
            editor.CaretOffset.Should().Be("different ".Length);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task TextEditorSearcher_should_accept_the_editor_selection_as_scan_region()
    {
        FileViewer viewer = new();
        await viewer.ViewTextAsync("sample.txt", "abfoo-cd");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        try
        {
            accessor.SetEditor(viewer.TextEditor);
            viewer.TextEditor.Select(2, 3);

            accessor.Search.SetScanRegion(viewer.TextEditor.TextArea.Selection);

            accessor.Search.BeginOffset.Should().Be(2);
            accessor.Search.EndOffset.Should().Be(5);
            form.HasScanRegionRenderer().Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Find_and_replace_input_should_keep_search_options_after_reopening_and_edit_the_selected_word()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IHotkeySettingsLoader hotkeys = HotkeySettingsTestSupport.CreateManagerWithoutUserScripts();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(hotkeys);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        using FileViewer viewer = new() { UICommandsSource = source, IsReadOnly = false };
        using InitializedTestForm owner = new() { Width = 680, Height = 400, Content = viewer };
        owner.Show();
        try
        {
            await viewer.ViewTextAsync("search.txt", "alpha ALPHA alphabet");
            viewer.ReloadHotkeys();
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            owner.PressKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            FindAndReplaceForm dialog = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            dialog.IsVisible.Should().BeTrue();
            dialog.Owner.Should().BeSameAs(owner);
            TextBox query = dialog.FindControl<TextBox>("txtLookFor")!;
            CheckBox matchCase = dialog.FindControl<CheckBox>("chkMatchCase")!;
            CheckBox wholeWord = dialog.FindControl<CheckBox>("chkMatchWholeWord")!;
            query.IsFocused.Should().BeTrue();
            query.SelectedText.Should().Be("alpha");
            dialog.KeyTextInput("ALPHA");
            query.Text.Should().Be("ALPHA");
            dialog.UpdateLayout();
            dialog.ClickControl(matchCase);
            dialog.ClickControl(wholeWord);
            matchCase.IsChecked.Should().BeTrue();
            wholeWord.IsChecked.Should().BeTrue();
            int findInvocations = 0;
            Button find = dialog.FindControl<Button>("btnFindNext")!;
            find.Click += (_, _) => findInvocations++;
            dialog.PressKey(Key.Enter, PhysicalKey.Enter);
            wholeWord.IsChecked.Should().BeTrue("WinForms uses Enter for the dialog's default action");
            findInvocations.Should().Be(1);
            await WaitUntilAsync(() => viewer.TextEditor.SelectedText == "ALPHA");
            int renderers = viewer.TextEditor.TextArea.TextView.BackgroundRenderers.Count;
            dialog.ClickControl(dialog.FindControl<Button>("btnHighlightAll")!);
            viewer.TextEditor.TextArea.TextView.BackgroundRenderers.Count.Should().Be(renderers + 1);
            dialog.IsVisible.Should().BeFalse();

            owner.Activate();
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            owner.PressKey(Key.H, PhysicalKey.H, RawInputModifiers.Control);
            FindAndReplaceForm reopened = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            reopened.Should().BeSameAs(dialog);
            reopened.IsVisible.Should().BeTrue();
            query.Text.Should().Be("ALPHA");
            matchCase.IsChecked.Should().BeTrue();
            wholeWord.IsChecked.Should().BeTrue();
            reopened.PressKey(Key.Tab, PhysicalKey.Tab);
            TextBox replacement = reopened.FindControl<TextBox>("txtReplaceWith")!;
            replacement.IsFocused.Should().BeTrue();
            reopened.KeyTextInput("updated");
            string[] tabOrder = ["chkMatchCase", "chkMatchWholeWord", "btnCancel", "btnFindPrevious", "btnFindNext", "btnReplace", "btnReplaceAll"];
            foreach (string name in tabOrder)
            {
                reopened.PressKey(Key.Tab, PhysicalKey.Tab);
                reopened.FindControl<Control>(name)!.IsKeyboardFocusWithin.Should().BeTrue(name);
            }

            reopened.ClickControl(reopened.FindControl<Button>("btnFindNext")!);
            await WaitUntilAsync(() => viewer.TextEditor.SelectedText == "ALPHA");
            reopened.ClickControl(reopened.FindControl<Button>("btnReplace")!);
            await WaitUntilAsync(() => viewer.GetText() == "alpha updated alphabet");
            reopened.PressKey(Key.Escape, PhysicalKey.Escape);
            reopened.IsVisible.Should().BeFalse();

            owner.Activate();
            viewer.TextEditor.TextArea.Focus().Should().BeTrue();
            owner.PressKey(Key.F, PhysicalKey.F, RawInputModifiers.Control);
            reopened.IsVisible.Should().BeTrue();
            reopened.ClickControl(reopened.FindControl<Button>("btnCancel")!);
            reopened.IsVisible.Should().BeFalse();
            viewer.GetText().Should().Be("alpha updated alphabet");
        }
        finally
        {
            owner.Close();
        }

        static async Task WaitUntilAsync(Func<bool> condition)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (!condition())
            {
                await Task.Delay(10, timeout.Token);
            }
        }
    }

    [AvaloniaTest]
    public async Task FindAndReplaceForm_should_select_forward_and_backward_matches_in_FileViewer()
    {
        FileViewer viewer = new();
        await viewer.ViewTextAsync("sample.txt", "one two one");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetEditor(viewer.TextEditor);
        accessor.TxtLookFor.Text = "one";

        TextRange? first = await form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);
        TextRange? second = await form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);
        TextRange? previous = await form.FindNextAsync(viaF3: false, searchBackward: true, messageIfNotFound: null);

        first!.Offset.Should().Be(0);
        second!.Offset.Should().Be(8);
        previous!.Offset.Should().Be(0);
        viewer.TextEditor.SelectedText.Should().Be("one");

        form.Close();
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FindAndReplaceForm_should_search_supplementary_letters_with_the_selected_case_rule(bool backwards, bool matchCase)
    {
        const string uppercase = "\U00010400";
        const string lowercase = "\U00010428";
        string text = backwards ? $"{uppercase} {lowercase} " : $" {lowercase} {uppercase}";
        using FileViewer viewer = new();
        Window owner = new() { Width = 500, Height = 300, Content = viewer };
        try
        {
            owner.Show();
            await viewer.ViewTextAsync("search.txt", text);
            viewer.TextEditor.CaretOffset = backwards ? text.Length : 0;
            viewer.Find(replace: false);
            FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
            accessor.TxtLookFor.Text = uppercase;
            accessor.ChkMatchCase.IsChecked = matchCase;

            TextRange? result = await form.FindNextAsync(viaF3: false, searchBackward: backwards, messageIfNotFound: null);

            result.Should().NotBeNull();
            viewer.TextEditor.SelectedText.Should().Be(matchCase ? uppercase : lowercase);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task FindAndReplaceForm_should_replace_the_selection_and_find_the_next_match()
    {
        FileViewer viewer = new();
        viewer.TextEditor.IsReadOnly = false;
        await viewer.ViewTextAsync("sample.txt", "cat cat");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetEditor(viewer.TextEditor);
        accessor.TxtLookFor.Text = "cat";
        form.GetReplacementTextBox().Text = "dog";
        accessor.Search.SetScanRegion(offset: 0, length: viewer.TextEditor.Text.Length);

        await form.FindNextAsync(viaF3: false, searchBackward: false, messageIfNotFound: null);
        await form.ReplaceSelectionAsync();

        viewer.TextEditor.Text.Should().Be("dog cat");
        viewer.TextEditor.SelectedText.Should().Be("cat");
        viewer.TextEditor.SelectionStart.Should().Be(4);
        accessor.Search.HasScanRegion.Should().BeTrue();
        accessor.Search.EndOffset.Should().Be(viewer.TextEditor.Text.Length);

        form.Close();
    }

    [AvaloniaTest]
    [TestCase("Cat cat", 0, true, false, 0, "Cat cat", 4)]
    [TestCase("Cat cat", 0, false, false, 0, "dog cat", 4)]
    [TestCase("scatter cat", 1, true, true, 0, "scatter cat", 8)]
    [TestCase("scatter cat", 1, true, false, 0, "sdogter cat", 8)]
    [TestCase("cat cat cat", 0, true, false, 4, "cat cat cat", 4)]
    public async Task Replace_button_should_only_change_a_selection_that_matches_the_current_search(
        string source, int selectedOffset, bool matchCase, bool wholeWord, int searchStart, string expected, int nextOffset)
    {
        using FileViewer viewer = new();
        viewer.TextEditor.IsReadOnly = false;
        Window owner = new() { Content = viewer };
        owner.Show();
        try
        {
            await viewer.ViewTextAsync("replace.txt", source);
            using FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
            form.ReplaceMode = true;
            form.Show(owner);
            FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
            accessor.SetEditor(viewer.TextEditor);
            accessor.TxtLookFor.Text = "cat";
            accessor.ChkMatchCase.IsChecked = matchCase;
            accessor.ChkMatchWholeWord.IsChecked = wholeWord;
            form.GetReplacementTextBox().Text = "dog";
            accessor.Search.SetScanRegion(searchStart, source.Length - searchStart);
            viewer.TextEditor.Select(selectedOffset, 3);
            viewer.TextEditor.CaretOffset = selectedOffset + 3;

            form.FindControl<Button>("btnReplace")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            viewer.TextEditor.Text.Should().Be(expected);
            viewer.TextEditor.SelectedText.Should().Be("cat");
            viewer.TextEditor.SelectionStart.Should().Be(nextOffset);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public async Task FileViewerInternal_should_highlight_and_navigate_selected_text_occurrences()
    {
        FileViewer viewer = new();
        await viewer.ViewTextAsync("sample.txt", "one two one");
        FileViewerInternal internalViewer = viewer.FindControl<FileViewerInternal>("internalFileViewer")!;

        viewer.TextEditor.Select(0, 3);

        internalViewer.GetAvaloniaTestAccessor().SelectionOccurrences.Should().HaveCount(2);

        viewer.TextEditor.TextArea.Caret.Offset = 0;
        viewer.GetTestAccessor().FileViewerInternal.GoToNextOccurrence();
        viewer.TextEditor.TextArea.Caret.Offset.Should().Be(8);

        viewer.GetTestAccessor().FileViewerInternal.GoToPreviousOccurrence();
        viewer.TextEditor.TextArea.Caret.Offset.Should().Be(0);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Highlighted_occurrence_navigation_should_reveal_the_target_horizontally(bool backwards)
    {
        const string token = "needle";
        string prefix = token + " " + new string('x', 240) + " ";
        int targetOffset = prefix.Length;
        using FileViewer viewer = new();
        Window window = new() { Width = 480, Height = 280, Content = viewer };
        try
        {
            window.Show();
            await viewer.ViewTextAsync("search.txt", prefix + token);
            viewer.TextEditor.WordWrap = false;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            viewer.TextEditor.Select(0, token.Length);
            viewer.TextEditor.TextArea.Caret.Offset = backwards ? targetOffset + token.Length : 0;
            viewer.HScrollPosition = 0;
            viewer.HScrollPosition.Should().Be(0);

            if (backwards)
            {
                viewer.GetTestAccessor().FileViewerInternal.GoToPreviousOccurrence();
            }
            else
            {
                viewer.GetTestAccessor().FileViewerInternal.GoToNextOccurrence();
            }

            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            viewer.TextEditor.TextArea.Caret.Offset.Should().Be(targetOffset);
            viewer.HScrollPosition.Should().BeGreaterThan(0);
            global::Avalonia.Rect caret = viewer.TextEditor.TextArea.Caret.CalculateCaretRectangle();
            AvaloniaEdit.Rendering.TextView textView = viewer.TextEditor.TextArea.TextView;
            (caret.X - textView.ScrollOffset.X).Should().BeInRange(0, textView.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Highlight_group_should_draw_only_in_its_original_document()
    {
        TextDocument original = new("original text");
        TextEditor editor = new() { Document = original, SearchResultsBrush = Brushes.Yellow };
        TextView view = editor.TextArea.TextView;
        IBackgroundRenderer[] existingRenderers = [.. view.BackgroundRenderers];
        using HighlightGroup highlights = new(editor);
        highlights.AddMarker(new TextRange(0, 4));
        IBackgroundRenderer renderer = view.BackgroundRenderers.Except(existingRenderers).Single();
        Window host = new() { Content = editor, Width = 340, Height = 180 };
        host.Show();
        try
        {
            DrawGroup().Should().BeGreaterThan(0);

            editor.Document = new TextDocument("different text");

            DrawGroup().Should().Be(0, "the source markers belong to the original document");

            editor.Document = original;

            DrawGroup().Should().BeGreaterThan(0);
        }
        finally
        {
            host.Close();
        }

        int DrawGroup()
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            view.VisualLinesValid.Should().BeTrue();
            DrawingGroup drawing = new();
            using (DrawingContext context = drawing.Open())
            {
                renderer.Draw(view, context);
            }

            return drawing.Children.Count;
        }
    }

    [AvaloniaTest]
    [TestCase(null, "Find")]
    [TestCase("other/sample.txt", "Find - sample.txt")]
    public async Task FindAndReplaceForm_should_show_the_file_name_and_render_the_scan_region(string? editorFileName, string title)
    {
        FileViewer viewer = new();
        await viewer.ViewTextAsync("folder/viewed.txt", "first\nselected text\nlast");
        if (editorFileName is not null)
        {
            // The editor's own FileName is independent of the viewer's current document.
            viewer.TextEditor.Tag = editorFileName;
        }

        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetEditor(viewer.TextEditor);
        form.ReplaceMode = false;

        form.Text.Should().Be(title);

        accessor.Search.SetScanRegion(offset: 6, length: 13);

        form.Text.Should().Be(title + " (selection only)");
        form.HasScanRegionRenderer().Should().BeTrue();

        accessor.Search.ClearScanRegion();
        form.HasScanRegionRenderer().Should().BeFalse();
        form.Close();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FileViewer_should_restore_diff_appearance_text_and_continuous_scroll_options()
    {
        DiffDisplayAppearance originalAppearance = AppSettings.DiffDisplayAppearance.Value;
        bool originalContinuousScroll = AppSettings.AutomaticContinuousScroll;
        string? originalColor = Environment.GetEnvironmentVariable("DFT_COLOR");
        string? originalBackground = Environment.GetEnvironmentVariable("DFT_BACKGROUND");
        string? originalSyntax = Environment.GetEnvironmentVariable("DFT_SYNTAX_HIGHLIGHT");
        string? originalContext = Environment.GetEnvironmentVariable("DFT_CONTEXT");
        string? originalStripCr = Environment.GetEnvironmentVariable("DFT_STRIP_CR");
        string? originalWidth = Environment.GetEnvironmentVariable("DFT_WIDTH");
        string? originalWslEnv = Environment.GetEnvironmentVariable("WSLENV");
        try
        {
            AppSettings.DiffDisplayAppearance.Value = DiffDisplayAppearance.Patch;
            AppSettings.AutomaticContinuousScroll.Value = false;
            FileViewer viewer = new();
            int reloadRequests = 0;
            viewer.ExtraDiffArgumentsChanged += (_, _) => reloadRequests++;

            viewer.FindControl<MenuItem>("showGitWordColoringToolStripMenuItem")!
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            AppSettings.DiffDisplayAppearance.Value.Should().Be(DiffDisplayAppearance.GitWordDiff);
            viewer.GetExtraDiffArguments().ToString().Should().Contain("--word-diff=color");

            viewer.FindControl<MenuItem>("treatAllFilesAsTextToolStripMenuItem")!
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            viewer.GetExtraDiffArguments().ToString().Should().Contain("--text");
            viewer.GetExtraGrepArguments().ToString().Should().Contain("--text");

            (GitExtensions.Extensibility.ArgumentString args, string extraCacheKey) = viewer.GetDifftasticArguments();
            args.ToString().Should().Contain("--tool=difftastic").And.Contain("--text");
            extraCacheKey.Should().Contain(";DFT_COLOR=always").And.Contain(";DFT_BACKGROUND=light");
            Environment.GetEnvironmentVariable("DFT_WIDTH").Should().Be("88");

            viewer.FindControl<MenuItem>("automaticContinuousScrollToolStripMenuItem")!
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            AppSettings.AutomaticContinuousScroll.Value.Should().BeTrue();
            reloadRequests.Should().Be(2);
            viewer.FindControl<MenuItem>("showPatchToolStripMenuItem").Should().NotBeNull();
            viewer.FindControl<MenuItem>("showDifftasticToolStripMenuItem").Should().NotBeNull();
            viewer.FindControl<Button>("settingsButton").Should().NotBeNull();
        }
        finally
        {
            AppSettings.DiffDisplayAppearance.Value = originalAppearance;
            AppSettings.AutomaticContinuousScroll.Value = originalContinuousScroll;
            Environment.SetEnvironmentVariable("DFT_COLOR", originalColor);
            Environment.SetEnvironmentVariable("DFT_BACKGROUND", originalBackground);
            Environment.SetEnvironmentVariable("DFT_SYNTAX_HIGHLIGHT", originalSyntax);
            Environment.SetEnvironmentVariable("DFT_CONTEXT", originalContext);
            Environment.SetEnvironmentVariable("DFT_STRIP_CR", originalStripCr);
            Environment.SetEnvironmentVariable("DFT_WIDTH", originalWidth);
            Environment.SetEnvironmentVariable("WSLENV", originalWslEnv);
        }
    }

    [AvaloniaTest]
    public async Task FileViewer_should_dispatch_configured_find_next_hotkey()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
        loader.LoadHotkeys(FileViewer.HotkeySettingsName).Returns(
        [
            new HotkeyCommand((int)FileViewer.Command.FindNextOrOpenWithDifftool, nameof(FileViewer.Command.FindNextOrOpenWithDifftool))
            {
                KeyData = WinFormsShims.Keys.F3,
            },
        ]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(loader);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);

        FileViewer viewer = new() { UICommandsSource = source };
        await viewer.ViewTextAsync("sample.txt", "first target last");
        FindAndReplaceForm form = viewer.GetAvaloniaTestAccessor().FindAndReplaceForm;
        FindAndReplaceForm.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetEditor(viewer.TextEditor);
        accessor.TxtLookFor.Text = "target";
        viewer.ReloadHotkeys();

        viewer.ProcessHotkey(WinFormsShims.Keys.F3).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        await ThreadHelper.JoinPendingOperationsAsync(CancellationToken.None);

        viewer.TextEditor.SelectedText.Should().Be("target");
        form.Close();
    }

    [AvaloniaTest]
    public void FileViewer_should_publish_configured_shortcuts_in_menus_and_toolbar_tooltips()
    {
        IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
        loader.LoadHotkeys(FileViewer.HotkeySettingsName).Returns(
        [
            new HotkeyCommand((int)FileViewer.Command.Find, nameof(FileViewer.Command.Find))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.F,
            },
            new HotkeyCommand((int)FileViewer.Command.NextChange, nameof(FileViewer.Command.NextChange))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.Down,
            },
        ]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(loader);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        FileViewer viewer = new() { UICommandsSource = source };
        Button nextChangeButton = viewer.FindControl<Button>("nextChangeButton")!;
        ToolTip.SetTip(nextChangeButton, "Next change");
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem(
                nameof(FileViewer),
                "nextChangeButton",
                "ToolTipText",
                Arg.Any<Func<string?>>())
            .Returns("Next change");

        viewer.ReloadHotkeys();
        viewer.TranslateItems(translation);

        viewer.FindControl<MenuItem>("findToolStripMenuItem")!.InputGesture.Should().Be(new KeyGesture(Key.F, KeyModifiers.Control));
        ToolTip.GetTip(nextChangeButton).Should().Be("Next change\u00A0(Ctrl+Down)");
    }

    [AvaloniaTest]
    public void FileViewer_should_load_runtime_hotkeys_and_font_only_when_effectively_visible()
    {
        IHotkeySettingsLoader loader = Substitute.For<IHotkeySettingsLoader>();
        loader.LoadHotkeys(FileViewer.HotkeySettingsName).Returns(
        [
            new HotkeyCommand((int)FileViewer.Command.NextChange, nameof(FileViewer.Command.NextChange))
            {
                KeyData = WinFormsShims.Keys.Control | WinFormsShims.Keys.Down,
            },
        ]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(loader);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(commands);
        WinFormsShims.Font originalFont = AppSettings.FixedWidthFont;
        Window owner = new();
        try
        {
            AppSettings.FixedWidthFont = new WinFormsShims.Font("Consolas", 10);
            FileViewer viewer = new() { UICommandsSource = source, IsVisible = false };
            Button nextChangeButton = viewer.FindControl<Button>("nextChangeButton")!;
            owner.Content = viewer;
            owner.Show();
            Dispatcher.UIThread.RunJobs();

            GetToolTipText(nextChangeButton).Should().Be("Next change");
            viewer.Font.Name.Should().Be("Cascadia Mono");
            _ = loader.DidNotReceive().LoadHotkeys(FileViewer.HotkeySettingsName);

            viewer.IsVisible = true;
            Dispatcher.UIThread.RunJobs();

            GetToolTipText(nextChangeButton).Should().Be("Next change\u00A0(Ctrl+Down)");
            viewer.Font.Name.Should().Be(BundledFontTests.ExpectedMonospace("Consolas"));
            viewer.Font.Size.Should().Be(10);
            _ = loader.Received(1).LoadHotkeys(FileViewer.HotkeySettingsName);
        }
        finally
        {
            owner.Close();
            AppSettings.FixedWidthFont = originalFont;
        }

        static string? GetToolTipText(Control control)
            => ToolTip.GetTip(control) switch
            {
                TextBlock textBlock => textBlock.Text,
                string text => text,
                _ => null,
            };
    }

    [AvaloniaTest]
    public void FileViewer_should_apply_visible_editor_font_without_a_commands_owner()
    {
        WinFormsShims.Font originalFont = AppSettings.FixedWidthFont;
        Window owner = new();
        try
        {
            AppSettings.FixedWidthFont = new WinFormsShims.Font("Consolas", 10);
            FileViewer viewer = new() { IsVisible = false };
            owner.Content = viewer;
            owner.Show();
            Dispatcher.UIThread.RunJobs();

            viewer.Font.Name.Should().Be("Cascadia Mono");
            viewer.IsVisible = true;
            Dispatcher.UIThread.RunJobs();

            viewer.Font.Name.Should().Be(BundledFontTests.ExpectedMonospace("Consolas"));
            viewer.Font.Size.Should().Be(10);
        }
        finally
        {
            owner.Close();
            AppSettings.FixedWidthFont = originalFont;
        }
    }

    [AvaloniaTest]
    [TestCase("nextChangeButton", "Next change")]
    [TestCase("previousChangeButton", "Previous change")]
    [TestCase("increaseNumberOfLines", "Increase the number of lines of context")]
    [TestCase("decreaseNumberOfLines", "Decrease the number of lines of context")]
    [TestCase("showEntireFileButton", "Show entire file")]
    [TestCase("showNonPrintChars", "Show nonprinting characters")]
    [TestCase("showSyntaxHighlighting", "Show syntax highlighting")]
    [TestCase("ignoreWhitespaceAtEol", "Ignore whitespace changes at end of line")]
    [TestCase("ignoreWhiteSpaces", "Ignore changes in amount of whitespace")]
    [TestCase("ignoreAllWhitespaces", "Ignore all whitespace changes")]
    [TestCase("settingsButton", "Settings")]
    public void Toolbar_tooltips_should_have_source_defaults_before_runtime_load_and_keep_the_original_translation_key(string name, string sourceText)
    {
        FileViewer viewer = new() { IsVisible = false };
        Control button = viewer.FindControl<Control>(name)!;
        ToolTip.GetTip(button).Should().Be(sourceText,
            "the native Designer initializes tooltips even before the containing viewer becomes visible");
        ITranslation translation = Substitute.For<ITranslation>();
        translation.TranslateItem(nameof(FileViewer), name, "ToolTipText", Arg.Any<Func<string?>>())
            .Returns("Localized " + name);

        viewer.TranslateItems(translation);

        ToolTip.GetTip(button).Should().BeOfType<TextBlock>().Which.Text.Should().Be("Localized " + name);
    }

    [AvaloniaTest]
    public void FindAndReplaceForm_should_preserve_original_layout_and_translation_keys()
    {
        FindAndReplaceForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.ReplaceMode = false;

        form.Width.Should().Be(419);
        form.Height.Should().Be(169);
        form.FindControl<TextBox>("txtLookFor").Should().NotBeNull();
        form.FindControl<Button>("btnFindNext")!.Width.Should().Be(100);
        form.FindControl<Button>("btnHighlightAll")!.IsVisible.Should().BeTrue();
        form.FindControl<Button>("btnReplace")!.IsVisible.Should().BeFalse();
        translation.Received(1).AddTranslationItem(nameof(FindAndReplaceForm), "label1", "Text", "Fi&nd what:");
        translation.Received(1).AddTranslationItem(nameof(FindAndReplaceForm), "btnFindNext", "Text", "&Find next");
        translation.Received(1).AddTranslationItem(nameof(FindAndReplaceForm), "_textNotFoundString", "Text", "Text not found");

        form.Close();
    }

    [AvaloniaTest]
    public void FormGoToLine_should_apply_bounds_and_preserve_translation_keys()
    {
        FormGoToLine form = new();
        ITranslation translation = Substitute.For<ITranslation>();
        form.AddTranslationItems(translation);

        form.SetMaxLineNumber(42);
        NumericUpDown input = form.FindControl<NumericUpDown>("_NO_TRANSLATE_LineNumberUpDown")!;
        input.Value = 17;

        form.GetLineNumber().Should().Be(17);
        input.Maximum.Should().Be(42);
        form.FindControl<TextBlock>("lineLabel")!.Text.Should().Be("Line number (1 - 42):");
        translation.Received(1).AddTranslationItem(nameof(FormGoToLine), "$this", "Text", "Go to line");
        translation.Received(1).AddTranslationItem(nameof(FormGoToLine), "lineLabel", "Text", "Line number");
        translation.Received(1).AddTranslationItem(nameof(FormGoToLine), "okBtn", "Text", "OK");

        form.Close();
    }

    [AvaloniaTest]
    public void FormGoToLine_should_use_the_original_compact_spinner_and_button_layout()
    {
        using FormGoToLine form = new();
        form.SetMaxLineNumber(3);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            NumericUpDown input = form.FindControl<NumericUpDown>("_NO_TRANSLATE_LineNumberUpDown")!;
            form.ClientSize.Should().Be(new Size(237, 91));
            form.CanResize.Should().BeTrue();
            form.CanMinimize.Should().BeTrue();
            form.CanMaximize.Should().BeTrue();
            input.Bounds.Should().Be(new Rect(15, 25, 210, 23));
            form.FindControl<Button>("cancelBtn")!.Bounds.Should().Be(new Rect(121, 56, 75, 23));
            Button okay = form.FindControl<Button>("okBtn")!;
            okay.Bounds.Should().Be(new Rect(40, 56, 75, 23));
            okay.IsDefault.Should().BeTrue();

            RepeatButton increase = input.GetVisualDescendants().OfType<RepeatButton>().Single(button => button.Name == "PART_IncreaseButton");
            RepeatButton decrease = input.GetVisualDescendants().OfType<RepeatButton>().Single(button => button.Name == "PART_DecreaseButton");
            form.GetLineNumber().Should().Be(1);
            decrease.IsEnabled.Should().BeFalse();
            Point increment = increase.TranslatePoint(increase.Bounds.Center - increase.Bounds.Position, form)!.Value;
            form.MouseDown(increment, MouseButton.Left);
            form.GetLineNumber().Should().Be(2);
            form.MouseUp(increment, MouseButton.Left);
            form.GetLineNumber().Should().Be(2);
            form.ClickControl(increase);
            form.GetLineNumber().Should().Be(3);
            increase.IsEnabled.Should().BeFalse();
            form.ClickControl(decrease);
            form.GetLineNumber().Should().Be(2);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FileViewer_should_expose_the_functional_context_actions()
    {
        FileViewer viewer = new();
        ITranslation translation = Substitute.For<ITranslation>();

        viewer.AddTranslationItems(translation);

        viewer.FindControl<MenuItem>("copyToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("stageSelectedLinesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("unstageSelectedLinesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("resetSelectedLinesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("copyPatchToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("copyNewVersionToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("copyOldVersionToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("increaseNumberOfLinesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("decreaseNumberOfLinesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("showEntireFileToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("ignoreWhitespaceAtEolToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("ignoreWhitespaceChangesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("ignoreAllWhitespaceChangesToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("findToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("goToLineToolStripMenuItem").Should().NotBeNull();
        viewer.FindControl<MenuItem>("replaceToolStripMenuItem")!.IsVisible.Should().BeFalse();
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "copyToolStripMenuItem", "Text", "&Copy");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "findToolStripMenuItem", "Text", "&Find...");
        translation.Received(1).AddTranslationItem(nameof(FileViewer), "goToLineToolStripMenuItem", "Text", "&Go to line");
    }
}
